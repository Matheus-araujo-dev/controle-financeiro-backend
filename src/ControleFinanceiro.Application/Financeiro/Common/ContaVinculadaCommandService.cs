using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;
using TipoContaVinculada = ControleFinanceiro.Domain.Financeiro.TipoContaVinculada;

namespace ControleFinanceiro.Application.Financeiro.Common;

public interface IContaVinculadaCommandService
{
    Task<ContaPagarDetalheResponse?> CancelarContaPagarAsync(Guid id, CancelarContaPagarRequest request, CancellationToken cancellationToken);
    Task<ContaReceberDetalheResponse?> CancelarContaReceberAsync(Guid id, CancelarContaReceberRequest request, CancellationToken cancellationToken);
    Task<ContaPagarDetalheResponse?> AtualizarContaPagarAsync(Guid id, AtualizarContaPagarRequest request, CancellationToken cancellationToken);
    Task<ContaReceberDetalheResponse?> AtualizarContaReceberAsync(Guid id, AtualizarContaReceberRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// ARQ-02 (frontend): cancelar a conta com a vinculada (pagar ↔ receber) e propagar a edição para a
/// vinculada numa única transação. Antes o cliente fazia duas chamadas e uma falha na segunda deixava
/// as contas divergentes. As regras de cada lado continuam nos serviços de cada conta.
/// </summary>
public sealed class ContaVinculadaCommandService(
    IAppDbContext dbContext,
    IAtomicOperation atomico,
    IContaPagarCommandService contasPagar,
    IContaPagarQueryService consultaPagar,
    IContaReceberCommandService contasReceber,
    IContaReceberQueryService consultaReceber) : IContaVinculadaCommandService
{
    /// <summary>Campos que a edição leva para a conta vinculada (os mesmos que a tela propagava).</summary>
    private sealed record DadosPropagados(
        string Descricao, DateOnly DataVencimento,
        decimal ValorOriginal, decimal ValorDesconto, decimal ValorJuros, decimal ValorMulta);

    private sealed record Vinculo(Guid Id, TipoContaVinculada Tipo);

    // A vinculada é cancelada junto sem perguntas próprias (como na tela): não pausa recorrência nem cancela planejamento.
    private static readonly CancelarContaPagarRequest ContaVinculadaSemEfeitosPagar = new(CancelarPlanejamentoRelacionado: false, PausarRecorrenciaRelacionada: false);
    private static readonly CancelarContaReceberRequest ContaVinculadaSemEfeitosReceber = new(PausarRecorrenciaRelacionada: false);

    public Task<ContaPagarDetalheResponse?> CancelarContaPagarAsync(
        Guid id, CancelarContaPagarRequest request, CancellationToken cancellationToken) =>
        atomico.ExecutarAsync(async () =>
        {
            var vinculo = await VinculoDaContaPagarAsync(id, cancellationToken);
            if (await contasPagar.CancelarAsync(id, request, cancellationToken) is null) return null;
            await CancelarVinculadaAsync(vinculo, cancellationToken);
            return await consultaPagar.ObterPorIdAsync(id, cancellationToken);
        }, cancellationToken);

    public Task<ContaReceberDetalheResponse?> CancelarContaReceberAsync(
        Guid id, CancelarContaReceberRequest request, CancellationToken cancellationToken) =>
        atomico.ExecutarAsync(async () =>
        {
            var vinculo = await VinculoDaContaReceberAsync(id, cancellationToken);
            if (await contasReceber.CancelarAsync(id, request, cancellationToken) is null) return null;
            await CancelarVinculadaAsync(vinculo, cancellationToken);
            return await consultaReceber.ObterPorIdAsync(id, cancellationToken);
        }, cancellationToken);

    public Task<ContaPagarDetalheResponse?> AtualizarContaPagarAsync(
        Guid id, AtualizarContaPagarRequest request, CancellationToken cancellationToken) =>
        atomico.ExecutarAsync(async () =>
        {
            var vinculo = await VinculoDaContaPagarAsync(id, cancellationToken);
            if (await contasPagar.AtualizarAsync(id, request, cancellationToken) is null) return null;
            await PropagarAsync(vinculo, new DadosPropagados(
                request.Descricao, request.DataVencimento,
                request.ValorOriginal, request.ValorDesconto, request.ValorJuros, request.ValorMulta), cancellationToken);
            return await consultaPagar.ObterPorIdAsync(id, cancellationToken);
        }, cancellationToken);

    public Task<ContaReceberDetalheResponse?> AtualizarContaReceberAsync(
        Guid id, AtualizarContaReceberRequest request, CancellationToken cancellationToken) =>
        atomico.ExecutarAsync(async () =>
        {
            var vinculo = await VinculoDaContaReceberAsync(id, cancellationToken);
            if (await contasReceber.AtualizarAsync(id, request, cancellationToken) is null) return null;
            await PropagarAsync(vinculo, new DadosPropagados(
                request.Descricao, request.DataVencimento,
                request.ValorOriginal, request.ValorDesconto, request.ValorJuros, request.ValorMulta), cancellationToken);
            return await consultaReceber.ObterPorIdAsync(id, cancellationToken);
        }, cancellationToken);

    private async Task<Vinculo?> VinculoDaContaPagarAsync(Guid id, CancellationToken cancellationToken)
    {
        var dados = await dbContext.ContasPagar.AsNoTracking()
            .Where(c => c.Id == id)
            .Select(c => new { c.ContaVinculadaId, c.TipoContaVinculada })
            .SingleOrDefaultAsync(cancellationToken);
        return dados is { ContaVinculadaId: { } vinculadaId, TipoContaVinculada: { } tipo } ? new Vinculo(vinculadaId, tipo) : null;
    }

    private async Task<Vinculo?> VinculoDaContaReceberAsync(Guid id, CancellationToken cancellationToken)
    {
        var dados = await dbContext.ContasReceber.AsNoTracking()
            .Where(c => c.Id == id)
            .Select(c => new { c.ContaVinculadaId, c.TipoContaVinculada })
            .SingleOrDefaultAsync(cancellationToken);
        return dados is { ContaVinculadaId: { } vinculadaId, TipoContaVinculada: { } tipo } ? new Vinculo(vinculadaId, tipo) : null;
    }

    private async Task CancelarVinculadaAsync(Vinculo? vinculo, CancellationToken cancellationToken)
    {
        if (vinculo is null)
            throw ValidationExceptionFactory.Create("CancelarContaVinculada", "A conta não tem conta vinculada.");

        var status = await StatusDaVinculadaAsync(vinculo, cancellationToken);
        if (status == StatusConta.CanceladaId) return;

        var cancelada = vinculo.Tipo == TipoContaVinculada.Pagar
            ? await contasPagar.CancelarAsync(vinculo.Id, ContaVinculadaSemEfeitosPagar, cancellationToken) is not null
            : await contasReceber.CancelarAsync(vinculo.Id, ContaVinculadaSemEfeitosReceber, cancellationToken) is not null;
        if (!cancelada)
            throw ValidationExceptionFactory.Create("CancelarContaVinculada", "A conta vinculada não foi encontrada.");
    }

    private async Task PropagarAsync(Vinculo? vinculo, DadosPropagados dados, CancellationToken cancellationToken)
    {
        if (vinculo is null)
            throw ValidationExceptionFactory.Create("PropagarParaVinculada", "A conta não tem conta vinculada.");

        var status = await StatusDaVinculadaAsync(vinculo, cancellationToken);
        if (status is null)
            throw ValidationExceptionFactory.Create("PropagarParaVinculada", "A conta vinculada não foi encontrada.");
        if (status != StatusConta.PendenteId && status != StatusConta.VencidaId && status != StatusConta.FuturoId)
            throw ValidationExceptionFactory.Create("PropagarParaVinculada",
                "A conta vinculada já foi liquidada, cancelada ou está em fatura; a alteração não pode ser propagada.");

        var rateios = await dbContext.RateiosContaGerencial.AsNoTracking()
            .Where(r => vinculo.Tipo == TipoContaVinculada.Pagar ? r.ContaPagarId == vinculo.Id : r.ContaReceberId == vinculo.Id)
            .OrderBy(r => r.Id)
            .Select(r => new RateioRequest(r.ContaGerencialId, r.Valor))
            .ToListAsync(cancellationToken);
        var novoLiquido = dados.ValorOriginal - dados.ValorDesconto + dados.ValorJuros + dados.ValorMulta;
        var novosRateios = Redistribuir(rateios, novoLiquido);

        if (vinculo.Tipo == TipoContaVinculada.Pagar)
        {
            var conta = await dbContext.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == vinculo.Id, cancellationToken);
            await contasPagar.AtualizarAsync(conta.Id, new AtualizarContaPagarRequest(
                conta.Id, conta.NumeroDocumento, conta.DataEmissao, conta.PagadorId, conta.RecebedorId,
                dados.DataVencimento, conta.FormaPagamentoId, conta.CartaoId, conta.ContaBancariaId, conta.DataLiquidacao,
                dados.ValorOriginal, dados.ValorDesconto, dados.ValorJuros, dados.ValorMulta,
                conta.QuantidadeParcelas, dados.Descricao, conta.Observacao, novosRateios, Recorrencia: null,
                DataCompra: conta.DataCompra), cancellationToken);
        }
        else
        {
            var conta = await dbContext.ContasReceber.AsNoTracking().SingleAsync(c => c.Id == vinculo.Id, cancellationToken);
            await contasReceber.AtualizarAsync(conta.Id, new AtualizarContaReceberRequest(
                conta.Id, conta.NumeroDocumento, conta.DataEmissao, conta.RecebedorId, conta.PagadorId,
                dados.DataVencimento, conta.FormaPagamentoId, conta.CartaoId, conta.ContaBancariaId, conta.DataLiquidacao,
                dados.ValorOriginal, dados.ValorDesconto, dados.ValorJuros, dados.ValorMulta,
                conta.QuantidadeParcelas, dados.Descricao, conta.Observacao, novosRateios, Recorrencia: null), cancellationToken);
        }
    }

    private async Task<Guid?> StatusDaVinculadaAsync(Vinculo vinculo, CancellationToken cancellationToken) =>
        vinculo.Tipo == TipoContaVinculada.Pagar
            ? await dbContext.ContasPagar.AsNoTracking().Where(c => c.Id == vinculo.Id).Select(c => (Guid?)c.StatusContaId).SingleOrDefaultAsync(cancellationToken)
            : await dbContext.ContasReceber.AsNoTracking().Where(c => c.Id == vinculo.Id).Select(c => (Guid?)c.StatusContaId).SingleOrDefaultAsync(cancellationToken);

    /// <summary>Mantém a proporção entre as categorias da vinculada; o arredondamento fica na última.</summary>
    internal static IReadOnlyCollection<RateioRequest> Redistribuir(IReadOnlyList<RateioRequest> atuais, decimal novoTotal)
    {
        if (atuais.Count == 0) return [];
        var totalAtual = atuais.Sum(r => r.Valor);
        if (atuais.Count == 1 || totalAtual == 0) return [atuais[0] with { Valor = novoTotal }];

        var resultado = new List<RateioRequest>(atuais.Count);
        var acumulado = 0m;
        foreach (var rateio in atuais.Take(atuais.Count - 1))
        {
            var valor = decimal.Round(novoTotal * (rateio.Valor / totalAtual), 2, MidpointRounding.AwayFromZero);
            acumulado += valor;
            resultado.Add(rateio with { Valor = valor });
        }

        resultado.Add(atuais[^1] with { Valor = novoTotal - acumulado });
        return resultado;
    }
}
