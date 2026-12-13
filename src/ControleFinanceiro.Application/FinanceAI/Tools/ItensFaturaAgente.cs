using System.Globalization;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Importacao;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Leitura comum do preview (importar_fatura_cartao) e da confirmação (confirmar_importacao_fatura)
/// (CC-05): datas DD/MM/YYYY, cartão por nome e itens com a mesma chave de importação do
/// <see cref="CsvFaturaParser"/> — compras iguais na mesma fatura viram ocorrências distintas.
/// </summary>
internal static class ItensFaturaAgente
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly string[] FormatosData = ["dd/MM/yyyy", "dd/MM/yy", "d/M/yyyy"];

    internal sealed record CartaoAtivo(Guid Id, string Nome, string Bandeira, string NumeroFinal);

    internal sealed record ItemLido(CsvFaturaItem Item, string Chave, bool ImportarMesmoSeDuplicata);

    internal sealed record Leitura(IReadOnlyList<ItemLido> Itens, IReadOnlyList<int> PosicoesInvalidas);

    public static DateOnly? LerData(string? texto) =>
        DateOnly.TryParseExact(texto, FormatosData, Pt, DateTimeStyles.None, out var data) ? data : null;

    /// <summary>Cartões ativos e o primeiro cujo nome contém (ou está contido em) <paramref name="nome"/>.</summary>
    public static async Task<(CartaoAtivo? Encontrado, IReadOnlyList<CartaoAtivo> Ativos)> EncontrarCartaoAsync(
        IAppDbContext db, string nome, CancellationToken cancellationToken)
    {
        var ativos = await db.Cartoes
            .AsNoTracking()
            .Where(c => c.Ativo)
            .Select(c => new CartaoAtivo(c.Id, c.Nome, c.Bandeira, c.NumeroFinal))
            .ToListAsync(cancellationToken);

        var encontrado = ativos.FirstOrDefault(c => c.Nome.Contains(nome, StringComparison.OrdinalIgnoreCase))
            ?? ativos.FirstOrDefault(c => nome.Contains(c.Nome, StringComparison.OrdinalIgnoreCase));

        return (encontrado, ativos);
    }

    /// <summary>Lê os itens; os sem data válida, descrição ou valor positivo vão para as posições inválidas (1-based).</summary>
    public static Leitura LerItens(JsonArray itens, DateOnly vencimento)
    {
        var lidos = new List<ItemLido>();
        var invalidos = new List<int>();
        var ocorrencias = new Dictionary<string, int>();

        for (var indice = 0; indice < itens.Count; indice++)
        {
            var node = itens[indice];
            var data = LerData(node?["dataTransacao"]?.GetValue<string>());
            var descricao = node?["descricao"]?.GetValue<string>();
            var valor = node?["valor"]?.GetValue<decimal>() ?? 0;
            var numeroParcela = node?["numeroParcela"]?.GetValue<int>() ?? 1;
            var quantidadeParcelas = node?["quantidadeParcelas"]?.GetValue<int>() ?? 1;
            var importarMesmoSeDuplicata = node?["importarMesmoSeDuplicata"]?.GetValue<bool>() ?? false;

            if (data is null || string.IsNullOrWhiteSpace(descricao) || valor <= 0)
            {
                invalidos.Add(indice + 1);
                continue;
            }

            var item = new CsvFaturaItem(data.Value, descricao, valor, vencimento, numeroParcela, quantidadeParcelas);
            var chave = CsvFaturaParser.GerarChave(item);
            ocorrencias.TryGetValue(chave, out var vezes);
            ocorrencias[chave] = ++vezes;
            if (vezes > 1) chave += $"-{vezes}";

            lidos.Add(new ItemLido(item, chave, importarMesmoSeDuplicata));
        }

        return new Leitura(lidos, invalidos);
    }
}
