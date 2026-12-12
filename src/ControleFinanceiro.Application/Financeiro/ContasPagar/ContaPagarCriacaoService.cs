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
}

public sealed class ContaPagarCriacaoService(
    IAppDbContext dbContext,
    IContaPagarQueryService queryService,
    ContaPagarSharedHelper helper,
    IContaPagarRecorrenciaService recorrenciaService,
    IAtomicOperation atomico,
    IClock clock) : IContaPagarCriacaoService
{
    private DateOnly HorizonteSeisMeses()
    {
        var horizonte = DataReferencia.Hoje(clock).AddMonths(6);
        return new DateOnly(horizonte.Year, horizonte.Month, DateTime.DaysInMonth(horizonte.Year, horizonte.Month));
    }

    public Task<ContaPagarDetalheResponse> CriarAsync(CriarContaPagarRequest request, CancellationToken cancellationToken) =>
        CriarAsync(request, OrigemLancamento.Manual, cancellationToken);

    /// <summary>
    /// Conta, regra de recorrência, ocorrências geradas e vínculo de origem são gravados numa
    /// única transação: qualquer erro desfaz tudo e o reenvio não duplica a conta nem a regra.
    /// </summary>
    public Task<ContaPagarDetalheResponse> CriarAsync(CriarContaPagarRequest request, OrigemLancamento origem, CancellationToken cancellationToken) =>
        atomico.ExecutarAsync(async () =>
        {
            var responsaveisIds = request.PagadoresAdicionaisIds?.Where(id => id != Guid.Empty).Distinct().ToArray();
            if (responsaveisIds is { Length: >= 2 })
                return await CriarComMultiplosResponsaveisAsync(request, responsaveisIds, origem, cancellationToken);

            return await CriarSimplexAsync(request, request.PagadorId, origem, cancellationToken);
        }, cancellationToken);

    private async Task<ContaPagarDetalheResponse> CriarSimplexAsync(
        CriarContaPagarRequest request, Guid? pagadorId, OrigemLancamento origem, CancellationToken cancellationToken)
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

        dbContext.ContasPagar.AddRange(contas);
        dbContext.RateiosContaGerencial.AddRange(contas.SelectMany(x => x.Rateios));

        if (contexto.CompraCartao) compraPlanejada?.MarcarComoComprada();
        else compraPlanejada?.MarcarComoConvertidaEmContaPagar(contas.First().Id, clock.UtcNow);

        if (contexto.LiquidarNaCriacao)
            dbContext.MovimentacoesFinanceiras.AddRange(
                ContaPagarSharedHelper.AplicarLiquidacaoAutomatica(contas, request.DataLiquidacao, request.ContaBancariaId!.Value));

        var primeiraConta = contas.First();
        await dbContext.SaveChangesAsync(cancellationToken);

        if (regra is not null)
            await recorrenciaService.GerarPorRegraAsync(regra, HorizonteSeisMeses(), cancellationToken);

        if (contaReceberOrigem is not null)
            await VincularContaReceberOrigemAsync(primeiraConta, contaReceberOrigem, cancellationToken);

        return await queryService.ObterPorIdAsync(primeiraConta.Id, cancellationToken)
            ?? throw new InvalidOperationException("Falha ao mapear conta criada.");
    }

    private async Task<ContaPagarDetalheResponse> CriarComMultiplosResponsaveisAsync(
        CriarContaPagarRequest request, Guid[] responsaveisIds, OrigemLancamento origem, CancellationToken cancellationToken)
    {
        helper.ValidarRecorrencia(request.DataEmissao, request.Recorrencia, request.QuantidadeParcelas);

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
            if (!resp.EhPagador)
                throw ValidationExceptionFactory.Create("PagadoresAdicionaisIds", $"A pessoa '{resp.Nome}' não está marcada como pagador.");
        }

        var grupoPagadoresId = Guid.NewGuid();
        var valoresPorPagador = (request.ValoresPorPagador?.Count == responsaveisIds.Length)
            ? request.ValoresPorPagador.ToArray()
            : ParcelamentoHelper.Distribuir(request.ValorOriginal, responsaveisIds.Length).ToArray();
        var baseRateios = helper.ConverterRateios(request.Rateios);
        var valorLiquidoBase = request.ValorOriginal - request.ValorDesconto + request.ValorJuros + request.ValorMulta;
        var todasContas = new List<ContaPagar>();

        for (var i = 0; i < responsaveisIds.Length; i++)
        {
            var pagadorId = responsaveisIds[i];
            var valorPagador = valoresPorPagador[i];
            var rateiosParcela = ParcelamentoHelper.DistribuirRateios(baseRateios, valorPagador, valorLiquidoBase > 0 ? valorLiquidoBase : request.ValorOriginal);

            var contas = ContaPagar.CriarParcelas(
                request.NumeroDocumento, request.DataEmissao, pagadorId,
                request.RecebedorId, request.DataVencimento, request.FormaPagamentoId,
                request.CartaoId, request.ContaBancariaId, valorPagador,
                request.ValorDesconto / responsaveisIds.Length,
                request.ValorJuros / responsaveisIds.Length,
                request.ValorMulta / responsaveisIds.Length,
                request.QuantidadeParcelas, request.OrigemCompraPlanejadaId, request.Descricao,
                request.Observacao, StatusConta.PendenteId, false, null,
                origem, rateiosParcela, DataReferencia.Hoje(clock));

            foreach (var conta in contas)
                conta.DefinirGrupoPagadores(grupoPagadoresId);

            todasContas.AddRange(contas);
        }

        dbContext.ContasPagar.AddRange(todasContas);
        dbContext.RateiosContaGerencial.AddRange(todasContas.SelectMany(x => x.Rateios));

        if (contexto.LiquidarNaCriacao)
            dbContext.MovimentacoesFinanceiras.AddRange(
                ContaPagarSharedHelper.AplicarLiquidacaoAutomatica(
                    todasContas.Where(c => c.PagadorId == responsaveisIds[0]).ToList(),
                    request.DataLiquidacao, request.ContaBancariaId!.Value));

        await dbContext.SaveChangesAsync(cancellationToken);

        var primeira = todasContas.First();
        if (contaReceberOrigem is not null)
            await VincularContaReceberOrigemAsync(primeira, contaReceberOrigem, cancellationToken);

        return await queryService.ObterPorIdAsync(primeira.Id, cancellationToken)
            ?? throw new InvalidOperationException("Falha ao mapear conta criada.");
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
