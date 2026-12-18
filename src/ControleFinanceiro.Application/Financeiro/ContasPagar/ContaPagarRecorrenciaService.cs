using ControleFinanceiro.Application.Financeiro.Participantes;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Faturas;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Application.Financeiro.ContasPagar;

public interface IContaPagarRecorrenciaService
{
    Task<ContaPagarDetalheResponse?> AtualizarAsync(Guid id, AtualizarContaPagarRequest request, CancellationToken cancellationToken);
    Task<ContaPagarDetalheResponse?> AlterarFuturasAsync(Guid id, AtualizarContaPagarRequest request, CancellationToken cancellationToken);
    Task<ContaPagarDetalheResponse?> GerarOcorrenciasAsync(Guid id, GerarOcorrenciasRecorrenciaRequest request, CancellationToken cancellationToken);
    Task<int> GerarPorRegraAsync(RegraRecorrencia regra, DateOnly ateData, CancellationToken cancellationToken, DateOnly? dataReferencia = null);
    Task CancelarFuturasNaoPagasAsync(Guid regraId, DateOnly aPartirDe, CancellationToken cancellationToken);
    Task<ContaPagarDetalheResponse?> PausarRecorrenciaAsync(Guid id, CancellationToken cancellationToken);
    Task<ContaPagarDetalheResponse?> EncerrarRecorrenciaAsync(Guid id, EncerrarRecorrenciaRequest request, CancellationToken cancellationToken);
}

public sealed class ContaPagarRecorrenciaService(
    IAppDbContext dbContext,
    IContaPagarQueryService queryService,
    ContaPagarSharedHelper helper,
    ILogger<ContaPagarRecorrenciaService> logger,
    IAtomicOperation atomico,
    IClock clock,
    ParticipantesContaHelper participantes,
    Reembolsos.IReembolsoRecorrenteService reembolsoRecorrente) : IContaPagarRecorrenciaService
{
    /// <summary>
    /// A edição que cria uma regra de recorrência grava a conta e gera as ocorrências na mesma
    /// transação: se a geração falhar, a regra não fica ativa sem ocorrências (INT-08).
    /// </summary>
    public Task<ContaPagarDetalheResponse?> AtualizarAsync(Guid id, AtualizarContaPagarRequest request, CancellationToken cancellationToken) =>
        atomico.ExecutarAsync(() => AtualizarNaTransacaoAsync(id, request, cancellationToken), cancellationToken);

    private async Task<ContaPagarDetalheResponse?> AtualizarNaTransacaoAsync(Guid id, AtualizarContaPagarRequest request, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasPagar.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;
        // Edição: valida a data de liquidação informada (não futura), aceita a quantidade de parcelas
        // que a conta já tem (teto de 120 é só da criação) e não reavalia descrição que não mudou.
        ControleFinanceiro.Application.Financeiro.Common.RegrasLancamentoConta.Garantir(
            request.NumeroDocumento, request.Descricao, request.Observacao,
            request.ValorDesconto, request.ValorJuros, request.ValorMulta, request.QuantidadeParcelas,
            request.DataLiquidacao, DataReferencia.Hoje(clock), receber: false,
            maximoParcelas: conta.QuantidadeParcelas, descricaoAtual: conta.Descricao);

        helper.GarantirQueNaoEhContaDaFatura(conta);
        await helper.BloquearSeFaturaFechadaOuPagaAsync([conta], cancellationToken);

        if (request.QuantidadeParcelas != conta.QuantidadeParcelas)
            throw helper.CriarErroValidacao("QuantidadeParcelas", "Não é permitido alterar o parcelamento na edição.");

        helper.ValidarRecorrencia(request.DataEmissao, request.Recorrencia, request.QuantidadeParcelas);

        Guid? regraRecorrenciaCriadaId = null;
        if (!conta.RegraRecorrenciaId.HasValue && request.Recorrencia is not null)
        {
            var novaRegra = helper.CriarRegraRecorrencia(request, request.Recorrencia);
            dbContext.RegrasRecorrencia.Add(novaRegra);
            await Cadastros.Pessoas.PessoaAvulsaAppService.PromoverParaRecorrenciaAsync(
                dbContext, [request.RecebedorId, request.PagadorId], cancellationToken);
            regraRecorrenciaCriadaId = novaRegra.Id;
        }

        if (conta.RegraRecorrenciaId.HasValue)
        {
            var regra = await dbContext.RegrasRecorrencia.SingleAsync(x => x.Id == conta.RegraRecorrenciaId.Value, cancellationToken);

            if (!regra.PermiteEdicaoOcorrenciaIndividual)
                throw helper.CriarErroValidacao("Recorrencia", "A regra atual não permite edição pontual da ocorrência.");

            // R2-BE-33: regra encerrada não é reescrita pela edição de uma ocorrência antiga.
            if (request.Recorrencia is not null && !regra.Encerrada)
            {
                helper.GarantirResponsavelRecorrencia(request.PagadorId);
                regra.Atualizar(
                    helper.MapearTipoPeriodicidadeDominio(request.Recorrencia.TipoPeriodicidade),
                    helper.MapearTipoDiaDominio(request.Recorrencia.TipoDia),
                    request.Recorrencia.DiaOrdemMensal,
                    helper.ResolveDataInicioRecorrencia(request.DataEmissao, request.Recorrencia),
                    helper.ResolveDataFimRecorrencia(request.Recorrencia),
                    request.Recorrencia.PermiteEdicaoOcorrenciaIndividual,
                    request.Recorrencia.Observacao,
                    ContaPagarSharedHelper.SerializarTemplate(request));
            }
        }

        var contexto = await helper.ValidarCriacaoOuAtualizacaoAsync(
            request.DataEmissao, request.RecebedorId, request.PagadorId,
            request.FormaPagamentoId, request.CartaoId, request.ContaBancariaId,
            request.DataLiquidacao, request.QuantidadeParcelas, request.Rateios, cancellationToken,
            request.DataCompra, request.ForcarProximaFatura);

        var dataVencimentoAnterior = conta.DataVencimento;
        var cartaoIdAnterior = conta.CartaoId;
        var vencimentoEfetivo = contexto.DataVencimentoEfetivo;
        if (!vencimentoEfetivo.HasValue && contexto.CompraCartao && request.Recorrencia is not null)
            vencimentoEfetivo = FaturaCartaoCompetencia.Calcular(contexto.DataCompraCartao ?? request.DataEmissao,
                contexto.Cartao!.DiaFechamentoFatura, contexto.Cartao.DiaVencimentoFatura).DataVencimento;
        var requestEfetivo = vencimentoEfetivo.HasValue
            ? request with { DataVencimento = vencimentoEfetivo.Value }
            : request;
        // Conta liquidada não é editável, mas vincular recorrência automática sem
        // mudar nenhum campo é permitido: a regra gera as ocorrências futuras e o
        // lançamento liquidado fica como está.
        var somenteVinculoRecorrencia = conta.StatusContaId == StatusConta.LiquidadaId
            && regraRecorrenciaCriadaId.HasValue
            && request.Descricao == conta.Descricao
            && request.ValorOriginal == conta.ValorOriginal
            && requestEfetivo.DataVencimento == conta.DataVencimento
            && request.DataEmissao == conta.DataEmissao
            && request.PagadorId == conta.PagadorId
            && request.RecebedorId == conta.RecebedorId
            && request.FormaPagamentoId == conta.FormaPagamentoId
            && request.ContaBancariaId == conta.ContaBancariaId
            && request.Observacao == conta.Observacao;
        if (!somenteVinculoRecorrencia)
            helper.AtualizarContaExistente(conta, requestEfetivo);
        if (request.CodigoPagamento is not null)
        {
            try
            {
                conta.DefinirCodigoPagamento(CodigoPagamentoContaHelper.Interpretar(request.CodigoPagamento));
            }
            catch (ArgumentException ex)
            {
                throw helper.CriarErroValidacao("CodigoPagamento", ex.Message.Split(" (Parameter", 2)[0]);
            }
        }
        if (regraRecorrenciaCriadaId.HasValue)
        {
            // VincularRecorrencia barra conta liquidada (GarantirEditavel); no vínculo
            // sem edição de campos, o caminho é o VincularRecorrenciaSemEditar.
            if (somenteVinculoRecorrencia)
                conta.VincularRecorrenciaSemEditar(regraRecorrenciaCriadaId.Value);
            else
                conta.VincularRecorrencia(regraRecorrenciaCriadaId.Value);
        }

        if (!somenteVinculoRecorrencia)
        {
            await helper.SincronizarRateiosContaAsync(conta, cancellationToken);
            await participantes.SubstituirContaPagarAsync(conta, request.Participantes, cancellationToken);
        }

        if (contexto.LiquidarNaCriacao &&
            !await dbContext.MovimentacoesFinanceiras.AnyAsync(
                x => x.ContaPagarId == conta.Id && x.StatusMovimentacaoId != StatusMovimentacao.CanceladaId, cancellationToken))
        {
            // Data efetiva da baixa (a informada, ou a emissão na forma com baixa automática, mais o
            // deslocamento da parcela): também não pode ser futura.
            ControleFinanceiro.Application.Financeiro.Common.RegrasLancamentoConta.GarantirDataLiquidacao(
                (request.DataLiquidacao ?? conta.DataEmissao).AddMonths(conta.NumeroParcela - 1), DataReferencia.Hoje(clock), receber: false);
            dbContext.MovimentacoesFinanceiras.AddRange(
                ContaPagarSharedHelper.AplicarLiquidacaoAutomatica([conta], request.DataLiquidacao, request.ContaBancariaId!.Value));
        }

        // R2-BE-03: a guarda do início olha a fatura de origem; com o cartão/vencimento novos, a
        // fatura de destino também não pode estar fechada ou paga.
        if (conta.CartaoId != cartaoIdAnterior || conta.DataVencimento != dataVencimentoAnterior)
            await helper.BloquearSeFaturaFechadaOuPagaAsync([conta], cancellationToken);

        await ReatribuirFaturasCartaoAsync([(conta, cartaoIdAnterior, dataVencimentoAnterior)], cancellationToken);

        // Propagação para parcelas do mesmo grupo
        var propagarParcelas = conta.GrupoParcelamentoId.HasValue &&
            (conta.NumeroParcela == 1 || request.AtualizarParcelasFuturas);
        if (propagarParcelas)
        {
            var grupoId = conta.GrupoParcelamentoId!.Value;
            var parcelasFuturas = await dbContext.ContasPagar
                .Where(x => x.GrupoParcelamentoId == grupoId
                         && x.Id != conta.Id
                         && x.DataVencimento >= conta.DataVencimento
                         && x.StatusContaId != StatusConta.LiquidadaId
                         && x.StatusContaId != StatusConta.CanceladaId)
                .ToListAsync(cancellationToken);

            var estadosAnteriores = parcelasFuturas
                .Select(x => (Conta: x, CartaoIdAnterior: x.CartaoId, DataVencimentoAnterior: x.DataVencimento))
                .ToArray();
            foreach (var parcela in parcelasFuturas)
            {
                helper.AtualizarParcelaDoGrupo(parcela, request);
                await helper.SincronizarRateiosContaAsync(parcela, cancellationToken);
            }
            await participantes.PropagarContasPagarAsync(conta, parcelasFuturas, request.Participantes, cancellationToken);

            // R2-BE-02/03: a troca ou retirada do cartão também leva as parcelas seguintes para
            // outras faturas; valem a guarda de destino e o ajuste do vínculo com a fatura.
            if (estadosAnteriores.Any(x => x.Conta.CartaoId != x.CartaoIdAnterior))
                await helper.BloquearSeFaturaFechadaOuPagaAsync(parcelasFuturas, cancellationToken);
            await ReatribuirFaturasCartaoAsync(estadosAnteriores, cancellationToken);
        }

        // Cotas editadas numa ocorrência valem para as ocorrências futuras da recorrência.
        if (request.Participantes is not null && conta.RegraRecorrenciaId.HasValue && !somenteVinculoRecorrencia)
        {
            var futurasDaRegra = await dbContext.ContasPagar
                .Where(x => x.RegraRecorrenciaId == conta.RegraRecorrenciaId
                         && x.Id != conta.Id
                         && x.DataVencimento > conta.DataVencimento
                         && x.StatusContaId != StatusConta.LiquidadaId
                         && x.StatusContaId != StatusConta.ParcialId
                         && x.StatusContaId != StatusConta.CanceladaId)
                .ToListAsync(cancellationToken);
            await participantes.PropagarContasPagarAsync(conta, futurasDaRegra, request.Participantes, cancellationToken);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        if (regraRecorrenciaCriadaId.HasValue)
        {
            var regra = await dbContext.RegrasRecorrencia.SingleAsync(x => x.Id == regraRecorrenciaCriadaId.Value, cancellationToken);
            await GerarPorRegraAsync(
                regra,
                await HorizonteRecorrencia.LimiteDaFamiliaAsync(dbContext, DataReferencia.Hoje(clock), cancellationToken),
                cancellationToken);
        }

        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }

    public async Task<ContaPagarDetalheResponse?> AlterarFuturasAsync(Guid id, AtualizarContaPagarRequest request, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasPagar.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;
        // Edição: valida a data de liquidação informada (não futura), aceita a quantidade de parcelas
        // que a conta já tem (teto de 120 é só da criação) e não reavalia descrição que não mudou.
        ControleFinanceiro.Application.Financeiro.Common.RegrasLancamentoConta.Garantir(
            request.NumeroDocumento, request.Descricao, request.Observacao,
            request.ValorDesconto, request.ValorJuros, request.ValorMulta, request.QuantidadeParcelas,
            request.DataLiquidacao, DataReferencia.Hoje(clock), receber: false,
            maximoParcelas: conta.QuantidadeParcelas, descricaoAtual: conta.Descricao);

        // R2-BE-04: mesmas guardas da edição unitária.
        helper.GarantirQueNaoEhContaDaFatura(conta);

        var regra = await helper.ObterRegraRecorrenciaObrigatoriaAsync(conta, cancellationToken);
        helper.ValidarRecorrencia(request.DataEmissao, request.Recorrencia, request.QuantidadeParcelas);

        var recorrencia = request.Recorrencia ?? new RecorrenciaConfigRequest(
            ContaPagarSharedHelper.MapearTipoPeriodicidadeContrato(regra.TipoPeriodicidade),
            ContaPagarSharedHelper.MapearTipoDiaContrato(regra.TipoDia),
            regra.DiaOrdemMensal, regra.DataInicio, regra.DataFim,
            regra.PermiteEdicaoOcorrenciaIndividual, regra.Observacao);

        // Referências (pessoas, forma, cartão, contas gerenciais) são as mesmas em todas as
        // ocorrências: validadas uma única vez. A fatura de cada mês é verificada em lote abaixo.
        var contexto = await helper.ValidarCriacaoOuAtualizacaoAsync(
            request.DataEmissao, request.RecebedorId, request.PagadorId,
            request.FormaPagamentoId, request.CartaoId, request.ContaBancariaId,
            request.DataLiquidacao, request.QuantidadeParcelas, request.Rateios, cancellationToken,
            request.DataCompra, request.ForcarProximaFatura);

        // Em conta de cartão o vencimento é o da fatura da compra (como na edição unitária), não o
        // vencimento informado no request: senão a série inteira mudaria de competência.
        var requestBase = contexto.DataVencimentoEfetivo.HasValue
            ? request with { DataVencimento = contexto.DataVencimentoEfetivo.Value }
            : request;

        helper.GarantirResponsavelRecorrencia(request.PagadorId);
        regra.Atualizar(
            helper.MapearTipoPeriodicidadeDominio(recorrencia.TipoPeriodicidade),
            helper.MapearTipoDiaDominio(recorrencia.TipoDia),
            recorrencia.DiaOrdemMensal,
            helper.ResolveDataInicioRecorrencia(request.DataEmissao, recorrencia),
            helper.ResolveDataFimRecorrencia(recorrencia),
            recorrencia.PermiteEdicaoOcorrenciaIndividual,
            recorrencia.Observacao,
            ContaPagarSharedHelper.SerializarTemplate(request));

        var contasFuturas = await dbContext.ContasPagar
            .Where(x => x.RegraRecorrenciaId == regra.Id &&
                        x.DataVencimento >= conta.DataVencimento &&
                        x.StatusContaId != StatusConta.LiquidadaId &&
                        x.StatusContaId != StatusConta.ParcialId &&
                        x.StatusContaId != StatusConta.CanceladaId)
            .OrderBy(x => x.DataVencimento)
            .ToListAsync(cancellationToken);

        // Fatura de origem de cada ocorrência afetada.
        await helper.BloquearSeFaturaFechadaOuPagaAsync(contasFuturas, cancellationToken);

        var estadosAnteriores = contasFuturas
            .Select(x => (Conta: x, CartaoIdAnterior: x.CartaoId, DataVencimentoAnterior: x.DataVencimento))
            .ToArray();
        var vencimentoReferencia = conta.DataVencimento;
        foreach (var contaFutura in contasFuturas)
        {
            var mesOffset = RecorrenciaDateHelper.CalculateMonthOffset(vencimentoReferencia, contaFutura.DataVencimento);
            var requestAjustado = ContaPagarSharedHelper.AjustarRequestParaMes(requestBase, mesOffset);
            helper.AtualizarContaExistente(contaFutura, requestAjustado);
            await helper.SincronizarRateiosContaAsync(contaFutura, cancellationToken);
        }

        if (request.Participantes is not null && contasFuturas.Count > 0)
        {
            await participantes.SubstituirContaPagarAsync(contasFuturas[0], request.Participantes, cancellationToken);
            await participantes.PropagarContasPagarAsync(contasFuturas[0], contasFuturas.Skip(1).ToArray(), request.Participantes, cancellationToken);
        }

        // Fatura de destino (cartão ou vencimento novos) e vínculo com a fatura.
        await helper.BloquearSeFaturaFechadaOuPagaAsync(contasFuturas, cancellationToken);
        await ReatribuirFaturasCartaoAsync(estadosAnteriores, cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);
        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }

    public async Task<ContaPagarDetalheResponse?> GerarOcorrenciasAsync(Guid id, GerarOcorrenciasRecorrenciaRequest request, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasPagar.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;

        var regra = await helper.ObterRegraRecorrenciaObrigatoriaAsync(conta, cancellationToken);

        if (!regra.Ativa)
            throw helper.CriarErroValidacao("Recorrencia", "A recorrência está pausada ou encerrada.");

        // R2-BE-31: a geração manual pode passar do horizonte rolante, mas tem teto.
        HorizonteRecorrencia.ValidarGeracaoManual(
            request.AteData,
            DataReferencia.Hoje(clock),
            await HorizonteRecorrencia.ObterConfiguracaoAsync(dbContext, cancellationToken));

        await GerarPorRegraAsync(regra, request.AteData, cancellationToken);
        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }

    public async Task<int> GerarPorRegraAsync(RegraRecorrencia regra, DateOnly ateData, CancellationToken cancellationToken, DateOnly? dataReferencia = null)
    {
        // Ocorrência na lixeira conta como gerada: a regra não a recria (e a restauração não duplica o mês).
        var existentes = await dbContext.ContasPagar.AsNoTracking()
            .IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira)
            .Where(x => x.RegraRecorrenciaId == regra.Id)
            .OrderBy(x => x.DataVencimento)
            .Select(x => new { x.DataVencimento, x.DataEmissao, x.DataCompra, x.Origem, x.CompetenciaRecorrencia })
            .ToArrayAsync(cancellationToken);
        // Mês já gerado pela regra continua tratado mesmo que o vencimento da ocorrência tenha sido
        // movido: é a mesma identidade do índice único (regra, competência).
        var competenciasGeradas = existentes
            .Where(x => x.CompetenciaRecorrencia.HasValue)
            .Select(x => x.CompetenciaRecorrencia!.Value.AddMonths(1).AddDays(-1))
            .ToArray();
        var template = ContaPagarSharedHelper.DesserializarTemplate(regra.TemplateJson);

        var recebedorExiste = await dbContext.Pessoas.AsNoTracking()
            .AnyAsync(p => p.Id == template.RecebedorId, cancellationToken);
        if (!recebedorExiste)
        {
            logger.LogWarning("Recorrência {RegraId}: RecebedorId {RecebedorId} não existe em Pessoas. Geração ignorada.", regra.Id, template.RecebedorId);
            return 0;
        }

        IEnumerable<DateOnly> datasPendentes;
        DateOnly? dataCompraOrigem = null;

        if (template.CartaoId.HasValue)
        {
            var limite = await HorizonteRecorrencia.LimiteDaFamiliaAsync(
                dbContext, dataReferencia ?? DataReferencia.Hoje(clock), cancellationToken);
            if (ateData > limite) ateData = limite;
            var cartao = await dbContext.Cartoes.AsNoTracking()
                .SingleAsync(x => x.Id == template.CartaoId.Value, cancellationToken);
            var origem = existentes.FirstOrDefault(x => x.Origem != OrigemLancamento.Recorrencia)
                ?? existentes.FirstOrDefault();
            if (origem is not null)
            {
                template = template with { DataVencimento = origem.DataVencimento, DataEmissao = origem.DataEmissao };
                dataCompraOrigem = origem.DataCompra ?? origem.DataEmissao;
            }
            // A identidade de uma ocorrência mensal é o mês da fatura, não o dia da compra.
            // Inclui canceladas e liquidadas para não recriar uma ocorrência já tratada.
            var mesesExistentes = existentes.Select(x => x.DataVencimento).Concat(competenciasGeradas)
                .Select(x => (x.Year, x.Month)).ToHashSet();
            var inicio = new DateOnly(template.DataVencimento.Year, template.DataVencimento.Month, 1);
            datasPendentes = regra.CalcularDatasPendentes([], ateData)
                .Select(data => new DateOnly(data.Year, data.Month,
                    Math.Min(cartao.DiaVencimentoFatura, DateTime.DaysInMonth(data.Year, data.Month))))
                .Where(data => data >= inicio && data <= ateData && !mesesExistentes.Contains((data.Year, data.Month)))
                .Distinct();
        }
        else
        {
            datasPendentes = regra.CalcularDatasPendentes(
                existentes.Select(x => x.DataVencimento).Concat(competenciasGeradas).ToArray(), ateData);
        }

        var hoje = dataReferencia ?? DataReferencia.Hoje(clock);
        var novasContas = datasPendentes
            .Select(data => ContaPagarSharedHelper.CriarOcorrenciaRecorrente(template, regra.Id, data, hoje, dataCompraOrigem))
            .ToArray();
        if (novasContas.Length == 0)
        {
            // Reembolso recorrente: completa as ocorrências que ainda não têm (idempotente).
            await reembolsoRecorrente.GerarAsync(regra, cancellationToken);
            return 0;
        }
        AplicarCodigosDaCompetencia(regra, novasContas);
        dbContext.ContasPagar.AddRange(novasContas);
        dbContext.RateiosContaGerencial.AddRange(novasContas.SelectMany(x => x.Rateios));
        await participantes.CopiarParaOcorrenciasPagarAsync(regra.Id, novasContas, cancellationToken);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ConflitoDeGravacaoConcorrente.Eh(ex))
        {
            // INT-09: outra geração simultânea (worker, "Retomar", "Gerar ocorrências") gravou os
            // mesmos meses primeiro (índice único ou deadlock no mesmo índice). A gravação falhou
            // inteira; descarta o pendente e trata como já gerado.
            dbContext.LimparChangeTracker();
            logger.LogInformation("Recorrência {RegraId}: ocorrências já geradas por outra execução.", regra.Id);
            return 0;
        }
        // Cada ocorrência nova ganha o reembolso recorrente da despesa, quando houver.
        await reembolsoRecorrente.GerarAsync(regra, cancellationToken);
        return novasContas.Length;
    }

    /// <summary>Ocorrência nova nasce com o código que a regra guardou para a competência dela.</summary>
    private static void AplicarCodigosDaCompetencia(RegraRecorrencia regra, IEnumerable<ContaPagar> contas)
    {
        if (string.IsNullOrWhiteSpace(regra.CodigosPagamentoJson)) return;
        foreach (var conta in contas)
        {
            var codigo = regra.ObterCodigoPagamento(conta.CompetenciaRecorrencia ?? conta.DataVencimento);
            if (codigo is not null && CodigoPagamento.TentarAnalisar(codigo, out var analisado, out _))
                conta.DefinirCodigoPagamento(analisado);
        }
    }

    public async Task CancelarFuturasNaoPagasAsync(Guid regraId, DateOnly aPartirDe, CancellationToken cancellationToken)
    {
        // Ocorrências de cartão ficam EmFatura desde a criação: cancela as de faturas de meses
        // posteriores ao de referência (a do mês corrente segue o mesmo tratamento das Pendentes).
        var fimMes = new DateOnly(aPartirDe.Year, aPartirDe.Month, DateTime.DaysInMonth(aPartirDe.Year, aPartirDe.Month));
        var contasFuturas = await dbContext.ContasPagar
            .Where(x => x.RegraRecorrenciaId == regraId &&
                        (x.StatusContaId == StatusConta.FuturoId ||
                         (x.StatusContaId == StatusConta.EmFaturaId && x.DataVencimento > fimMes)))
            .ToListAsync(cancellationToken);

        foreach (var conta in contasFuturas)
        {
            conta.CancelarPorPausaRecorrencia();
        }

        // Reembolsos (Futuro) das ocorrências canceladas pela pausa saem junto; a retomada os reativa.
        await reembolsoRecorrente.CancelarDasOcorrenciasAsync(
            contasFuturas.Where(x => x.StatusContaId == StatusConta.CanceladaId).Select(x => x.Id).ToArray(),
            porPausa: true, cancellationToken);
    }

    public async Task<ContaPagarDetalheResponse?> PausarRecorrenciaAsync(Guid id, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasPagar.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;

        var regra = await helper.ObterRegraRecorrenciaObrigatoriaAsync(conta, cancellationToken);
        regra.Pausar();

        var hoje = DataReferencia.Hoje(clock);
        await CancelarFuturasNaoPagasAsync(regra.Id, hoje, cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);
        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }

    public async Task<ContaPagarDetalheResponse?> EncerrarRecorrenciaAsync(Guid id, EncerrarRecorrenciaRequest request, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasPagar.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;

        var regra = await helper.ObterRegraRecorrenciaObrigatoriaAsync(conta, cancellationToken);
        regra.Encerrar(request.DataFim);

        var contasPosteriores = await dbContext.ContasPagar
            .Where(x => x.RegraRecorrenciaId == regra.Id &&
                        x.DataVencimento > request.DataFim &&
                        x.StatusContaId != StatusConta.LiquidadaId &&
                        x.StatusContaId != StatusConta.ParcialId &&
                        x.StatusContaId != StatusConta.CanceladaId)
            .ToListAsync(cancellationToken);

        foreach (var contaPosterior in contasPosteriores)
        {
            contaPosterior.Cancelar();
        }

        // Encerrar a despesa não deixa reembolso órfão: os reembolsos em aberto das ocorrências canceladas
        // são cancelados junto (os liquidados ficam).
        await reembolsoRecorrente.CancelarDasOcorrenciasAsync(
            contasPosteriores.Select(x => x.Id).ToArray(), porPausa: false, cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);
        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }

    /// <summary>
    /// R2-BE-02: mantém <see cref="ContaPagar.FaturaCartaoId"/> coerente com o cartão e o vencimento
    /// depois de uma edição. Sem cartão, o vínculo é desfeito (senão a conta passaria a ser tratada
    /// como a conta consolidada da fatura); com cartão ou vencimento trocados, aponta para a fatura
    /// da nova competência, ou fica sem vínculo até ela existir.
    /// </summary>
    private async Task ReatribuirFaturasCartaoAsync(
        IReadOnlyCollection<(ContaPagar Conta, Guid? CartaoIdAnterior, DateOnly DataVencimentoAnterior)> contas,
        CancellationToken cancellationToken)
    {
        var alteradas = new List<ContaPagar>();
        foreach (var (conta, cartaoIdAnterior, dataVencimentoAnterior) in contas)
        {
            if (!conta.CartaoId.HasValue)
            {
                if (cartaoIdAnterior.HasValue && conta.FaturaCartaoId.HasValue) conta.ReatribuirFaturaCartao(null);
                continue;
            }

            if (conta.CartaoId != cartaoIdAnterior || conta.DataVencimento != dataVencimentoAnterior)
                alteradas.Add(conta);
        }

        if (alteradas.Count == 0) return;

        var cartaoIds = alteradas.Select(x => x.CartaoId!.Value).Distinct().ToArray();
        var cartoes = await dbContext.Cartoes.AsNoTracking()
            .Where(x => cartaoIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        var faturas = (await dbContext.FaturasCartao.AsNoTracking()
                .Where(x => cartaoIds.Contains(x.CartaoId))
                .Select(x => new { x.Id, x.CartaoId, x.Competencia })
                .ToListAsync(cancellationToken))
            .GroupBy(x => (x.CartaoId, x.Competencia))
            .ToDictionary(g => g.Key, g => g.First().Id);

        foreach (var conta in alteradas)
        {
            if (!cartoes.TryGetValue(conta.CartaoId!.Value, out var cartao)) continue;

            var competencia = ItensDaFatura.CompetenciaDaCompra(conta.DataVencimento, cartao);
            conta.ReatribuirFaturaCartao(
                faturas.TryGetValue((cartao.Id, competencia), out var faturaId) ? faturaId : null);
        }
    }
}
