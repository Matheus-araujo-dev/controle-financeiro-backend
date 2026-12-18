using ControleFinanceiro.Application.Financeiro.Participantes;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.ContasPagar;

public interface IContaPagarCriacaoService
{
    Task<ContaPagarDetalheResponse> CriarAsync(CriarContaPagarRequest request, CancellationToken cancellationToken);

    Task<ContaPagarDetalheResponse> CriarAsync(CriarContaPagarRequest request, OrigemLancamento origem, CancellationToken cancellationToken);

    /// <summary>Criação manual com chave de idempotência (cabeçalho <c>Idempotency-Key</c>).</summary>
    Task<ContaPagarDetalheResponse> CriarAsync(CriarContaPagarRequest request, string? chaveIdempotencia, CancellationToken cancellationToken);
}

public sealed class ContaPagarCriacaoService(
    IAppDbContext dbContext,
    IContaPagarQueryService queryService,
    ContaPagarSharedHelper helper,
    IContaPagarRecorrenciaService recorrenciaService,
    IAtomicOperation atomico,
    ExecucaoIdempotente idempotente,
    IClock clock,
    ParticipantesContaHelper participantes,
    ControleFinanceiro.Application.Financeiro.Common.DuplicidadeContaService duplicidade) : IContaPagarCriacaoService
{
    private Task<DateOnly> HorizonteDaFamiliaAsync(CancellationToken cancellationToken) =>
        HorizonteRecorrencia.LimiteDaFamiliaAsync(dbContext, DataReferencia.Hoje(clock), cancellationToken);

    public Task<ContaPagarDetalheResponse> CriarAsync(CriarContaPagarRequest request, CancellationToken cancellationToken) =>
        CriarAsync(request, OrigemLancamento.Manual, cancellationToken);

    /// <summary>
    /// Conta, regra de recorrência, ocorrências geradas e vínculo de origem são gravados numa
    /// única transação: qualquer erro desfaz tudo e o reenvio não duplica a conta nem a regra.
    /// </summary>
    public Task<ContaPagarDetalheResponse> CriarAsync(CriarContaPagarRequest request, OrigemLancamento origem, CancellationToken cancellationToken) =>
        atomico.ExecutarAsync(() => CriarNaTransacaoAsync(request, origem, cancellationToken), cancellationToken);

    /// <summary>
    /// Repetir a mesma chave (duplo clique, reenvio por timeout) devolve a conta criada da primeira
    /// vez em vez de criar outra (INT-08).
    /// </summary>
    public Task<ContaPagarDetalheResponse> CriarAsync(CriarContaPagarRequest request, string? chaveIdempotencia, CancellationToken cancellationToken) =>
        idempotente.ExecutarAsync(
            "contas-pagar:criar",
            chaveIdempotencia,
            async () =>
            {
                var criada = await CriarNaTransacaoAsync(request, OrigemLancamento.Manual, cancellationToken, verificarDuplicidade: true);
                return (criada.Id, criada);
            },
            async id => await queryService.ObterPorIdAsync(id, cancellationToken)
                ?? throw new InvalidOperationException("Conta criada com a chave de idempotência não encontrada."),
            cancellationToken,
            request);

    /// <summary>
    /// Grava o código de pagamento. Chave Pix vale para todas as contas criadas; Pix copia-e-cola
    /// e boleto identificam um pagamento só, então ficam apenas na primeira parcela de cada pagador.
    /// </summary>
    private void AplicarCodigoPagamento(IEnumerable<ContaPagar> contas, string? codigoInformado)
    {
        CodigoPagamento? codigo;
        try
        {
            codigo = CodigoPagamentoContaHelper.Interpretar(codigoInformado);
        }
        catch (ArgumentException ex)
        {
            throw helper.CriarErroValidacao("CodigoPagamento", ex.Message.Split(" (Parameter", 2)[0]);
        }
        if (codigo is null) return;
        foreach (var conta in contas)
        {
            if (codigo.Tipo == TipoCodigoPagamento.ChavePix || conta.NumeroParcela <= 1)
                conta.DefinirCodigoPagamento(codigo);
        }
    }

    private async Task<ContaPagarDetalheResponse> CriarNaTransacaoAsync(
        CriarContaPagarRequest request, OrigemLancamento origem, CancellationToken cancellationToken, bool verificarDuplicidade = false)
    {
        ControleFinanceiro.Application.Financeiro.Common.RegrasLancamentoConta.Garantir(
            request.NumeroDocumento, request.Descricao, request.Observacao,
            request.ValorDesconto, request.ValorJuros, request.ValorMulta, request.QuantidadeParcelas,
            request.DataLiquidacao, DataReferencia.Hoje(clock), receber: false);
        // Aviso de duplicata só na criação pela tela/API e pelo MCP; os demais fluxos internos
        // (parcelas, recorrência, importação, conciliação) criam contas iguais legítimas.
        if (origem == OrigemLancamento.AgenteIA || verificarDuplicidade)
        {
            // Erro de validação vence o aviso: compra planejada já convertida é 400, não duplicata.
            await helper.ObterCompraPlanejadaOrigemAsync(request.OrigemCompraPlanejadaId, cancellationToken);
            var valorLiquido = CalculoFinanceiro.ValorLiquido(request.ValorOriginal, request.ValorDesconto, request.ValorJuros, request.ValorMulta);
            var duplicadas = await duplicidade.BuscarPagarAsync(request.Descricao, request.DataVencimento, request.RecebedorId, valorLiquido, cancellationToken);
            ControleFinanceiro.Application.Financeiro.Common.DuplicidadeContaService.Garantir(duplicadas, request.CriarMesmoAssim);
        }

        var responsaveisIds = ParticipantesContaHelper.Normalizar(request.PagadoresAdicionaisIds);
        if (ParticipantesContaHelper.EhContaUnica(request.ModoDivisao, responsaveisIds.Length))
            return await CriarContaUnicaAsync(request, responsaveisIds, origem, cancellationToken);
        if (responsaveisIds is { Length: >= 2 })
            return await CriarComMultiplosResponsaveisAsync(request, responsaveisIds, origem, cancellationToken);

        return await CriarSimplexAsync(request, request.PagadorId, origem, cancellationToken);
    }

    /// <summary>
    /// Conta única dividida: uma conta (com as parcelas) no pagador principal e as cotas de cada
    /// participante gravadas em cada parcela. Recorrência é permitida: as ocorrências copiam as cotas.
    /// </summary>
    private async Task<ContaPagarDetalheResponse> CriarContaUnicaAsync(
        CriarContaPagarRequest request, Guid[] responsaveisIds, OrigemLancamento origem, CancellationToken cancellationToken)
    {
        var (principalId, pessoas, valores) = ParticipantesContaHelper.OrdenarComPrincipal(
            responsaveisIds, request.ValoresPorPagador, request.PagadorId, "PagadorId");
        var valorLiquido = CalculoFinanceiro.ValorLiquido(request.ValorOriginal, request.ValorDesconto, request.ValorJuros, request.ValorMulta);
        var cotas = ParticipantesContaHelper.DefinirCotas(pessoas, valores, request.ValorOriginal, valorLiquido);
        await participantes.ValidarPessoasAsync(pessoas, ParticipantesContaHelper.CampoPessoas, cancellationToken);
        return await CriarSimplexAsync(request, principalId, origem, cancellationToken, cotas);
    }

    private async Task<ContaPagarDetalheResponse> CriarSimplexAsync(
        CriarContaPagarRequest request, Guid? pagadorId, OrigemLancamento origem, CancellationToken cancellationToken,
        IReadOnlyList<CotaParticipante>? cotas = null)
    {
        helper.ValidarRecorrencia(request.DataEmissao, request.Recorrencia, request.QuantidadeParcelas);
        var compraPlanejada = await helper.ObterCompraPlanejadaOrigemAsync(request.OrigemCompraPlanejadaId, cancellationToken);

        var contexto = await helper.ValidarCriacaoOuAtualizacaoAsync(
            request.DataEmissao, request.RecebedorId, pagadorId,
            request.FormaPagamentoId, request.CartaoId, request.ContaBancariaId,
            request.DataLiquidacao, request.QuantidadeParcelas, request.Rateios, cancellationToken,
            request.DataCompra, request.ForcarProximaFatura);
        var contaReceberOrigem = await ObterContaReceberOrigemAsync(request.ContaVinculadaOrigemId, cancellationToken);

        RegraRecorrencia? regra = null;
        if (request.Recorrencia is not null)
        {
            regra = helper.CriarRegraRecorrencia(request, request.Recorrencia);
            dbContext.RegrasRecorrencia.Add(regra);
            // Recorrência precisa de cadastro fixo: a avulsa usada vira cadastrada (aviso na tela/MCP).
            await Cadastros.Pessoas.PessoaAvulsaAppService.PromoverParaRecorrenciaAsync(
                dbContext, [request.RecebedorId, pagadorId], cancellationToken);
        }

        var rateios = helper.ConverterRateios(request.Rateios);
        var contas = contexto.CompraCartao
            ? ContaPagar.CriarParcelasCartao(
                request.NumeroDocumento, request.DataEmissao, pagadorId,
                request.RecebedorId, request.FormaPagamentoId, contexto.Cartao!.Id,
                request.ValorOriginal, request.ValorDesconto, request.ValorJuros, request.ValorMulta,
                request.QuantidadeParcelas, request.OrigemCompraPlanejadaId, request.Descricao,
                request.Observacao, StatusConta.EmFaturaId, regra is not null, regra?.Id,
                origem, rateios,
                contexto.Cartao.DiaFechamentoFatura, contexto.Cartao.DiaVencimentoFatura,
                contexto.DataCompraCartao, contexto.DataVencimentoEfetivo)
            : ContaPagar.CriarParcelas(
                request.NumeroDocumento, request.DataEmissao, pagadorId,
                request.RecebedorId, request.DataVencimento, request.FormaPagamentoId,
                request.CartaoId, request.ContaBancariaId, request.ValorOriginal,
                request.ValorDesconto, request.ValorJuros, request.ValorMulta,
                request.QuantidadeParcelas, request.OrigemCompraPlanejadaId, request.Descricao,
                request.Observacao, StatusConta.PendenteId, regra is not null, regra?.Id,
                origem, rateios, DataReferencia.Hoje(clock));

        AplicarCodigoPagamento(contas, request.CodigoPagamento);
        dbContext.ContasPagar.AddRange(contas);
        dbContext.RateiosContaGerencial.AddRange(contas.SelectMany(x => x.Rateios));
        if (cotas is not null)
            participantes.AdicionarContasPagar(contas, cotas);

        if (contexto.CompraCartao) compraPlanejada?.MarcarComoComprada();
        else compraPlanejada?.MarcarComoConvertidaEmContaPagar(contas.First().Id, clock.UtcNow);

        if (contexto.LiquidarNaCriacao)
            dbContext.MovimentacoesFinanceiras.AddRange(
                ContaPagarSharedHelper.AplicarLiquidacaoAutomatica(contas, request.DataLiquidacao, request.ContaBancariaId!.Value));

        var primeiraConta = contas.First();
        await dbContext.SaveChangesAsync(cancellationToken);

        if (regra is not null)
            await recorrenciaService.GerarPorRegraAsync(regra, await HorizonteDaFamiliaAsync(cancellationToken), cancellationToken);

        if (contaReceberOrigem is not null)
            await VincularContaReceberOrigemAsync(primeiraConta, contaReceberOrigem, cancellationToken);

        return await queryService.ObterPorIdAsync(primeiraConta.Id, cancellationToken)
            ?? throw new InvalidOperationException("Falha ao mapear conta criada.");
    }

    private async Task<ContaPagarDetalheResponse> CriarComMultiplosResponsaveisAsync(
        CriarContaPagarRequest request, Guid[] responsaveisIds, OrigemLancamento origem, CancellationToken cancellationToken)
    {
        helper.ValidarRecorrencia(request.DataEmissao, request.Recorrencia, request.QuantidadeParcelas);
        // INT-30: a regra de recorrência nunca era criada nesse modo; recusar é melhor que ignorar.
        if (request.Recorrencia is not null)
            throw ValidationExceptionFactory.Create(
                "Recorrencia", "Recorrência não é suportada em lançamento dividido entre vários pagadores.");
        var compraPlanejada = await helper.ObterCompraPlanejadaOrigemAsync(request.OrigemCompraPlanejadaId, cancellationToken);

        // Validate base context with first pagador
        var contexto = await helper.ValidarCriacaoOuAtualizacaoAsync(
            request.DataEmissao, request.RecebedorId, responsaveisIds[0],
            request.FormaPagamentoId, request.CartaoId, request.ContaBancariaId,
            request.DataLiquidacao, request.QuantidadeParcelas, request.Rateios, cancellationToken,
            request.DataCompra, request.ForcarProximaFatura);
        var contaReceberOrigem = await ObterContaReceberOrigemAsync(request.ContaVinculadaOrigemId, cancellationToken);

        // Validate all other responsáveis
        for (var i = 1; i < responsaveisIds.Length; i++)
        {
            var resp = await dbContext.Pessoas.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == responsaveisIds[i], cancellationToken)
                ?? throw ValidationExceptionFactory.Create("PagadoresAdicionaisIds", $"Pagador {i + 1} não encontrado.");
            if (!resp.Ativo)
                throw ValidationExceptionFactory.Create("PagadoresAdicionaisIds",
                    $"A pessoa '{resp.Nome}' está inativa e não pode ser usada em lançamentos. Reative-a no cadastro ou escolha outra pessoa.");
            if (!resp.EhPagador)
                throw ValidationExceptionFactory.Create("PagadoresAdicionaisIds", $"A pessoa '{resp.Nome}' não está marcada como pagador.");
        }

        // INT-30: cada pagador recebe a sua parte de cada componente (original, desconto, juros,
        // multa) distribuída em centavos, e o rateio proporcional ao líquido da parte. Com cartão as
        // contas são compras "Em fatura" (CriarParcelasCartao), como no lançamento simples.
        var grupoPagadoresId = Guid.NewGuid();
        var valoresPorPagador = ValoresPorPagador(request.ValoresPorPagador, request.ValorOriginal, responsaveisIds.Length);
        var descontos = ParcelamentoHelper.Distribuir(request.ValorDesconto, responsaveisIds.Length).ToArray();
        var juros = ParcelamentoHelper.Distribuir(request.ValorJuros, responsaveisIds.Length).ToArray();
        var multas = ParcelamentoHelper.Distribuir(request.ValorMulta, responsaveisIds.Length).ToArray();
        var baseRateios = helper.ConverterRateios(request.Rateios);
        var valorLiquidoBase = CalculoFinanceiro.ValorLiquido(request.ValorOriginal, request.ValorDesconto, request.ValorJuros, request.ValorMulta);
        var todasContas = new List<ContaPagar>();

        try
        {
            for (var i = 0; i < responsaveisIds.Length; i++)
            {
                var pagadorId = responsaveisIds[i];
                var liquidoPagador = CalculoFinanceiro.ValorLiquido(valoresPorPagador[i], descontos[i], juros[i], multas[i]);
                var rateiosParcela = ParcelamentoHelper.DistribuirRateios(baseRateios, liquidoPagador, valorLiquidoBase);

                var contas = contexto.CompraCartao
                    ? ContaPagar.CriarParcelasCartao(
                        request.NumeroDocumento, request.DataEmissao, pagadorId,
                        request.RecebedorId, request.FormaPagamentoId, contexto.Cartao!.Id,
                        valoresPorPagador[i], descontos[i], juros[i], multas[i],
                        request.QuantidadeParcelas, request.OrigemCompraPlanejadaId, request.Descricao,
                        request.Observacao, StatusConta.EmFaturaId, false, null,
                        origem, rateiosParcela,
                        contexto.Cartao.DiaFechamentoFatura, contexto.Cartao.DiaVencimentoFatura,
                        contexto.DataCompraCartao, contexto.DataVencimentoEfetivo)
                    : ContaPagar.CriarParcelas(
                        request.NumeroDocumento, request.DataEmissao, pagadorId,
                        request.RecebedorId, request.DataVencimento, request.FormaPagamentoId,
                        request.CartaoId, request.ContaBancariaId, valoresPorPagador[i],
                        descontos[i], juros[i], multas[i],
                        request.QuantidadeParcelas, request.OrigemCompraPlanejadaId, request.Descricao,
                        request.Observacao, StatusConta.PendenteId, false, null,
                        origem, rateiosParcela, DataReferencia.Hoje(clock));

                foreach (var conta in contas)
                    conta.DefinirGrupoPagadores(grupoPagadoresId);

                todasContas.AddRange(contas);
            }
        }
        catch (ArgumentException ex)
        {
            throw ValidationExceptionFactory.Create("ValoresPorPagador", ex.Message);
        }

        AplicarCodigoPagamento(todasContas, request.CodigoPagamento);
        dbContext.ContasPagar.AddRange(todasContas);
        dbContext.RateiosContaGerencial.AddRange(todasContas.SelectMany(x => x.Rateios));

        if (contexto.CompraCartao) compraPlanejada?.MarcarComoComprada();
        else compraPlanejada?.MarcarComoConvertidaEmContaPagar(todasContas.First().Id, clock.UtcNow);

        // A liquidação automática vale para a parte de todos os pagadores, não só a do primeiro.
        if (contexto.LiquidarNaCriacao)
            dbContext.MovimentacoesFinanceiras.AddRange(
                ContaPagarSharedHelper.AplicarLiquidacaoAutomatica(
                    todasContas, request.DataLiquidacao, request.ContaBancariaId!.Value));

        await dbContext.SaveChangesAsync(cancellationToken);

        var primeira = todasContas.First();
        if (contaReceberOrigem is not null)
            await VincularContaReceberOrigemAsync(primeira, contaReceberOrigem, cancellationToken);

        return await queryService.ObterPorIdAsync(primeira.Id, cancellationToken)
            ?? throw new InvalidOperationException("Falha ao mapear conta criada.");
    }

    /// <summary>
    /// Valor original de cada pagador: o informado (que precisa fechar o total, com o mesmo sinal)
    /// ou a divisão igual em centavos.
    /// </summary>
    internal static decimal[] ValoresPorPagador(IReadOnlyCollection<decimal>? informados, decimal valorOriginal, int quantidade)
    {
        // Como no contrato: sem um valor para cada pagador, divide igualmente.
        if (informados is null || informados.Count != quantidade)
            return ParcelamentoHelper.Distribuir(valorOriginal, quantidade).ToArray();

        if (informados.Sum() != valorOriginal)
            throw ValidationExceptionFactory.Create(
                "ValoresPorPagador", "A soma dos valores por pagador deve fechar o valor original.");

        if (informados.Any(x => x == 0 || Math.Sign(x) != Math.Sign(valorOriginal)))
            throw ValidationExceptionFactory.Create(
                "ValoresPorPagador", "Cada valor por pagador deve ser diferente de zero e ter o mesmo sinal do total.");

        return informados.ToArray();
    }

    /// <summary>Valida o vínculo de origem antes de gravar qualquer coisa.</summary>
    private async Task<ContaReceber?> ObterContaReceberOrigemAsync(Guid? contaReceberOrigemId, CancellationToken cancellationToken)
    {
        if (!contaReceberOrigemId.HasValue)
            return null;

        return await dbContext.ContasReceber
            .SingleOrDefaultAsync(x => x.Id == contaReceberOrigemId.Value, cancellationToken)
            ?? throw ValidationExceptionFactory.Create(
                "ContaVinculadaOrigemId",
                "Conta a receber de origem não encontrada.");
    }

    private async Task VincularContaReceberOrigemAsync(
        ContaPagar novaConta,
        ContaReceber contaReceber,
        CancellationToken cancellationToken)
    {
        novaConta.VincularContaContraria(contaReceber.Id, TipoContaVinculada.Receber);
        contaReceber.VincularContaContraria(novaConta.Id, TipoContaVinculada.Pagar);
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
