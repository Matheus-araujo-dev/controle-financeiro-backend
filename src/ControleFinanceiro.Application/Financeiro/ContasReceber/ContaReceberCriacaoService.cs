using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.ContasReceber;

public interface IContaReceberCriacaoService
{
    Task<ContaReceberDetalheResponse> CriarAsync(CriarContaReceberRequest request, CancellationToken cancellationToken);

    Task<ContaReceberDetalheResponse> CriarAsync(CriarContaReceberRequest request, OrigemLancamento origem, CancellationToken cancellationToken);
}

public sealed class ContaReceberCriacaoService(
    IAppDbContext dbContext,
    IContaReceberQueryService queryService,
    ContaReceberSharedHelper helper,
    IContaReceberRecorrenciaService recorrenciaService,
    IAtomicOperation atomico,
    IClock clock) : IContaReceberCriacaoService
{
    private DateOnly HorizonteSeisMeses()
    {
        var horizonte = DataReferencia.Hoje(clock).AddMonths(6);
        return new DateOnly(horizonte.Year, horizonte.Month, DateTime.DaysInMonth(horizonte.Year, horizonte.Month));
    }

    public Task<ContaReceberDetalheResponse> CriarAsync(
        CriarContaReceberRequest request, CancellationToken cancellationToken) =>
        CriarAsync(request, OrigemLancamento.Manual, cancellationToken);

    /// <summary>
    /// Conta, regra de recorrência, ocorrências geradas e vínculo de origem são gravados numa
    /// única transação: qualquer erro desfaz tudo e o reenvio não duplica a conta nem a regra.
    /// </summary>
    public Task<ContaReceberDetalheResponse> CriarAsync(
        CriarContaReceberRequest request, OrigemLancamento origem, CancellationToken cancellationToken) =>
        atomico.ExecutarAsync(async () =>
        {
            var pagadoresIds = request.PagadoresAdicionaisIds?.Where(id => id != Guid.Empty).Distinct().ToArray();
            if (pagadoresIds is { Length: >= 2 })
                return await CriarComMultiplosPagadoresAsync(request, pagadoresIds, origem, cancellationToken);

            return await CriarSimplexAsync(request, request.PagadorId, origem, cancellationToken);
        }, cancellationToken);

    private async Task<ContaReceberDetalheResponse> CriarSimplexAsync(
        CriarContaReceberRequest request, Guid pagadorId, OrigemLancamento origem, CancellationToken cancellationToken)
    {
        ContaReceberSharedHelper.ValidarRecorrencia(request.DataEmissao, request.Recorrencia, request.QuantidadeParcelas);

        var liquidarNaCriacao = await helper.ValidarCriacaoOuAtualizacaoAsync(
            pagadorId, request.RecebedorId, request.FormaPagamentoId,
            request.CartaoId, request.ContaBancariaId, request.DataLiquidacao,
            request.QuantidadeParcelas, request.Rateios, cancellationToken);
        var contaPagarOrigem = await ObterContaPagarOrigemAsync(request.ContaVinculadaOrigemId, cancellationToken);

        RegraRecorrencia? regra = null;
        if (request.Recorrencia is not null)
        {
            regra = ContaReceberSharedHelper.CriarRegraRecorrencia(request, request.Recorrencia);
            dbContext.RegrasRecorrencia.Add(regra);
        }

        var contas = ContaReceber.CriarParcelas(
            request.NumeroDocumento, request.DataEmissao, request.RecebedorId,
            pagadorId, request.DataVencimento, request.FormaPagamentoId,
            request.CartaoId, request.ContaBancariaId, request.ValorOriginal,
            request.ValorDesconto, request.ValorJuros, request.ValorMulta,
            request.QuantidadeParcelas, request.Descricao, request.Observacao,
            StatusConta.PendenteId, regra is not null, regra?.Id,
            origem,
            ContaReceberSharedHelper.ConverterRateios(request.Rateios),
            DataReferencia.Hoje(clock));

        dbContext.ContasReceber.AddRange(contas);
        dbContext.RateiosContaGerencial.AddRange(contas.SelectMany(x => x.Rateios));

        if (liquidarNaCriacao)
            dbContext.MovimentacoesFinanceiras.AddRange(
                ContaReceberSharedHelper.AplicarLiquidacaoAutomatica(contas, request.DataLiquidacao, request.ContaBancariaId!.Value));

        await dbContext.SaveChangesAsync(cancellationToken);

        if (regra is not null)
            await recorrenciaService.GerarPorRegraAsync(regra, HorizonteSeisMeses(), cancellationToken);

        var primeiraConta = contas.First();

        if (contaPagarOrigem is not null)
            await VincularContaPagarOrigemAsync(primeiraConta, contaPagarOrigem, cancellationToken);

        return await queryService.ObterPorIdAsync(primeiraConta.Id, cancellationToken)
            ?? throw new InvalidOperationException("Falha ao mapear conta criada.");
    }

    private async Task<ContaReceberDetalheResponse> CriarComMultiplosPagadoresAsync(
        CriarContaReceberRequest request, Guid[] pagadoresIds, OrigemLancamento origem, CancellationToken cancellationToken)
    {
        ContaReceberSharedHelper.ValidarRecorrencia(request.DataEmissao, request.Recorrencia, request.QuantidadeParcelas);

        await helper.ValidarCriacaoOuAtualizacaoAsync(
            pagadoresIds[0], request.RecebedorId, request.FormaPagamentoId,
            request.CartaoId, request.ContaBancariaId, request.DataLiquidacao,
            request.QuantidadeParcelas, request.Rateios, cancellationToken);
        var contaPagarOrigem = await ObterContaPagarOrigemAsync(request.ContaVinculadaOrigemId, cancellationToken);

        // Validate remaining pagadores
        for (var i = 1; i < pagadoresIds.Length; i++)
        {
            _ = await dbContext.Pessoas.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == pagadoresIds[i], cancellationToken)
                ?? throw ValidationExceptionFactory.Create("PagadoresAdicionaisIds", $"Pagador {i + 1} não encontrado.");
        }

        var grupoRecebedoresId = Guid.NewGuid();
        var valoresPorPagador = (request.ValoresPorPagador?.Count == pagadoresIds.Length)
            ? request.ValoresPorPagador.ToArray()
            : ParcelamentoHelper.Distribuir(request.ValorOriginal, pagadoresIds.Length).ToArray();
        var baseRateios = ContaReceberSharedHelper.ConverterRateios(request.Rateios);
        var valorBase = request.ValorOriginal > 0 ? request.ValorOriginal : 1m;
        var todasContas = new List<ContaReceber>();

        for (var i = 0; i < pagadoresIds.Length; i++)
        {
            var pagadorId = pagadoresIds[i];
            var valorPagador = valoresPorPagador[i];
            var rateiosPagador = ParcelamentoHelper.DistribuirRateios(baseRateios, valorPagador, valorBase);

            var contas = ContaReceber.CriarParcelas(
                request.NumeroDocumento, request.DataEmissao, request.RecebedorId,
                pagadorId, request.DataVencimento, request.FormaPagamentoId,
                request.CartaoId, request.ContaBancariaId, valorPagador,
                request.ValorDesconto / pagadoresIds.Length,
                request.ValorJuros / pagadoresIds.Length,
                request.ValorMulta / pagadoresIds.Length,
                request.QuantidadeParcelas, request.Descricao, request.Observacao,
                StatusConta.PendenteId, false, null,
                origem, rateiosPagador,
                DataReferencia.Hoje(clock));

            foreach (var conta in contas)
                conta.DefinirGrupoRecebedores(grupoRecebedoresId);

            todasContas.AddRange(contas);
        }

        dbContext.ContasReceber.AddRange(todasContas);
        dbContext.RateiosContaGerencial.AddRange(todasContas.SelectMany(x => x.Rateios));
        await dbContext.SaveChangesAsync(cancellationToken);

        var primeiraConta = todasContas.First();

        if (contaPagarOrigem is not null)
            await VincularContaPagarOrigemAsync(primeiraConta, contaPagarOrigem, cancellationToken);

        return await queryService.ObterPorIdAsync(primeiraConta.Id, cancellationToken)
            ?? throw new InvalidOperationException("Falha ao mapear conta criada.");
    }

    /// <summary>Valida o vínculo de origem antes de gravar qualquer coisa.</summary>
    private async Task<ContaPagar?> ObterContaPagarOrigemAsync(Guid? contaPagarOrigemId, CancellationToken cancellationToken)
    {
        if (!contaPagarOrigemId.HasValue)
            return null;

        return await dbContext.ContasPagar
            .SingleOrDefaultAsync(x => x.Id == contaPagarOrigemId.Value, cancellationToken)
            ?? throw ValidationExceptionFactory.Create(
                "ContaVinculadaOrigemId",
                "Conta a pagar de origem não encontrada.");
    }

    private async Task VincularContaPagarOrigemAsync(
        ContaReceber novaConta,
        ContaPagar contaPagar,
        CancellationToken cancellationToken)
    {
        novaConta.VincularContaContraria(contaPagar.Id, TipoContaVinculada.Pagar);
        contaPagar.VincularContaContraria(novaConta.Id, TipoContaVinculada.Receber);
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
