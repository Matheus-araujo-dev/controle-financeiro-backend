using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Recorrencias;

/// <summary>
/// Alcance da edição de uma ocorrência de recorrência, calculado no backend para a tela e para o MCP:
/// quantas contas mudam, de quais meses, quantas liquidadas ficam intocadas e quais futuras editadas à mão
/// serão sobrescritas. Mesmo critério de <c>AlterarFuturasAsync</c> (vencimento ≥ o desta conta, sem
/// liquidadas, parciais e canceladas).
/// </summary>
public sealed class PreviaAlteracaoRecorrenciaService(IAppDbContext db)
{
    public const string EscopoSoEsta = "SoEsta";
    public const string EscopoEstaEFuturas = "EstaEFuturas";

    private static readonly Guid[] StatusQueNaoMudam = [StatusConta.LiquidadaId, StatusConta.ParcialId, StatusConta.CanceladaId];

    public static string NormalizarEscopo(string? escopo) =>
        string.Equals(escopo?.Trim(), EscopoSoEsta, StringComparison.OrdinalIgnoreCase) ? EscopoSoEsta
        : string.Equals(escopo?.Trim(), EscopoEstaEFuturas, StringComparison.OrdinalIgnoreCase) ? EscopoEstaEFuturas
        : throw ValidationExceptionFactory.Create("Escopo", "Escopo deve ser 'SoEsta' ou 'EstaEFuturas'.");

    public Task<PreviaAlteracaoRecorrenciaResponse?> PreverContaPagarAsync(Guid contaId, string? escopo, CancellationToken ct) =>
        PreverAsync(contaId, pagar: true, escopo, ct);

    public Task<PreviaAlteracaoRecorrenciaResponse?> PreverContaReceberAsync(Guid contaId, string? escopo, CancellationToken ct) =>
        PreverAsync(contaId, pagar: false, escopo, ct);

    private async Task<PreviaAlteracaoRecorrenciaResponse?> PreverAsync(Guid contaId, bool pagar, string? escopo, CancellationToken ct)
    {
        var escopoNormalizado = NormalizarEscopo(escopo);
        var ocorrencias = pagar
            ? await OcorrenciasPagarAsync(contaId, ct)
            : await OcorrenciasReceberAsync(contaId, ct);
        if (ocorrencias is null) return null;
        var (regraId, referencia, todas) = ocorrencias.Value;

        var regra = await db.RegrasRecorrencia.AsNoTracking().Where(x => x.Id == regraId)
            .Select(x => x.TemplateJson).SingleAsync(ct);
        var modelo = ModeloRecorrencia.Ler(regra);
        var statusCodigos = await db.StatusContas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Codigo, ct);

        var alcance = escopoNormalizado == EscopoSoEsta
            ? todas.Where(x => x.Id == referencia.Id).ToList()
            : todas.Where(x => x.DataVencimento >= referencia.DataVencimento).ToList();
        var liquidadas = alcance.Count(x => x.StatusContaId == StatusConta.LiquidadaId || x.StatusContaId == StatusConta.ParcialId);
        var itens = alcance
            .Where(x => !StatusQueNaoMudam.Contains(x.StatusContaId))
            .OrderBy(x => x.DataVencimento)
            .Select(x => new ItemPreviaAlteracaoRecorrencia(
                x.Id, $"{x.DataVencimento.Year:D4}-{x.DataVencimento.Month:D2}", x.DataVencimento, x.ValorLiquido,
                statusCodigos.GetValueOrDefault(x.StatusContaId, ""),
                escopoNormalizado == EscopoEstaEFuturas && x.Id != referencia.Id && EditadaAMao(x, modelo)))
            .ToList();

        return new PreviaAlteracaoRecorrenciaResponse(
            contaId, regraId, escopoNormalizado, itens.Count, liquidadas,
            itens.Count(i => i.EditadaIndividualmente), escopoNormalizado == EscopoEstaEFuturas, itens,
            MontarResumo(escopoNormalizado, itens, liquidadas, aplicada: false));
    }

    /// <summary>Ocorrência que difere do modelo (valor, pessoas, forma ou dia) foi editada individualmente.</summary>
    private static bool EditadaAMao(Ocorrencia conta, ModeloRecorrencia? modelo)
    {
        if (modelo is null) return false;
        var diaModelo = modelo.DataVencimento?.Day;
        var diaEsperado = diaModelo is { } d ? Math.Min(d, DateTime.DaysInMonth(conta.DataVencimento.Year, conta.DataVencimento.Month)) : conta.DataVencimento.Day;
        return conta.ValorLiquido != modelo.ValorLiquido
            || conta.PagadorId != modelo.PagadorId
            || conta.RecebedorId != modelo.RecebedorId
            || (modelo.FormaPagamentoId is { } f && conta.FormaPagamentoId != f)
            || (!conta.Cartao && conta.DataVencimento.Day != diaEsperado);
    }

    public static string MontarResumo(string escopo, IReadOnlyList<ItemPreviaAlteracaoRecorrencia> itens, int liquidadas, bool aplicada)
    {
        var verbo = aplicada ? "alterada(s)" : "será(ão) alterada(s)";
        var meses = string.Join(", ", itens.Select(i => i.Competencia[5..] + "/" + i.Competencia[..4] +
            (i.EditadaIndividualmente ? " (editada individualmente, será sobrescrita)" : "")));
        var texto = escopo == EscopoSoEsta
            ? $"Só esta ocorrência: {itens.Count} conta {verbo} ({meses}); as demais e o modelo da recorrência ficam como estão."
            : $"Esta e as futuras em aberto: {itens.Count} conta(s) {verbo} — {meses}. O modelo da recorrência também muda " +
              "(valor, pagador/divisão, categoria, forma e dia): as ocorrências geradas depois já nascem com os valores novos.";
        if (liquidadas > 0)
            texto += $" {liquidadas} ocorrência(s) já liquidada(s) não muda(m).";
        var editadas = itens.Count(i => i.EditadaIndividualmente);
        if (editadas > 0)
            texto += $" Atenção: {editadas} ocorrência(s) futura(s) editada(s) à mão será(ão) sobrescrita(s).";
        return texto;
    }

    private sealed record Ocorrencia(
        Guid Id, DateOnly DataVencimento, decimal ValorLiquido, Guid StatusContaId,
        Guid? PagadorId, Guid? RecebedorId, Guid FormaPagamentoId, bool Cartao);

    private async Task<(Guid RegraId, Ocorrencia Referencia, List<Ocorrencia> Todas)?> OcorrenciasPagarAsync(Guid contaId, CancellationToken ct)
    {
        var regraId = await db.ContasPagar.AsNoTracking().Where(x => x.Id == contaId)
            .Select(x => new { x.RegraRecorrenciaId }).SingleOrDefaultAsync(ct);
        if (regraId is null) return null;
        if (regraId.RegraRecorrenciaId is null)
            throw ValidationExceptionFactory.Create("Recorrencia", "A conta informada não possui regra de recorrência.");
        var todas = await db.ContasPagar.AsNoTracking()
            .Where(x => x.RegraRecorrenciaId == regraId.RegraRecorrenciaId)
            .Select(x => new Ocorrencia(x.Id, x.DataVencimento, x.ValorLiquido, x.StatusContaId,
                x.PagadorId, x.RecebedorId, x.FormaPagamentoId, x.CartaoId != null))
            .ToListAsync(ct);
        return (regraId.RegraRecorrenciaId.Value, todas.Single(x => x.Id == contaId), todas);
    }

    private async Task<(Guid RegraId, Ocorrencia Referencia, List<Ocorrencia> Todas)?> OcorrenciasReceberAsync(Guid contaId, CancellationToken ct)
    {
        var regraId = await db.ContasReceber.AsNoTracking().Where(x => x.Id == contaId)
            .Select(x => new { x.RegraRecorrenciaId }).SingleOrDefaultAsync(ct);
        if (regraId is null) return null;
        if (regraId.RegraRecorrenciaId is null)
            throw ValidationExceptionFactory.Create("Recorrencia", "A conta informada não possui regra de recorrência.");
        var todas = await db.ContasReceber.AsNoTracking()
            .Where(x => x.RegraRecorrenciaId == regraId.RegraRecorrenciaId)
            .Select(x => new Ocorrencia(x.Id, x.DataVencimento, x.ValorLiquido, x.StatusContaId,
                (Guid?)x.PagadorId, x.RecebedorId, x.FormaPagamentoId, x.CartaoId != null))
            .ToListAsync(ct);
        return (regraId.RegraRecorrenciaId.Value, todas.Single(x => x.Id == contaId), todas);
    }
}
