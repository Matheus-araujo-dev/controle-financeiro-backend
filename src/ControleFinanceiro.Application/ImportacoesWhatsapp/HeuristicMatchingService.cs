using System.Globalization;
using System.Text;

namespace ControleFinanceiro.Application.ImportacoesWhatsapp;

public interface IHeuristicMatchingService
{
    HistoricalPredictionData? TentarPredicaoHeuristicaCompraCartao(
        ImportacaoWhatsappSuggestionPayload payload,
        IReadOnlyCollection<ContaGerencialHeuristicaData> contas);
}

public sealed class HeuristicMatchingService : IHeuristicMatchingService
{
    public HistoricalPredictionData? TentarPredicaoHeuristicaCompraCartao(
        ImportacaoWhatsappSuggestionPayload payload,
        IReadOnlyCollection<ContaGerencialHeuristicaData> contas)
    {
        if (contas.Count == 0)
        {
            return null;
        }

        var textoNormalizado = NormalizarTextoHeuristico(payload.Descricao);
        if (string.IsNullOrWhiteSpace(textoNormalizado))
        {
            return null;
        }

        var conta = EncontrarContaHeuristica(contas, textoNormalizado);
        if (conta is null)
        {
            return null;
        }

        return new HistoricalPredictionData(
            conta.Id,
            conta.MembroPadraoId,
            null,
            false,
            false,
            0,
            0.67m);
    }

    private static ContaGerencialHeuristicaData? EncontrarContaHeuristica(
        IReadOnlyCollection<ContaGerencialHeuristicaData> contas,
        string textoNormalizado)
    {
        // PRD-08: os marcadores casam por palavra inteira; o sufixo "*" indica prefixo de palavra
        // ("SUPERMERC*" casa "SUPERMERCADO", mas "ALE" não casa "ALEXANDRE" nem "GALERIA").
        var tokens = textoNormalizado.Split(' ');
        return EncontrarContaPorCategoria(contas, tokens, ["SUPERMERCADO"], ["SUPERMERC*", "SUPERKIT", "SACOLAO*"])
            ?? EncontrarContaPorCategoria(contas, tokens, ["FARMACIA", "DROGARIA"], ["FARMAC*", "DROGAR*", "ARAUJO", "PACHECO", "ULTRAFARMA", "PAGUE MENOS", "DROGA RAIA"])
            ?? EncontrarContaPorCategoria(contas, tokens, ["COMBUST", "POSTO"], ["POSTO", "COMBUST*", "IPIRANGA", "SHELL", "ALE", "PETROBRAS"])
            ?? EncontrarContaPorCategoria(contas, tokens, ["APP TAXI", "TAXI", "ONIBUS", "TRANSPORTE"], ["UBER", "99", "99APP", "99POP", "CABIFY", "TAXI"])
            ?? EncontrarContaPorCategoria(contas, tokens, ["LANCHES", "DELIVERY"], ["IFOOD*", "RAPPI", "DELIVERY", "PIZZA*", "BURGER*", "BURGUER*", "LANCH*"])
            ?? EncontrarContaPorCategoria(contas, tokens, ["RESTAUR"], ["RESTAUR*", "SKALLA", "CHURRASC*"]);
    }

    private static ContaGerencialHeuristicaData? EncontrarContaPorCategoria(
        IReadOnlyCollection<ContaGerencialHeuristicaData> contas,
        string[] tokens,
        IReadOnlyCollection<string> marcadoresConta,
        IReadOnlyCollection<string> marcadoresLancamento)
    {
        if (!marcadoresLancamento.Any(marcador => ContemMarcador(tokens, marcador)))
        {
            return null;
        }

        // Na descrição da conta gerencial os marcadores são radicais ("COMBUST", "RESTAUR"):
        // casam no início de uma palavra, nunca no meio ("POSTO" não casa "IMPOSTOS").
        return contas.FirstOrDefault(conta =>
        {
            var tokensConta = NormalizarTextoHeuristico(conta.Descricao).Split(' ');
            return marcadoresConta.Any(marcador => ContemMarcador(tokensConta, marcador + "*"));
        });
    }

    /// <summary>
    /// Verifica se a sequência de palavras do marcador aparece em <paramref name="tokens"/>. Cada
    /// palavra tem de ser igual; com sufixo "*", a última palavra pode ser só o início da palavra.
    /// </summary>
    internal static bool ContemMarcador(string[] tokens, string marcador)
    {
        var prefixo = marcador.EndsWith('*');
        var palavras = marcador.TrimEnd('*').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (palavras.Length == 0)
        {
            return false;
        }

        for (var inicio = 0; inicio + palavras.Length <= tokens.Length; inicio++)
        {
            var casou = true;
            for (var i = 0; i < palavras.Length && casou; i++)
            {
                var token = tokens[inicio + i];
                var ultima = i == palavras.Length - 1;
                casou = ultima && prefixo
                    ? token.StartsWith(palavras[i], StringComparison.Ordinal)
                    : string.Equals(token, palavras[i], StringComparison.Ordinal);
            }

            if (casou)
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizarTextoHeuristico(string? valor)
    {
        if (string.IsNullOrWhiteSpace(valor))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(valor.Length);
        var normalized = valor.Normalize(NormalizationForm.FormD);

        foreach (var caractere in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(caractere) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            builder.Append(char.IsLetterOrDigit(caractere) ? char.ToUpperInvariant(caractere) : ' ');
        }

        return string.Join(
            ' ',
            builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}