using ControleFinanceiro.Application.Financeiro.Common;
using ControleFinanceiro.Application.Anexos;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Faturas;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Domain.Anexos;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Application.Financeiro.ContasPagar;

public interface IContaPagarLiquidacaoService
{
    Task<ContaPagarDetalheResponse?> LiquidarAsync(Guid id, LiquidarContaPagarRequest request, CancellationToken cancellationToken);
    Task<ContaPagarDetalheResponse?> EstornarAsync(Guid id, CancellationToken cancellationToken);
    Task<ContaPagarDetalheResponse?> CancelarAsync(Guid id, CancelarContaPagarRequest? request, CancellationToken cancellationToken);
    Task<bool> RemoverDaFaturaAsync(Guid id, CancellationToken cancellationToken);
}

public sealed class ContaPagarLiquidacaoService(
    IAppDbContext dbContext,
    IContaPagarQueryService queryService,
    ContaPagarSharedHelper helper,
    IContaPagarRecorrenciaService recorrenciaService,
    IClock clock,
    IAnexoFileStorage anexoStorage,
    ILogger<ContaPagarLiquidacaoService> logger) : IContaPagarLiquidacaoService
{
    public async Task<ContaPagarDetalheResponse?> LiquidarAsync(Guid id, LiquidarContaPagarRequest request, CancellationToken cancellationToken)
    {
        ControleFinanceiro.Application.Financeiro.Common.RegrasLancamentoConta.GarantirDataLiquidacao(request.DataLiquidacao, DataReferencia.Hoje(clock), receber: false);
        var conta = await dbContext.ContasPagar.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;

        if (conta.StatusContaId == StatusConta.LiquidadaId)
            throw helper.CriarErroValidacao("Status", "Conta já está liquidada.");

        if (!await dbContext.ContasBancarias.AnyAsync(x => x.Id == request.ContaBancariaId, cancellationToken))
            throw helper.CriarErroValidacao("ContaBancariaId", "Conta bancária não encontrada.");

        if (request.FormaPagamentoId.HasValue &&
            await helper.LookupCache.GetFormaPagamentoByIdAsync(request.FormaPagamentoId.Value, cancellationToken) is null)
            throw helper.CriarErroValidacao("FormaPagamentoId", "Forma de pagamento não encontrada.");

        await LiquidacaoMeiosPagamento.ValidarReferenciasAsync(
            dbContext,
            request.MeiosPagamento,
            async (formaPagamentoId, ct) => await helper.LookupCache.GetFormaPagamentoByIdAsync(formaPagamentoId, ct) is not null,
            helper.CriarErroValidacao,
            cancellationToken);

        var formaPagamento = await helper.LookupCache.GetFormaPagamentoByIdAsync(conta.FormaPagamentoId, cancellationToken)
            ?? throw new InvalidOperationException("FormaPagamento not found");

        // R2-BE-01: compra de cartão é sempre paga pela fatura, esteja ou não vinculada a uma
        // (FaturaCartaoId). Só a conta da fatura (sem cartão próprio) é liquidada por aqui.
        if (conta.CartaoId.HasValue || (formaPagamento.EhCartao && !conta.EhContaDaFatura))
            throw helper.CriarErroValidacao("CartaoId", "Compras em cartão devem ser liquidadas pela fatura.");

        var saldoJaLiquidado = await helper.CalcularSaldoLiquidadoAsync(conta.Id, cancellationToken);
        var statusFinal = StatusConta.LiquidadaId;
        var valorMovimentacao = conta.ValorLiquido;
        var valorDaContaAlterado = false;

        // INT-32: com pagamento parcial já registrado, a nova liquidação não pode passar do saldo restante.
        if (saldoJaLiquidado > 0 && request.ValorLiquidacao > conta.ValorLiquido - saldoJaLiquidado)
            throw helper.CriarErroValidacao(
                "ValorLiquidacao", $"Valor acima do saldo restante da conta ({conta.ValorLiquido - saldoJaLiquidado:N2}).");

        // INT-28: a conta da fatura marca a fatura como paga e liquida todos os itens; só pode ser
        // paga pelo valor integral (que acompanha o total da fatura).
        if (conta.EhContaDaFatura &&
            (request.AtualizarValorConta || request.CancelarValorRestante || request.ValorLiquidacao != conta.ValorLiquido))
            throw helper.CriarErroValidacao(
                "ValorLiquidacao", $"A conta da fatura deve ser paga pelo valor integral ({conta.ValorLiquido:N2}).");

        if (!formaPagamento.EhCartao && !conta.CartaoId.HasValue)
        {
            var deveAtualizarValor = request.ValorLiquidacao > conta.ValorLiquido || request.AtualizarValorConta;
            var valorReferenciaConta = conta.ValorLiquido;

            if (deveAtualizarValor)
            {
                if (saldoJaLiquidado > 0)
                    throw helper.CriarErroValidacao("ValorLiquidacao", "Conta com liquidacoes parciais ja registradas nao pode ter o valor atualizado.");

                var novosRateios = await helper.RecalcularRateiosAsync(conta.Id, request.ValorLiquidacao, cancellationToken);
                conta.AtualizarValorLiquido(request.ValorLiquidacao, novosRateios);
                valorDaContaAlterado = true;
                valorReferenciaConta = request.ValorLiquidacao;

                if (conta.RegraRecorrenciaId.HasValue && request.AtualizarRecorrencia)
                {
                    await helper.AtualizarTemplateRecorrenciaAsync(conta.RegraRecorrenciaId.Value, request.ValorLiquidacao, novosRateios, cancellationToken);
                    var proxima = conta.DataVencimento.AddDays(1);
                    await helper.AtualizarValorFuturasAsync(conta.RegraRecorrenciaId.Value, proxima, request.ValorLiquidacao, cancellationToken);
                }
            }

            var saldoFinal = saldoJaLiquidado + request.ValorLiquidacao;

            if (request.CancelarValorRestante && saldoFinal < valorReferenciaConta)
            {
                var novosRateios = await helper.RecalcularRateiosAsync(conta.Id, saldoFinal, cancellationToken);
                conta.AtualizarValorLiquido(saldoFinal, novosRateios);
                valorDaContaAlterado = true;
                if (conta.RegraRecorrenciaId.HasValue && request.AtualizarRecorrencia)
                {
                    await helper.AtualizarTemplateRecorrenciaAsync(conta.RegraRecorrenciaId.Value, saldoFinal, novosRateios, cancellationToken);
                    var proxima = conta.DataVencimento.AddDays(1);
                    await helper.AtualizarValorFuturasAsync(conta.RegraRecorrenciaId.Value, proxima, saldoFinal, cancellationToken);
                }
                statusFinal = StatusConta.LiquidadaId;
            }
            else
            {
                statusFinal = saldoFinal < valorReferenciaConta ? StatusConta.ParcialId : StatusConta.LiquidadaId;

                // R2-BE-05: só a quitação integral em um único pagamento representa o valor da conta.
                // Pagamento parcial (ou a última parte de um) não vira o valor do modelo nem das futuras.
                if (!deveAtualizarValor && statusFinal == StatusConta.LiquidadaId && saldoJaLiquidado == 0 &&
                    conta.RegraRecorrenciaId.HasValue && request.AtualizarRecorrencia)
                {
                    var novosRateios = await helper.RecalcularRateiosAsync(conta.Id, request.ValorLiquidacao, cancellationToken);
                    await helper.AtualizarTemplateRecorrenciaAsync(conta.RegraRecorrenciaId.Value, request.ValorLiquidacao, novosRateios, cancellationToken);
                    var proxima = conta.DataVencimento.AddDays(1);
                    await helper.AtualizarValorFuturasAsync(conta.RegraRecorrenciaId.Value, proxima, request.ValorLiquidacao, cancellationToken);
                }
            }

            valorMovimentacao = request.ValorLiquidacao;

            // INT-11: Rateios não é mapeado pelo EF; a troca feita por AtualizarValorLiquido só chega
            // ao banco pela sincronização explícita.
            if (valorDaContaAlterado)
                await helper.SincronizarRateiosContaAsync(conta, cancellationToken);
        }

        var partes = LiquidacaoMeiosPagamento.Dividir(
            request.MeiosPagamento, request.ContaBancariaId, valorMovimentacao, helper.CriarErroValidacao);

        if (statusFinal == StatusConta.ParcialId)
            conta.RegistrarPagamentoParcial(request.DataLiquidacao, request.ContaBancariaId);
        else
            conta.Liquidar(request.DataLiquidacao, request.ContaBancariaId);

        if (conta.EhContaDaFatura)
        {
            var fatura = await dbContext.FaturasCartao.SingleAsync(x => x.Id == conta.FaturaCartaoId!.Value, cancellationToken);
            if (fatura.Status != StatusFaturaCartao.Paga)
                fatura.Pagar(request.DataLiquidacao, request.ContaBancariaId, conta.Observacao);

            foreach (var itemFatura in (await ListarItensDaFaturaAsync(fatura, cancellationToken))
                .Where(x => x.StatusContaId != StatusConta.LiquidadaId))
            {
                itemFatura.Liquidar(request.DataLiquidacao, request.ContaBancariaId);
            }
        }

        foreach (var parte in partes)
        {
            dbContext.MovimentacoesFinanceiras.Add(
                MovimentacaoFinanceira.CriarLiquidacaoContaPagar(
                    conta.Id, parte.ContaBancariaId, request.DataLiquidacao, parte.Valor,
                    StatusMovimentacao.EfetivadaId, conta.Descricao, conta.FaturaCartaoId));
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }

    public async Task<ContaPagarDetalheResponse?> EstornarAsync(Guid id, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasPagar.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;

        await helper.BloquearSeFaturaFechadaOuPagaAsync([conta], cancellationToken);

        try { conta.Estornar(); }
        catch (InvalidOperationException ex) { throw helper.ConverterParaValidacao(ex); }

        var movimentos = await dbContext.MovimentacoesFinanceiras
            .Where(x => x.ContaPagarId == conta.Id &&
                        x.Natureza == NaturezaMovimentacao.Realizada &&
                        x.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
            .ToListAsync(cancellationToken);
        foreach (var movimento in movimentos) movimento.Cancelar(StatusMovimentacao.CanceladaId);

        if (conta.FaturaCartaoId.HasValue)
        {
            var fatura = await dbContext.FaturasCartao.SingleAsync(x => x.Id == conta.FaturaCartaoId.Value, cancellationToken);
            if (fatura.Status == StatusFaturaCartao.Paga) fatura.ReabrirPagamento(DataReferencia.Hoje(clock));

            foreach (var itemFatura in (await ListarItensDaFaturaAsync(fatura, cancellationToken))
                .Where(x => x.StatusContaId == StatusConta.LiquidadaId))
            {
                // Compras de cartão voltam para "Em fatura": continuam pertencendo à fatura reaberta.
                itemFatura.Estornar();
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }

    public async Task<ContaPagarDetalheResponse?> CancelarAsync(Guid id, CancelarContaPagarRequest? request, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasPagar.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;

        helper.GarantirQueNaoEhContaDaFatura(conta);
        await helper.BloquearSeFaturaFechadaOuPagaAsync([conta], cancellationToken);

        if (conta.StatusContaId == StatusConta.ParcialId)
        {
            // Cancela apenas o restante: ajusta valor ao que já foi pago e liquida a conta
            var saldoPago = await helper.CalcularSaldoLiquidadoAsync(conta.Id, cancellationToken);
            var novosRateios = await helper.RecalcularRateiosAsync(conta.Id, saldoPago, cancellationToken);
            conta.AtualizarValorLiquido(saldoPago, novosRateios);
            await helper.SincronizarRateiosContaAsync(conta, cancellationToken);
            conta.Liquidar(conta.DataLiquidacao!.Value, conta.ContaBancariaId!.Value);
            await dbContext.SaveChangesAsync(cancellationToken);
            return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
        }

        // Valida antes de mudar a entidade: um erro aqui não pode deixar a conta cancelada no contexto (lote).
        if (EscolhasCancelamento.Cancelavel(conta.StatusContaId))
            EscolhasCancelamento.Exigir(conta.OrigemCompraPlanejadaId.HasValue, request?.CancelarPlanejamentoRelacionado,
                conta.EhRecorrente, request?.PausarRecorrenciaRelacionada);

        try { conta.Cancelar(); }
        catch (InvalidOperationException ex) { throw helper.ConverterParaValidacao(ex); }

        if (conta.OrigemCompraPlanejadaId.HasValue)
        {
            var compraPlanejada = await dbContext.ComprasPlanejadas
                .SingleOrDefaultAsync(x => x.Id == conta.OrigemCompraPlanejadaId.Value, cancellationToken);

            if (compraPlanejada is not null)
            {
                if (request?.CancelarPlanejamentoRelacionado == true)
                {
                    compraPlanejada.CancelarPlanejamento(contaGeradaCancelada: true);
                }
                else
                {
                    compraPlanejada.ReverterParaPlanejada(contaGeradaCancelada: true);
                }
            }
        }

        if (conta.RegraRecorrenciaId.HasValue && request?.PausarRecorrenciaRelacionada == true)
        {
            var regra = await dbContext.RegrasRecorrencia
                .SingleOrDefaultAsync(x => x.Id == conta.RegraRecorrenciaId.Value, cancellationToken);
            if (regra is not null && regra.Ativa)
            {
                regra.Pausar();
                await recorrenciaService.CancelarFuturasNaoPagasAsync(regra.Id, DataReferencia.Hoje(clock), cancellationToken);
            }
        }

        // Cancelamento em cascata de parcelas do mesmo grupo.
        // Escolha explícita do usuário prevalece; sem escolha, só a parcela 1 cascateia (compatibilidade).
        if (conta.GrupoParcelamentoId.HasValue)
        {
            var cancelarFuturas = request?.CancelarParcelasFuturas ?? conta.NumeroParcela == 1;
            if (cancelarFuturas)
            {
                var parcelas = await dbContext.ContasPagar
                    .Where(x => x.GrupoParcelamentoId == conta.GrupoParcelamentoId.Value
                             && x.Id != conta.Id
                             && x.DataVencimento >= conta.DataVencimento
                             && x.StatusContaId != StatusConta.CanceladaId
                             && x.StatusContaId != StatusConta.LiquidadaId)
                    .ToListAsync(cancellationToken);

                foreach (var parcela in parcelas)
                {
                    try { parcela.Cancelar(); }
                    catch (InvalidOperationException) { /* ignorar parcelas que não podem ser canceladas */ }
                }
            }
        }


        await dbContext.SaveChangesAsync(cancellationToken);
        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }

    public async Task<bool> RemoverDaFaturaAsync(Guid id, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasPagar.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return false;

        if (!conta.CartaoId.HasValue || (conta.StatusContaId != StatusConta.EmFaturaId && conta.StatusContaId != StatusConta.CanceladaId))
            throw helper.ConverterParaValidacao(new InvalidOperationException("Este lançamento não está em uma fatura aberta."));

        // Validação 1: fatura da parcela atual não pode estar fechada ou paga
        await helper.BloquearSeFaturaFechadaOuPagaAsync([conta], cancellationToken);

        // Parcelas futuras do mesmo grupo de parcelamento
        var parcelasFuturas = conta.GrupoParcelamentoId.HasValue
            ? await dbContext.ContasPagar
                .Where(x => x.GrupoParcelamentoId == conta.GrupoParcelamentoId && x.NumeroParcela > conta.NumeroParcela)
                .ToListAsync(cancellationToken)
            : [];

        // Todas as ContasPagar a excluir (atual + futuras)
        var todasContasPagar = new List<ContaPagar>(parcelasFuturas.Count + 1) { conta };
        todasContasPagar.AddRange(parcelasFuturas);
        var idsContasPagar = todasContasPagar.Select(x => x.Id).ToList();

        // Validação 2: faturas das parcelas futuras também não podem estar fechadas ou pagas
        // (uma consulta para todas as parcelas).
        await helper.BloquearSeFaturaFechadaOuPagaAsync(parcelasFuturas, cancellationToken);

        // Validação 3: reembolsos gerados pelas parcelas removidas não podem ter recebimento.
        var grupoReembolsoIds = todasContasPagar
            .Where(x => x.GrupoReembolsoId.HasValue)
            .Select(x => x.GrupoReembolsoId!.Value)
            .Distinct()
            .ToList();

        List<ContaReceber> contasReceberParaExcluir = [];
        if (grupoReembolsoIds.Count > 0)
        {
            var contasReceberDosGrupos = await dbContext.ContasReceber
                .Where(x => x.GrupoReembolsoId.HasValue && grupoReembolsoIds.Contains(x.GrupoReembolsoId!.Value))
                .ToListAsync(cancellationToken);

            // R2-BE-06: o grupo cobre a série inteira; só saem os reembolsos das parcelas removidas
            // (vínculo pela conta contrária). Reembolso sem vínculo só sai junto com o grupo todo.
            var gruposComParcelaRestante = await dbContext.ContasPagar.AsNoTracking()
                .Where(x => x.GrupoReembolsoId.HasValue && grupoReembolsoIds.Contains(x.GrupoReembolsoId!.Value) &&
                            !idsContasPagar.Contains(x.Id))
                .Select(x => x.GrupoReembolsoId!.Value)
                .Distinct()
                .ToListAsync(cancellationToken);
            contasReceberParaExcluir = contasReceberDosGrupos
                .Where(x => x.ContaVinculadaId.HasValue
                    ? idsContasPagar.Contains(x.ContaVinculadaId.Value)
                    : !gruposComParcelaRestante.Contains(x.GrupoReembolsoId!.Value))
                .ToList();
        }

        // Excluir movimentos das ContasReceber de reembolso
        if (contasReceberParaExcluir.Count > 0)
        {
            var idsContasReceber = contasReceberParaExcluir.Select(x => x.Id).ToList();
            var movimentosCr = await dbContext.MovimentacoesFinanceiras
                .Where(x => x.ContaReceberId.HasValue && idsContasReceber.Contains(x.ContaReceberId.Value))
                .ToListAsync(cancellationToken);

            // R2-BE-06: recebimento parcial também é dinheiro que entrou; apagar a conta levaria a
            // entrada efetivada junto e o saldo bancário mudaria sem rastro.
            var temRecebimento =
                contasReceberParaExcluir.Any(x => x.StatusContaId == StatusConta.LiquidadaId || x.StatusContaId == StatusConta.ParcialId) ||
                movimentosCr.Any(x => x.Natureza == NaturezaMovimentacao.Realizada && x.StatusMovimentacaoId != StatusMovimentacao.CanceladaId);
            if (temRecebimento)
                throw helper.ConverterParaValidacao(new InvalidOperationException(
                    "Não é possível remover este lançamento pois o reembolso gerado já tem recebimento registrado. Estorne o recebimento antes."));

            dbContext.MovimentacoesFinanceiras.RemoveRange(movimentosCr);
            dbContext.ContasReceber.RemoveRange(contasReceberParaExcluir);
        }

        // INT-10: conta ligada a uma regra de recorrência é cancelada, não excluída. Excluída, a
        // geração da regra veria o mês como pendente e recriaria a compra (e a conta de origem
        // sumiria da lista de recorrências com a regra ainda ativa).
        var recorrentes = todasContasPagar.Where(x => x.RegraRecorrenciaId.HasValue).ToList();
        var excluir = todasContasPagar.Where(x => !x.RegraRecorrenciaId.HasValue).ToList();

        var movimentosCp = await dbContext.MovimentacoesFinanceiras
            .Where(x => x.ContaPagarId.HasValue && idsContasPagar.Contains(x.ContaPagarId.Value))
            .ToListAsync(cancellationToken);

        foreach (var recorrente in recorrentes)
        {
            try { recorrente.RemoverDaFatura(); }
            catch (InvalidOperationException ex) { throw helper.ConverterParaValidacao(ex); }
        }

        foreach (var movimento in movimentosCp.Where(x => recorrentes.Any(r => r.Id == x.ContaPagarId)))
            movimento.Cancelar(StatusMovimentacao.CanceladaId);

        // Excluir movimentos das demais ContasPagar
        dbContext.MovimentacoesFinanceiras.RemoveRange(movimentosCp.Where(x => excluir.Any(e => e.Id == x.ContaPagarId)));

        dbContext.ContasPagar.RemoveRange(excluir);

        // R2-BE-35: o vínculo de anexo não tem FK para a conta; sem isto o anexo (e o arquivo)
        // ficaria para sempre no armazenamento, inacessível pela tela.
        var arquivosOrfaos = new List<string>();
        arquivosOrfaos.AddRange(await AnexoLimpeza.RemoverVinculosAsync(
            dbContext, TipoEntidadeAnexo.ContaPagar, excluir.Select(x => x.Id).ToArray(), cancellationToken));
        arquivosOrfaos.AddRange(await AnexoLimpeza.RemoverVinculosAsync(
            dbContext, TipoEntidadeAnexo.ContaReceber, contasReceberParaExcluir.Select(x => x.Id).ToArray(), cancellationToken));

        await dbContext.SaveChangesAsync(cancellationToken);
        await AnexoLimpeza.ApagarArquivosAsync(anexoStorage, arquivosOrfaos, logger);
        return true;
    }

    /// <summary>
    /// Compras do cartão que pertencem à fatura, pela regra única de <see cref="ItensDaFatura"/> (a
    /// mesma da sincronização, da listagem e do pagamento pela tela da fatura).
    /// </summary>
    private async Task<List<ContaPagar>> ListarItensDaFaturaAsync(FaturaCartao fatura, CancellationToken cancellationToken)
    {
        var cartao = await dbContext.Cartoes.AsNoTracking().SingleAsync(x => x.Id == fatura.CartaoId, cancellationToken);
        return await dbContext.ContasPagar.ItensAtivos(fatura, cartao).ToListAsync(cancellationToken);
    }
}
