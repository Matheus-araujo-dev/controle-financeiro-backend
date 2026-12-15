using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace ControleFinanceiro.Application.FinanceAI.Manual;

/// <summary>Seção de um documento do manual (título e corpo em markdown, sem a linha do título).</summary>
public sealed record SecaoManual(string Chave, string Titulo, string Markdown);

/// <summary>Receita pronta: argumentos JSON de uma chamada real (validados contra o schema nos testes).</summary>
public sealed record ReceitaManual(string Titulo, string Ferramenta, string Json);

/// <summary>Documento escrito à mão (markdown embutido): grupo, resumo de uma linha e seções.</summary>
public sealed record DocumentoManual(
    string Nome,
    string Grupo,
    string Resumo,
    IReadOnlyList<SecaoManual> Secoes,
    IReadOnlyList<ReceitaManual> Receitas);

/// <summary>
/// Partes escritas à mão do manual do MCP: um arquivo markdown por ferramenta (e o
/// <c>visao_geral.md</c>) embutidos no assembly. Formato:
/// <code>
/// ---
/// grupo: lancamentos
/// resumo: Registra uma despesa…
/// ---
/// ## Para que serve {#para_que_serve}
/// …
/// ### Despesa simples
/// ```json
/// { "descricao": "Mercado", "valor": 45.9 }
/// ```
/// </code>
/// Um bloco <c>```json</c> é uma receita da própria ferramenta; <c>```json outra_ferramenta</c> é uma
/// receita de outra ferramenta (ex.: a busca que antecede a alteração).
/// </summary>
public static class ConteudoManual
{
    public const string VisaoGeral = "visao_geral";

    private const string PrefixoRecurso = "ControleFinanceiro.Application.FinanceAI.Manual.Conteudo.";

    private static readonly Lazy<FrozenDictionary<string, DocumentoManual>> Documentos = new(Carregar);

    private static readonly Regex TituloSecao = new(@"^##\s+(?<titulo>.+?)\s*(?:\{#(?<chave>[a-z0-9_]+)\})?\s*$", RegexOptions.Compiled);
    private static readonly Regex TituloReceita = new(@"^###\s+(?<titulo>.+?)\s*$", RegexOptions.Compiled);

    public static IReadOnlyCollection<string> Nomes => Documentos.Value.Keys;

    public static DocumentoManual? Obter(string nome) =>
        Documentos.Value.TryGetValue(nome, out var documento) ? documento : null;

    private static FrozenDictionary<string, DocumentoManual> Carregar()
    {
        var assembly = typeof(ConteudoManual).Assembly;
        var documentos = new Dictionary<string, DocumentoManual>(StringComparer.Ordinal);
        foreach (var recurso in assembly.GetManifestResourceNames())
        {
            if (!recurso.StartsWith(PrefixoRecurso, StringComparison.Ordinal) || !recurso.EndsWith(".md", StringComparison.Ordinal))
                continue;

            var nome = recurso[PrefixoRecurso.Length..^3];
            documentos[nome] = Interpretar(nome, Ler(assembly, recurso));
        }

        return documentos.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static string Ler(Assembly assembly, string recurso)
    {
        using var stream = assembly.GetManifestResourceStream(recurso)!;
        using var leitor = new StreamReader(stream, Encoding.UTF8);
        return leitor.ReadToEnd();
    }

    /// <summary>Interpreta o markdown de um documento (público para os testes de formato).</summary>
    public static DocumentoManual Interpretar(string nome, string markdown)
    {
        var linhas = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var indice = 0;
        var metadados = new Dictionary<string, string>(StringComparer.Ordinal);
        if (linhas.Length > 0 && linhas[0].Trim() == "---")
        {
            for (indice = 1; indice < linhas.Length && linhas[indice].Trim() != "---"; indice++)
            {
                var separador = linhas[indice].IndexOf(':', StringComparison.Ordinal);
                if (separador > 0)
                    metadados[linhas[indice][..separador].Trim()] = linhas[indice][(separador + 1)..].Trim();
            }

            indice++;
        }

        var secoes = new List<SecaoManual>();
        var receitas = new List<ReceitaManual>();
        string? chave = null, titulo = null, tituloReceita = null;
        var corpo = new StringBuilder();
        var dentroDeCodigo = false;
        string? ferramentaCodigo = null;
        var codigo = new StringBuilder();

        void FecharSecao()
        {
            if (chave is not null)
                secoes.Add(new SecaoManual(chave, titulo!, corpo.ToString().Trim('\n')));
            corpo.Clear();
        }

        for (; indice < linhas.Length; indice++)
        {
            var linha = linhas[indice];
            if (linha.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                if (!dentroDeCodigo)
                {
                    var info = linha.Trim()[3..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    dentroDeCodigo = true;
                    ferramentaCodigo = info.Length > 0 && info[0] == "json" ? (info.Length > 1 ? info[1] : nome) : null;
                    codigo.Clear();
                }
                else
                {
                    dentroDeCodigo = false;
                    if (ferramentaCodigo is not null)
                        receitas.Add(new ReceitaManual(tituloReceita ?? titulo ?? nome, ferramentaCodigo, codigo.ToString().Trim()));
                    ferramentaCodigo = null;
                }

                corpo.Append(linha).Append('\n');
                continue;
            }

            if (dentroDeCodigo)
            {
                codigo.Append(linha).Append('\n');
                corpo.Append(linha).Append('\n');
                continue;
            }

            var secao = TituloSecao.Match(linha);
            if (secao.Success)
            {
                FecharSecao();
                titulo = secao.Groups["titulo"].Value;
                chave = secao.Groups["chave"].Success ? secao.Groups["chave"].Value : Chave(titulo);
                tituloReceita = null;
                continue;
            }

            var receita = TituloReceita.Match(linha);
            if (receita.Success)
                tituloReceita = receita.Groups["titulo"].Value;

            corpo.Append(linha).Append('\n');
        }

        FecharSecao();
        return new DocumentoManual(
            nome,
            metadados.GetValueOrDefault("grupo") ?? GruposManual.Outros,
            metadados.GetValueOrDefault("resumo") ?? string.Empty,
            secoes,
            receitas);
    }

    /// <summary>Chave de seção a partir do título: minúsculas, sem acento, palavras unidas por "_".</summary>
    public static string Chave(string titulo)
    {
        var semAcento = new StringBuilder();
        foreach (var c in titulo.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            semAcento.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }

        return string.Join('_', semAcento.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}

/// <summary>Grupos do índice do manual, na ordem em que aparecem.</summary>
public static class GruposManual
{
    public const string Outros = "outros";

    public static IReadOnlyList<(string Chave, string Titulo)> Todos { get; } =
    [
        ("inicio", "Começo e referência"),
        ("consulta", "Consultas (somente leitura)"),
        ("lancamentos", "Lançamentos: criar, alterar, baixar, cancelar"),
        ("cartao_fatura", "Cartão de crédito e fatura"),
        ("recorrencia_reembolso", "Recorrência e reembolso"),
        ("lote_lixeira_desfazer", "Lote, lixeira e desfazer"),
        ("cadastros", "Cadastros"),
        ("conciliacao_importacao", "Conciliação bancária e importação do WhatsApp"),
        ("planejamento", "Planejamento: planos, metas, compras, investimentos, fechamento"),
        ("arquivos_anexos", "Arquivos e anexos"),
        ("alertas", "Alertas e notificações"),
        (Outros, "Outras ferramentas")
    ];

    public static string Titulo(string chave) =>
        Todos.FirstOrDefault(g => g.Chave == chave).Titulo ?? chave;
}
