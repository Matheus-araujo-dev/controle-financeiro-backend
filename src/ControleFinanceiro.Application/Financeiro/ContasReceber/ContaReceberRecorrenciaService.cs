using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.ContasReceber;

public interface IContaReceberRecorrenciaService
{
    Task<ContaReceberDetalheResponse?> AtualizarAsync(Guid id, AtualizarContaReceberRequest request, CancellationToken cancellationToken);
    Task<ContaReceberDetalheResponse?> AlterarFuturasAsync(Guid id, AtualizarContaReceberRequest request, CancellationToken cancellationToken);
    Task<ContaReceberDetalheResponse?> GerarOcorrenciasAsync(Guid id, GerarOcorrenciasRecorrenciaRequest request, CancellationToken cancellationToken);
    Task<int> GerarPorRegraAsync(RegraRecorrencia regra, DateOnly ateData, CancellationToken cancellationToken);
    Task CancelarFuturasNaoPagasAsync(Guid regraId, DateOnly aPartirDe, CancellationToken cancellationToken);
    Task<ContaReceberDetalheResponse?> PausarRecorrenciaAsync(Guid id, CancellationToken cancellationToken);
    Task<ContaReceberDetalheResponse?> EncerrarRecorrenciaAsync(Guid id, EncerrarRecorrenciaRequest request, CancellationToken cancellationToken);
}

public sealed class ContaReceberRecorrenciaService(
    IAppDbContext dbContext,
    IContaReceberQueryService queryService,
    ContaReceberSharedHelper helper,
    IAtomicOperation atomico,
    IClock clock) : IContaReceberRecorrenciaService
{
    /// <summary>
    /// Como em contas a pagar (ARQ-06): a edição que cria uma regra de recorrência grava a conta e
    /// gera as ocorrências na mesma transação, e a edição da primeira parcela (ou com
    /// <c>AtualizarParcelasFuturas</c>) vale para as parcelas seguintes ainda abertas.
    /// </summary>
    public Task<ContaReceberDetalheResponse?> AtualizarAsync(
        Guid id, AtualizarContaReceberRequest request, CancellationToken cancellationToken) =>
        atomico.ExecutarAsync(() => AtualizarNaTransacaoAsync(id, request, cancellationToken), cancellationToken);

    private async Task<ContaReceberDetalheResponse?> AtualizarNaTransacaoAsync(
        Guid id, AtualizarContaReceberRequest request, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasReceber.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;

        if (request.QuantidadeParcelas != conta.QuantidadeParcelas)
            throw ValidationExceptionFactory.Create("QuantidadeParcelas", "Não é permitido alterar o parcelamento na edição.");

        ContaReceberSharedHelper.ValidarRecorrencia(request.DataEmissao, request.Recorrencia, request.QuantidadeParcelas);

        Guid? regraRecorrenciaCriadaId = null;
        if (!conta.RegraRecorrenciaId.HasValue && request.Recorrencia is not null)
        {
            var novaRegra = ContaReceberSharedHelper.CriarRegraRecorrencia(request, request.Recorrencia);
            dbContext.RegrasRecorrencia.Add(novaRegra);
            regraRecorrenciaCriadaId = novaRegra.Id;
        }

        if (conta.RegraRecorrenciaId.HasValue)
        {
            var regra = await dbContext.RegrasRecorrencia.SingleAsync(x => x.Id == conta.RegraRecorrenciaId.Value, cancellationToken);

            if (!regra.PermiteEdicaoOcorrenciaIndividual)
                throw ValidationExceptionFactory.Create("Recorrencia", "A regra atual não permite edição pontual da ocorrência.");

            if (request.Recorrencia is not null)
            {
                regra.Atualizar(
                    ContaReceberSharedHelper.MapearTipoPeriodicidadeDominio(request.Recorrencia.TipoPeriodicidade),
                    ContaReceberSharedHelper.MapearTipoDiaDominio(request.Recorrencia.TipoDia),
                    request.Recorrencia.DiaOrdemMensal,
                    ContaReceberSharedHelper.ResolveDataInicioRecorrencia(request.DataEmissao, request.Recorrencia),
                    ContaReceberSharedHelper.ResolveDataFimRecorrencia(request.Recorrencia),
                    request.Recorrencia.PermiteEdicaoOcorrenciaIndividual,
                    request.Recorrencia.Observacao,
                    ContaReceberSharedHelper.SerializarTemplate(request));
            }
        }

        var liquidarNaCriacao = await helper.ValidarCriacaoOuAtualizacaoAsync(
            request.PagadorId, request.RecebedorId, request.FormaPagamentoId,
            request.CartaoId, request.ContaBancariaId, request.DataLiquidacao,
            request.QuantidadeParcelas, request.Rateios, cancellationToken);

        ContaReceberSharedHelper.AtualizarContaExistente(conta, request);
        if (regraRecorrenciaCriadaId.HasValue) conta.VincularRecorrencia(regraRecorrenciaCriadaId.Value);

        await helper.SincronizarRateiosContaAsync(conta, cancellationToken);

        if (liquidarNaCriacao &&
            !await dbContext.MovimentacoesFinanceiras.AnyAsync(x => x.ContaReceberId == conta.Id, cancellationToken))
        {
            dbContext.MovimentacoesFinanceiras.AddRange(
                ContaReceberSharedHelper.AplicarLiquidacaoAutomatica([conta], request.DataLiquidacao, request.ContaBancariaId!.Value));
        }

        var propagarParcelas = conta.GrupoParcelamentoId.HasValue &&
            (conta.NumeroParcela == 1 || request.AtualizarParcelasFuturas);
        if (propagarParcelas)
        {
            var grupoId = conta.GrupoParcelamentoId!.Value;
            var parcelasSeguintes = await dbContext.ContasReceber
                .Where(x => x.GrupoParcelamentoId == grupoId
                         && x.Id != conta.Id
                         && x.DataVencimento >= conta.DataVencimento
                         && x.StatusContaId != StatusConta.LiquidadaId
                         && x.StatusContaId != StatusConta.CanceladaId)
                .ToListAsync(cancellationToken);

            foreach (var parcela in parcelasSeguintes)
            {
                ContaReceberSharedHelper.AtualizarContaExistente(parcela, request with { DataVencimento = parcela.DataVencimento });
                await helper.SincronizarRateiosContaAsync(parcela, cancellationToken);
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

    public async Task<ContaReceberDetalheResponse?> AlterarFuturasAsync(
        Guid id, AtualizarContaReceberRequest request, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasReceber.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;

        var regra = await helper.ObterRegraRecorrenciaObrigatoriaAsync(conta, cancellationToken);
        ContaReceberSharedHelper.ValidarRecorrencia(request.DataEmissao, request.Recorrencia, request.QuantidadeParcelas);

        var recorrencia = request.Recorrencia ?? new RecorrenciaConfigRequest(
            ContaReceberSharedHelper.MapearTipoPeriodicidadeContrato(regra.TipoPeriodicidade),
            ContaReceberSharedHelper.MapearTipoDiaContrato(regra.TipoDia),
            regra.DiaOrdemMensal, regra.DataInicio, regra.DataFim,
            regra.PermiteEdicaoOcorrenciaIndividual, regra.Observacao);

        await helper.ValidarCriacaoOuAtualizacaoAsync(
            request.PagadorId, request.RecebedorId, request.FormaPagamentoId,
            request.CartaoId, request.ContaBancariaId, request.DataLiquidacao,
            request.QuantidadeParcelas, request.Rateios, cancellationToken);

        regra.Atualizar(
            ContaReceberSharedHelper.MapearTipoPeriodicidadeDominio(recorrencia.TipoPeriodicidade),
            ContaReceberSharedHelper.MapearTipoDiaDominio(recorrencia.TipoDia),
            recorrencia.DiaOrdemMensal,
            ContaReceberSharedHelper.ResolveDataInicioRecorrencia(request.DataEmissao, recorrencia),
            ContaReceberSharedHelper.ResolveDataFimRecorrencia(recorrencia),
            recorrencia.PermiteEdicaoOcorrenciaIndividual,
            recorrencia.Observacao,
            ContaReceberSharedHelper.SerializarTemplate(request));

        var contasFuturas = await dbContext.ContasReceber
            .Where(x =>
                x.RegraRecorrenciaId == regra.Id &&
                x.DataVencimento >= conta.DataVencimento &&
                x.StatusContaId != StatusConta.LiquidadaId &&
                x.StatusContaId != StatusConta.CanceladaId)
            .OrderBy(x => x.DataVencimento)
            .ToListAsync(cancellationToken);

        foreach (var contaFutura in contasFuturas)
        {
            var mesOffset = RecorrenciaDateHelper.CalculateMonthOffset(conta.DataVencimento, contaFutura.DataVencimento);
            var requestAjustado = ContaReceberSharedHelper.AjustarRequestParaMes(request, mesOffset);
            ContaReceberSharedHelper.AtualizarContaExistente(contaFutura, requestAjustado);
            await helper.SincronizarRateiosContaAsync(contaFutura, cancellationToken);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }

    public async Task<ContaReceberDetalheResponse?> GerarOcorrenciasAsync(
        Guid id, GerarOcorrenciasRecorrenciaRequest request, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasReceber.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;

        var regra = await helper.ObterRegraRecorrenciaObrigatoriaAsync(conta, cancellationToken);

        if (!regra.Ativa)
            throw ValidationExceptionFactory.Create("Recorrencia", "A recorrência está pausada ou encerrada.");

        await GerarPorRegraAsync(regra, request.AteData, cancellationToken);
        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }

    public async Task<int> GerarPorRegraAsync(RegraRecorrencia regra, DateOnly ateData, CancellationToken cancellationToken)
    {
        var existentes = await dbContext.ContasReceber
            .Where(x => x.RegraRecorrenciaId == regra.Id)
            .Select(x => new { x.DataVencimento, x.CompetenciaRecorrencia })
            .ToArrayAsync(cancellationToken);
        // Mês já gerado continua tratado mesmo com o vencimento movido (identidade do índice único).
        var datasExistentes = existentes.Select(x => x.DataVencimento)
            .Concat(existentes.Where(x => x.CompetenciaRecorrencia.HasValue)
                .Select(x => x.CompetenciaRecorrencia!.Value.AddMonths(1).AddDays(-1)))
            .ToArray();

        var datasPendentes = regra.CalcularDatasPendentes(datasExistentes, ateData);
        if (datasPendentes.Count == 0) return 0;

        var template = ContaReceberSharedHelper.DesserializarTemplate(regra.TemplateJson);
        var hoje = DataReferencia.Hoje(clock);
        var novasContas = datasPendentes
            .Select(dv => ContaReceberSharedHelper.CriarOcorrenciaRecorrente(template, regra.Id, dv, hoje))
            .ToArray();

        dbContext.ContasReceber.AddRange(novasContas);
        dbContext.RateiosContaGerencial.AddRange(novasContas.SelectMany(x => x.Rateios));
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ConflitoDeGravacaoConcorrente.Eh(ex))
        {
            // INT-09: outra geração simultânea gravou os mesmos meses primeiro (índice único ou
            // deadlock no mesmo índice); a gravação falhou inteira e é tratada como já gerada.
            dbContext.LimparChangeTracker();
            return 0;
        }
        return novasContas.Length;
    }

    public async Task CancelarFuturasNaoPagasAsync(Guid regraId, DateOnly aPartirDe, CancellationToken cancellationToken)
    {
        var contasFuturas = await dbContext.ContasReceber
            .Where(x => x.RegraRecorrenciaId == regraId &&
                        x.StatusContaId == StatusConta.FuturoId &&
                        x.DataVencimento >= aPartirDe)
            .ToListAsync(cancellationToken);

        foreach (var conta in contasFuturas)
            conta.CancelarPorPausaRecorrencia();
    }

    public async Task<ContaReceberDetalheResponse?> PausarRecorrenciaAsync(Guid id, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasReceber.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;

        var regra = await helper.ObterRegraRecorrenciaObrigatoriaAsync(conta, cancellationToken);
        regra.Pausar();

        var hoje = DataReferencia.Hoje(clock);
        await CancelarFuturasNaoPagasAsync(regra.Id, hoje, cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);
        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }

    public async Task<ContaReceberDetalheResponse?> EncerrarRecorrenciaAsync(
        Guid id, EncerrarRecorrenciaRequest request, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasReceber.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;

        var regra = await helper.ObterRegraRecorrenciaObrigatoriaAsync(conta, cancellationToken);
        regra.Encerrar(request.DataFim);

        var contasPosteriores = await dbContext.ContasReceber
            .Where(x =>
                x.RegraRecorrenciaId == regra.Id &&
                x.DataVencimento > request.DataFim &&
                x.StatusContaId != StatusConta.LiquidadaId &&
                x.StatusContaId != StatusConta.ParcialId &&
                x.StatusContaId != StatusConta.CanceladaId)
            .ToListAsync(cancellationToken);

        foreach (var contaPosterior in contasPosteriores)
            contaPosterior.Cancelar();

        await dbContext.SaveChangesAsync(cancellationToken);
        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }
}
