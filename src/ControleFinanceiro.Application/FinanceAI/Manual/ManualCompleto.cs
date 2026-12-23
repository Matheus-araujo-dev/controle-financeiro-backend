using System.Text;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Tools;

namespace ControleFinanceiro.Application.FinanceAI.Manual;

/// <summary>Uma parte do manual completo (para leitura paginada pela ferramenta consultar_manual).</summary>
public sealed record ParteManualCompleto(int Numero, string Conteudo, IReadOnlyList<string> Titulos);

/// <summary>
/// Manual completo do sistema (usuário e LLM): um único markdown embutido
/// (<c>FinanceAI/Manual/ManualCompleto.md</c>) com conceitos, entidades, status, regras de negócio,
/// fluxos, endpoints REST e o catálogo de todas as ferramentas do MCP. O catálogo fica entre
/// <see cref="InicioCatalogo"/> e <see cref="FimCatalogo"/> e é GERADO de <see cref="ManualMcp"/>
/// (mesmo schema e mesmo texto do consultar_manual); um teste confere que o arquivo versionado está
/// igual ao gerado (<c>CF_UPDATE_MANUAL=1</c> regrava). É entregue ao cliente MCP como recurso
/// <see cref="Uri"/> e pela ferramenta consultar_manual com ferramenta = <see cref="Nome"/>.
/// </summary>
public static class ManualCompleto
{
    public const string Nome = "manual_completo";

    public const string Uri = "manual://completo";

    public const string MimeType = "text/markdown";

    public const string InicioCatalogo = "<!-- INICIO_CATALOGO_GERADO (não edite à mão: CF_UPDATE_MANUAL=1 regrava) -->";

    public const string FimCatalogo = "<!-- FIM_CATALOGO_GERADO -->";

    public const string NomeRecurso = "ControleFinanceiro.Application.FinanceAI.Manual.ManualCompleto.md";

    private static readonly Lazy<string> Conteudo = new(Carregar);

    /// <summary>O markdown completo, exatamente como versionado.</summary>
    public static string Texto => Conteudo.Value;

    private static string Carregar()
    {
        using var stream = typeof(ManualCompleto).Assembly.GetManifestResourceStream(NomeRecurso)
            ?? throw new InvalidOperationException($"Recurso embutido '{NomeRecurso}' não encontrado.");
        using var leitor = new StreamReader(stream, Encoding.UTF8);
        return leitor.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>Troca o trecho entre os marcadores pelo catálogo informado (usado no teste de sincronia).</summary>
    public static string ComCatalogo(string markdown, string catalogo)
    {
        var inicio = markdown.IndexOf(InicioCatalogo, StringComparison.Ordinal);
        var fim = markdown.IndexOf(FimCatalogo, StringComparison.Ordinal);
        if (inicio < 0 || fim < inicio)
            throw new InvalidOperationException("Marcadores do catálogo gerado não encontrados no manual completo.");

        return markdown[..(inicio + InicioCatalogo.Length)] + "\n\n" + catalogo.Trim() + "\n\n" + markdown[fim..];
    }

    /// <summary>
    /// Catálogo de todas as ferramentas, por grupo do índice: tipo, lote, permissão e o manual de
    /// cada uma (seções escritas à mão + tabela de campos gerada do schema + receitas).
    /// </summary>
    public static string GerarCatalogo(IEnumerable<IFinanceTool> ferramentas)
    {
        var lista = ferramentas.ToList();
        var indice = ManualMcp.Indice(lista);
        var sb = new StringBuilder();
        sb.Append("Total: ").Append(lista.Count).Append(" ferramentas. Legenda: [leitura] não grava; [escrita] grava em duas etapas ")
            .Append("(prévia + confirmação); [lote] aceita `itens`/`atomico`; [admin] só Administrador.\n");

        foreach (var grupo in indice.Grupos)
        {
            sb.Append("\n### ").Append(grupo.Titulo).Append("\n\n");
            foreach (var entrada in grupo.Ferramentas)
                sb.Append("- `").Append(entrada.Ferramenta).Append("` ").Append(Marcas(entrada.Ferramenta, entrada.SomenteLeitura, entrada.AceitaLote))
                    .Append(" — ").Append(entrada.Resumo).Append('\n');

            foreach (var entrada in grupo.Ferramentas)
            {
                var ferramenta = lista.First(f => f.Name == entrada.Ferramenta);
                var manual = ManualMcp.Montar(ferramenta);
                sb.Append("\n#### `").Append(manual.Ferramenta).Append("` ")
                    .Append(Marcas(manual.Ferramenta, manual.SomenteLeitura, manual.AceitaLote)).Append("\n\n")
                    .Append(manual.Resumo).Append('\n');
                foreach (var secao in manual.Secoes)
                {
                    sb.Append("\n##### ").Append(secao.Titulo).Append("\n\n")
                        .Append(RebaixarTitulos(secao.Markdown, niveis: 3)).Append('\n');
                }
            }
        }

        return sb.ToString().Trim();
    }

    private static string Marcas(string nome, bool somenteLeitura, bool aceitaLote) =>
        (somenteLeitura ? "[leitura]" : "[escrita]")
        + (aceitaLote ? " [lote]" : string.Empty)
        + (!FerramentasApenasAdministrador.Contem(nome) ? string.Empty
            : FerramentasApenasAdministrador.AcoesLiberadasAoMembro.TryGetValue(nome, out var liberadas)
                ? $" [admin; membro também: acao={string.Join(", ", liberadas.Order(StringComparer.Ordinal))}]"
                : " [admin]");

    /// <summary>Rebaixa os títulos markdown (fora de blocos de código) em <paramref name="niveis"/>, até o nível 6.</summary>
    public static string RebaixarTitulos(string markdown, int niveis)
    {
        var sb = new StringBuilder();
        var dentroDeCodigo = false;
        foreach (var linha in markdown.Split('\n'))
        {
            if (linha.TrimStart().StartsWith("```", StringComparison.Ordinal))
                dentroDeCodigo = !dentroDeCodigo;

            if (!dentroDeCodigo && linha.StartsWith('#'))
            {
                var nivel = linha.TakeWhile(c => c == '#').Count();
                var texto = linha[nivel..].TrimStart();
                sb.Append(new string('#', Math.Min(6, nivel + niveis))).Append(' ').Append(texto).Append('\n');
            }
            else
            {
                sb.Append(linha).Append('\n');
            }
        }

        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>
    /// Divide o manual em partes de até <paramref name="maximoCaracteres"/>, cortando em títulos
    /// (níveis 2 a 4, fora de código) e, para um bloco maior que o teto, em quebras de linha.
    /// </summary>
    public static IReadOnlyList<ParteManualCompleto> Partes(int maximoCaracteres) => Partes(Texto, maximoCaracteres);

    public static IReadOnlyList<ParteManualCompleto> Partes(string markdown, int maximoCaracteres)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximoCaracteres, 200);

        var blocos = new List<string>();
        var atual = new StringBuilder();
        var dentroDeCodigo = false;
        foreach (var linha in markdown.Split('\n'))
        {
            if (linha.TrimStart().StartsWith("```", StringComparison.Ordinal))
                dentroDeCodigo = !dentroDeCodigo;
            if (!dentroDeCodigo && atual.Length > 0
                && (linha.StartsWith("## ", StringComparison.Ordinal) || linha.StartsWith("### ", StringComparison.Ordinal)
                    || linha.StartsWith("#### ", StringComparison.Ordinal)))
            {
                blocos.Add(atual.ToString());
                atual.Clear();
            }

            atual.Append(linha).Append('\n');
        }

        if (atual.Length > 0)
            blocos.Add(atual.ToString());

        var pedacos = blocos.SelectMany(b => b.Length <= maximoCaracteres ? [b] : CortarPorLinha(b, maximoCaracteres));
        var partes = new List<string>();
        var parte = new StringBuilder();
        foreach (var pedaco in pedacos)
        {
            if (parte.Length > 0 && parte.Length + pedaco.Length > maximoCaracteres)
            {
                partes.Add(parte.ToString());
                parte.Clear();
            }

            parte.Append(pedaco);
        }

        if (parte.Length > 0)
            partes.Add(parte.ToString());

        return partes
            .Select((conteudo, i) => new ParteManualCompleto(i + 1, conteudo.TrimEnd('\n'), Titulos(conteudo)))
            .ToList();
    }

    private static IEnumerable<string> CortarPorLinha(string bloco, int maximo)
    {
        var sb = new StringBuilder();
        foreach (var linha in bloco.Split('\n'))
        {
            var texto = linha + "\n";
            while (texto.Length > maximo)
            {
                if (sb.Length > 0)
                {
                    yield return sb.ToString();
                    sb.Clear();
                }

                yield return texto[..maximo];
                texto = texto[maximo..];
            }

            if (sb.Length + texto.Length > maximo)
            {
                yield return sb.ToString();
                sb.Clear();
            }

            sb.Append(texto);
        }

        if (sb.Length > 0)
            yield return sb.ToString();
    }

    private static List<string> Titulos(string conteudo)
    {
        var titulos = new List<string>();
        var dentroDeCodigo = false;
        foreach (var linha in conteudo.Split('\n'))
        {
            if (linha.TrimStart().StartsWith("```", StringComparison.Ordinal))
                dentroDeCodigo = !dentroDeCodigo;
            if (!dentroDeCodigo && (linha.StartsWith("## ", StringComparison.Ordinal) || linha.StartsWith("### ", StringComparison.Ordinal)))
                titulos.Add(linha.TrimStart('#', ' '));
        }

        return titulos;
    }
}
