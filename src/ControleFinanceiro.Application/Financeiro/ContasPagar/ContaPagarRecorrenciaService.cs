using ControleFinanceiro.Application.Common.Persistence;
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
    IClock clock) : IContaPagarRecorrenciaService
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

        await BloquearSeFaturaFechadaOuPagaAsync(conta, cancellationToken);

        if (request.QuantidadeParcelas != conta.QuantidadeParcelas)
            throw helper.CriarErroValidacao("QuantidadeParcelas", "Não é permitido alterar o parcelamento na edição.");

        helper.ValidarRecorrencia(request.DataEmissao, request.Recorrencia, request.QuantidadeParcelas);

        Guid? regraRecorrenciaCriadaId = null;
        if (!conta.RegraRecorrenciaId.HasValue && request.Recorrencia is not null)
        {
            var novaRegra = helper.CriarRegraRecorrencia(request, request.Recorrencia);
            dbContext.RegrasRecorrencia.Add(novaRegra);
            regraRecorrenciaCriadaId = novaRegra.Id;
        }

        if (conta.RegraRecorrenciaId.HasValue)
        {
            var regra = await dbContext.RegrasRecorrencia.SingleAsync(x => x.Id == conta.RegraRecorrenciaId.Value, cancellationToken);

            if (!regra.PermiteEdicaoOcorrenciaIndividual)
                throw helper.CriarErroValidacao("Recorrencia", "A regra atual não permite edição pontual da ocorrência.");

            if (request.Recorrencia is not null)
            {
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
        var vencimentoEfetivo = contexto.DataVencimentoEfetivo;
        if (!vencimentoEfetivo.HasValue && contexto.CompraCartao && request.Recorrencia is not null)
            vencimentoEfetivo = FaturaCartaoCompetencia.Calcular(contexto.DataCompraCartao ?? request.DataEmissao,
                contexto.Cartao!.DiaFechamentoFatura, contexto.Cartao.DiaVencimentoFatura).DataVencimento;
        var requestEfetivo = vencimentoEfetivo.HasValue
            ? request with { DataVencimento = vencimentoEfetivo.Value }
            : request;
        helper.AtualizarContaExistente(conta, requestEfetivo);
        if (regraRecorrenciaCriadaId.HasValue) conta.VincularRecorrencia(regraRecorrenciaCriadaId.Value);

        await helper.SincronizarRateiosContaAsync(conta, cancellationToken);

        if (contexto.LiquidarNaCriacao &&
            !await dbContext.MovimentacoesFinanceiras.AnyAsync(x => x.ContaPagarId == conta.Id, cancellationToken))
        {
            dbContext.MovimentacoesFinanceiras.AddRange(
                ContaPagarSharedHelper.AplicarLiquidacaoAutomatica([conta], request.DataLiquidacao, request.ContaBancariaId!.Value));
        }

        await helper.CancelarMovimentacaoEconomicaAsync(conta, cancellationToken);
        await ReatribuirFaturaCartaoSeNecessarioAsync(conta, dataVencimentoAnterior, cancellationToken);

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

            foreach (var parcela in parcelasFuturas)
            {
                var requestParcela = request with { DataVencimento = parcela.DataVencimento };
                helper.AtualizarContaExistente(parcela, requestParcela);
                await helper.SincronizarRateiosContaAsync(parcela, cancellationToken);
                await helper.CancelarMovimentacaoEconomicaAsync(parcela, cancellationToken);
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        if (regraRecorrenciaCriadaId.HasValue)
        {
            var regra = await dbContext.RegrasRecorrencia.SingleAsync(x => x.Id == regraRecorrenciaCriadaId.Value, cancellationToken);
            var horizonte = DataReferencia.Hoje(clock).AddMonths(6);
            await GerarPorRegraAsync(regra, new DateOnly(horizonte.Year, horizonte.Month,
                DateTime.DaysInMonth(horizonte.Year, horizonte.Month)), cancellationToken);
        }

        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }

    public async Task<ContaPagarDetalheResponse?> AlterarFuturasAsync(Guid id, AtualizarContaPagarRequest request, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasPagar.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;

        var regra = await helper.ObterRegraRecorrenciaObrigatoriaAsync(conta, cancellationToken);
        helper.ValidarRecorrencia(request.DataEmissao, request.Recorrencia, request.QuantidadeParcelas);

        var recorrencia = request.Recorrencia ?? new RecorrenciaConfigRequest(
            ContaPagarSharedHelper.MapearTipoPeriodicidadeContrato(regra.TipoPeriodicidade),
            ContaPagarSharedHelper.MapearTipoDiaContrato(regra.TipoDia),
            regra.DiaOrdemMensal, regra.DataInicio, regra.DataFim,
            regra.PermiteEdicaoOcorrenciaIndividual, regra.Observacao);

        await helper.ValidarCriacaoOuAtualizacaoAsync(
            request.DataEmissao, request.RecebedorId, request.PagadorId,
            request.FormaPagamentoId, request.CartaoId, request.ContaBancariaId,
            request.DataLiquidacao, request.QuantidadeParcelas, request.Rateios, cancellationToken,
            request.DataCompra, request.ForcarProximaFatura);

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
                        x.StatusContaId != StatusConta.CanceladaId)
            .OrderBy(x => x.DataVencimento)
            .ToListAsync(cancellationToken);

        foreach (var contaFutura in contasFuturas)
        {
            var mesOffset = RecorrenciaDateHelper.CalculateMonthOffset(conta.DataVencimento, contaFutura.DataVencimento);
            var requestAjustado = ContaPagarSharedHelper.AjustarRequestParaMes(request, mesOffset);
            helper.AtualizarContaExistente(contaFutura, requestAjustado);
            await helper.SincronizarRateiosContaAsync(contaFutura, cancellationToken);
            await helper.ValidarCriacaoOuAtualizacaoAsync(
                requestAjustado.DataEmissao, requestAjustado.RecebedorId, requestAjustado.PagadorId,
                requestAjustado.FormaPagamentoId, requestAjustado.CartaoId, requestAjustado.ContaBancariaId,
                requestAjustado.DataLiquidacao, requestAjustado.QuantidadeParcelas, requestAjustado.Rateios, cancellationToken,
                requestAjustado.DataCompra, request.ForcarProximaFatura);
            await helper.CancelarMovimentacaoEconomicaAsync(contaFutura, cancellationToken);
        }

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

        await GerarPorRegraAsync(regra, request.AteData, cancellationToken);
        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }

    public async Task<int> GerarPorRegraAsync(RegraRecorrencia regra, DateOnly ateData, CancellationToken cancellationToken, DateOnly? dataReferencia = null)
    {
        var existentes = await dbContext.ContasPagar.AsNoTracking()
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
            var horizonte = (dataReferencia ?? DataReferencia.Hoje(clock)).AddMonths(6);
            var limite = new DateOnly(horizonte.Year, horizonte.Month, DateTime.DaysInMonth(horizonte.Year, horizonte.Month));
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
        if (novasContas.Length == 0) return 0;
        dbContext.ContasPagar.AddRange(novasContas);
        dbContext.RateiosContaGerencial.AddRange(novasContas.SelectMany(x => x.Rateios));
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
        return novasContas.Length;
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
            var movimentoEconomico = await dbContext.MovimentacoesFinanceiras
                .SingleOrDefaultAsync(x => x.ContaPagarId == conta.Id && x.Natureza == NaturezaMovimentacao.Economica, cancellationToken);
            movimentoEconomico?.Cancelar(StatusMovimentacao.CanceladaId);
        }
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
            var movimentoEconomico = await dbContext.MovimentacoesFinanceiras
                .SingleOrDefaultAsync(x => x.ContaPagarId == contaPosterior.Id && x.Natureza == NaturezaMovimentacao.Economica, cancellationToken);
            movimentoEconomico?.Cancelar(StatusMovimentacao.CanceladaId);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }

    private async Task BloquearSeFaturaFechadaOuPagaAsync(ContaPagar conta, CancellationToken cancellationToken)
    {
        if (!conta.CartaoId.HasValue) return;

        var cartao = await dbContext.Cartoes.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == conta.CartaoId.Value, cancellationToken);
        if (cartao is null) return;

        var competencia = FaturaCartaoCompetencia.CalcularPorDataVencimento(
            conta.DataVencimento, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura).Competencia;

        var fatura = await dbContext.FaturasCartao.AsNoTracking()
            .FirstOrDefaultAsync(x => x.CartaoId == conta.CartaoId.Value && x.Competencia == competencia, cancellationToken);

        if (fatura is null) return;

        if (fatura.Status == StatusFaturaCartao.Fechada || fatura.Status == StatusFaturaCartao.Paga)
        {
            throw helper.CriarErroValidacao("Fatura", "Não é permitido editar ou estornar lançamentos de faturas fechadas ou liquidadas.");
        }
    }

    private async Task ReatribuirFaturaCartaoSeNecessarioAsync(
        ContaPagar conta,
        DateOnly dataVencimentoAnterior,
        CancellationToken cancellationToken)
    {
        if (!conta.CartaoId.HasValue) return;
        if (conta.DataVencimento == dataVencimentoAnterior) return;

        var cartao = await dbContext.Cartoes
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == conta.CartaoId.Value, cancellationToken);

        if (cartao is null) return;

        var novaCompetencia = FaturaCartaoCompetencia.CalcularPorDataVencimento(
            conta.DataVencimento,
            cartao.DiaFechamentoFatura,
            cartao.DiaVencimentoFatura).Competencia;

        var novaFatura = await dbContext.FaturasCartao
            .FirstOrDefaultAsync(x => x.CartaoId == conta.CartaoId.Value && x.Competencia == novaCompetencia, cancellationToken);

        conta.ReatribuirFaturaCartao(novaFatura?.Id);
    }
}
