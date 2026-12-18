using ControleFinanceiro.Application.Financeiro.Participantes;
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
    IClock clock,
    ParticipantesContaHelper participantes) : IContaReceberRecorrenciaService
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
        // Edição: valida a data de liquidação informada (não futura), aceita a quantidade de parcelas
        // que a conta já tem (teto de 120 é só da criação) e não reavalia descrição que não mudou.
        ControleFinanceiro.Application.Financeiro.Common.RegrasLancamentoConta.Garantir(
            request.NumeroDocumento, request.Descricao, request.Observacao,
            request.ValorDesconto, request.ValorJuros, request.ValorMulta, request.QuantidadeParcelas,
            request.DataLiquidacao, DataReferencia.Hoje(clock), receber: true,
            maximoParcelas: conta.QuantidadeParcelas, descricaoAtual: conta.Descricao);

        if (request.QuantidadeParcelas != conta.QuantidadeParcelas)
            throw ValidationExceptionFactory.Create("QuantidadeParcelas", "Não é permitido alterar o parcelamento na edição.");

        ContaReceberSharedHelper.ValidarRecorrencia(request.DataEmissao, request.Recorrencia, request.QuantidadeParcelas);

        Guid? regraRecorrenciaCriadaId = null;
        if (!conta.RegraRecorrenciaId.HasValue && request.Recorrencia is not null)
        {
            var novaRegra = ContaReceberSharedHelper.CriarRegraRecorrencia(request, request.Recorrencia);
            dbContext.RegrasRecorrencia.Add(novaRegra);
            await Cadastros.Pessoas.PessoaAvulsaAppService.PromoverParaRecorrenciaAsync(
                dbContext, [request.PagadorId, request.RecebedorId], cancellationToken);
            regraRecorrenciaCriadaId = novaRegra.Id;
        }

        if (conta.RegraRecorrenciaId.HasValue)
        {
            var regra = await dbContext.RegrasRecorrencia.SingleAsync(x => x.Id == conta.RegraRecorrenciaId.Value, cancellationToken);

            if (!regra.PermiteEdicaoOcorrenciaIndividual)
                throw ValidationExceptionFactory.Create("Recorrencia", "A regra atual não permite edição pontual da ocorrência.");

            // R2-BE-33: regra encerrada não é reescrita pela edição de uma ocorrência antiga.
            if (request.Recorrencia is not null && !regra.Encerrada)
            {
                ContaReceberSharedHelper.GarantirResponsavelRecorrencia(request.RecebedorId);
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

        // Conta liquidada não é editável, mas vincular recorrência automática sem
        // mudar nenhum campo é permitido: a regra gera as ocorrências futuras e o
        // lançamento liquidado fica como está.
        var somenteVinculoRecorrencia = conta.StatusContaId == StatusConta.LiquidadaId
            && regraRecorrenciaCriadaId.HasValue
            && request.Descricao == conta.Descricao
            && request.ValorOriginal == conta.ValorOriginal
            && request.DataVencimento == conta.DataVencimento
            && request.DataEmissao == conta.DataEmissao
            && request.PagadorId == conta.PagadorId
            && request.RecebedorId == conta.RecebedorId
            && request.FormaPagamentoId == conta.FormaPagamentoId
            && request.ContaBancariaId == conta.ContaBancariaId
            && request.Observacao == conta.Observacao;
        if (!somenteVinculoRecorrencia)
            ContaReceberSharedHelper.AtualizarContaExistente(conta, request);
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
            await participantes.SubstituirContaReceberAsync(conta, request.Participantes, cancellationToken);
        }

        if (liquidarNaCriacao &&
            // R2-BE-33: movimentação cancelada (estorno) não impede a nova baixa automática.
            !await dbContext.MovimentacoesFinanceiras.AnyAsync(
                x => x.ContaReceberId == conta.Id && x.StatusMovimentacaoId != StatusMovimentacao.CanceladaId, cancellationToken))
        {
            // Data efetiva da baixa (a informada, ou a emissão na forma com baixa automática, mais o
            // deslocamento da parcela): também não pode ser futura.
            ControleFinanceiro.Application.Financeiro.Common.RegrasLancamentoConta.GarantirDataLiquidacao(
                (request.DataLiquidacao ?? conta.DataEmissao).AddMonths(conta.NumeroParcela - 1), DataReferencia.Hoje(clock), receber: true);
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
            await participantes.PropagarContasReceberAsync(conta, parcelasSeguintes, request.Participantes, cancellationToken);
        }

        // Cotas editadas numa ocorrência valem para as ocorrências futuras da recorrência.
        if (request.Participantes is not null && conta.RegraRecorrenciaId.HasValue && !somenteVinculoRecorrencia)
        {
            var futurasDaRegra = await dbContext.ContasReceber
                .Where(x => x.RegraRecorrenciaId == conta.RegraRecorrenciaId
                         && x.Id != conta.Id
                         && x.DataVencimento > conta.DataVencimento
                         && x.StatusContaId != StatusConta.LiquidadaId
                         && x.StatusContaId != StatusConta.ParcialId
                         && x.StatusContaId != StatusConta.CanceladaId)
                .ToListAsync(cancellationToken);
            await participantes.PropagarContasReceberAsync(conta, futurasDaRegra, request.Participantes, cancellationToken);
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

    /// <summary>R2-BE-33: a série é alterada por inteiro ou não é (uma transação).</summary>
    public Task<ContaReceberDetalheResponse?> AlterarFuturasAsync(
        Guid id, AtualizarContaReceberRequest request, CancellationToken cancellationToken) =>
        atomico.ExecutarAsync(() => AlterarFuturasNaTransacaoAsync(id, request, cancellationToken), cancellationToken);

    private async Task<ContaReceberDetalheResponse?> AlterarFuturasNaTransacaoAsync(
        Guid id, AtualizarContaReceberRequest request, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasReceber.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;
        // Edição: valida a data de liquidação informada (não futura), aceita a quantidade de parcelas
        // que a conta já tem (teto de 120 é só da criação) e não reavalia descrição que não mudou.
        ControleFinanceiro.Application.Financeiro.Common.RegrasLancamentoConta.Garantir(
            request.NumeroDocumento, request.Descricao, request.Observacao,
            request.ValorDesconto, request.ValorJuros, request.ValorMulta, request.QuantidadeParcelas,
            request.DataLiquidacao, DataReferencia.Hoje(clock), receber: true,
            maximoParcelas: conta.QuantidadeParcelas, descricaoAtual: conta.Descricao);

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

        ContaReceberSharedHelper.GarantirResponsavelRecorrencia(request.RecebedorId);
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
                // Ocorrência com recebimento parcial guarda o valor já baixado: não é reescrita.
                x.StatusContaId != StatusConta.ParcialId &&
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

        if (request.Participantes is not null && contasFuturas.Count > 0)
        {
            await participantes.SubstituirContaReceberAsync(contasFuturas[0], request.Participantes, cancellationToken);
            await participantes.PropagarContasReceberAsync(contasFuturas[0], contasFuturas.Skip(1).ToArray(), request.Participantes, cancellationToken);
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

        // R2-BE-31: a geração manual pode passar do horizonte rolante, mas tem teto.
        HorizonteRecorrencia.ValidarGeracaoManual(
            request.AteData,
            DataReferencia.Hoje(clock),
            await HorizonteRecorrencia.ObterConfiguracaoAsync(dbContext, cancellationToken));

        await GerarPorRegraAsync(regra, request.AteData, cancellationToken);
        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }

    public async Task<int> GerarPorRegraAsync(RegraRecorrencia regra, DateOnly ateData, CancellationToken cancellationToken)
    {
        // Ocorrência na lixeira conta como gerada: a regra não a recria (e a restauração não duplica o mês).
        var existentes = await dbContext.ContasReceber
            .IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira)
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
        await participantes.CopiarParaOcorrenciasReceberAsync(regra.Id, novasContas, cancellationToken);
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
