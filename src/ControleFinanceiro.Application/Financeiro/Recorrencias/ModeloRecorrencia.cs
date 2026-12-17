using System.Text.Json;
using ControleFinanceiro.Domain.Financeiro;

namespace ControleFinanceiro.Application.Financeiro.Recorrencias;

/// <summary>
/// Leitura neutra do modelo (TemplateJson) de uma regra de recorrência de conta a pagar ou a receber:
/// é dele que nascem as próximas ocorrências do horizonte, então é ele que a tela de recorrências, o
/// MCP e o verificador de responsável mostram — não a conta de origem, que pode ter ficado com o valor antigo.
/// </summary>
internal sealed record ModeloRecorrencia(
    string? Descricao,
    decimal ValorOriginal,
    decimal ValorDesconto,
    decimal ValorJuros,
    decimal ValorMulta,
    Guid? PagadorId,
    Guid? RecebedorId,
    Guid? FormaPagamentoId,
    DateOnly? DataVencimento)
{
    public decimal ValorLiquido =>
        decimal.Round(ValorOriginal - ValorDesconto + ValorJuros + ValorMulta, 2, MidpointRounding.AwayFromZero);

    /// <summary>Membro responsável: pagador da conta a pagar, recebedor da conta a receber.</summary>
    public Guid? ResponsavelId(TipoLancamentoRecorrencia tipo) =>
        tipo == TipoLancamentoRecorrencia.ContaPagar ? PagadorId : RecebedorId;

    public static ModeloRecorrencia? Ler(string? templateJson)
    {
        if (string.IsNullOrWhiteSpace(templateJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(templateJson);
            var raiz = doc.RootElement;
            if (raiz.ValueKind != JsonValueKind.Object) return null;
            return new ModeloRecorrencia(
                Texto(raiz, "Descricao"),
                Numero(raiz, "ValorOriginal"), Numero(raiz, "ValorDesconto"),
                Numero(raiz, "ValorJuros"), Numero(raiz, "ValorMulta"),
                Id(raiz, "PagadorId"), Id(raiz, "RecebedorId"), Id(raiz, "FormaPagamentoId"),
                raiz.TryGetProperty("DataVencimento", out var v) && v.ValueKind == JsonValueKind.String &&
                DateOnly.TryParse(v.GetString(), out var d) ? d : null);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Texto(JsonElement e, string nome) =>
        e.TryGetProperty(nome, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static decimal Numero(JsonElement e, string nome) =>
        e.TryGetProperty(nome, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : 0m;

    private static Guid? Id(JsonElement e, string nome) =>
        e.TryGetProperty(nome, out var v) && v.ValueKind == JsonValueKind.String && Guid.TryParse(v.GetString(), out var g) && g != Guid.Empty
            ? g : null;
}
