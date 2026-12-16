using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Tools;

namespace ControleFinanceiro.Application.FinanceAI.Manual;

/// <summary>Campo de uma ferramenta, gerado do MESMO schema enviado ao cliente MCP (não diverge).</summary>
public sealed record CampoManual(
    string Nome,
    string Tipo,
    bool Obrigatorio,
    IReadOnlyList<string>? Valores,
    string Descricao,
    string? Padrao,
    IReadOnlyList<CampoManual>? Itens);

/// <summary>Manual completo de uma ferramenta (ou da visão geral): partes escritas à mão + referência de campos gerada.</summary>
public sealed record ManualFerramenta(
    string Ferramenta,
    string Grupo,
    string GrupoTitulo,
    string Resumo,
    bool SomenteLeitura,
    bool AceitaLote,
    IReadOnlyList<SecaoManual> Secoes,
    IReadOnlyList<CampoManual> Campos,
    IReadOnlyList<ReceitaManual> Receitas);

public sealed record EntradaIndiceManual(string Ferramenta, string Resumo, bool SomenteLeitura, bool AceitaLote);

public sealed record GrupoIndiceManual(string Chave, string Titulo, IReadOnlyList<EntradaIndiceManual> Ferramentas);

public sealed record SecaoIndiceManual(string Chave, string Titulo);

public sealed record IndiceManual(
    string Instrucoes,
    IReadOnlyList<SecaoIndiceManual> VisaoGeral,
    IReadOnlyList<GrupoIndiceManual> Grupos);

/// <summary>
/// Monta o manual do MCP. As partes de texto (para que serve, quando usar, regras, receitas,
/// erros comuns, sequência de chamadas) vêm do markdown embutido de cada ferramenta
/// (<see cref="ConteudoManual"/>); a referência de campos é GERADA do schema que a própria
/// ferramenta envia ao cliente (<see cref="ConfirmacaoEscrita.Schema"/>, que para as operações
/// guiadas vem dos <c>CampoOperacao</c>) — campo novo aparece no manual sem edição manual.
/// </summary>
public static class ManualMcp
{
    public const string ChaveCampos = "campos";

    public const string Instrucoes =
        "Antes de usar pela primeira vez nesta conversa uma ferramenta que grava, chame consultar_manual com 'ferramenta' " +
        "(e 'secao' para um trecho). Em dúvida sobre conceitos (membros × recebedores, fatura, recorrência, divisão \"unica\" × \"cada\", " +
        "lote, lixeira, desfazer), leia consultar_manual com ferramenta 'visao_geral'. O manual completo do sistema (regras, fluxos, " +
        "status, endpoints e todas as ferramentas) está em consultar_manual com ferramenta 'manual_completo' (por partes) e no recurso MCP manual://completo.";

    private static readonly Regex PadraoComDoisPontos = new(@"[Pp]adrão:\s*(?<valor>[^.;)]+)", RegexOptions.Compiled);
    private static readonly Regex PadraoEntreParenteses = new(@"\([Pp]adrão\s+(?<valor>[^):]+)\)", RegexOptions.Compiled);

    public static bool PossuiManual(string ferramenta) => ConteudoManual.Obter(ferramenta) is not null;

    public static IndiceManual Indice(IEnumerable<IFinanceTool> ferramentas)
    {
        var entradas = ferramentas
            .Select(f => (Grupo: ConteudoManual.Obter(f.Name)?.Grupo ?? GruposManual.Outros, Entrada: Entrada(f)))
            .ToList();

        var grupos = GruposManual.Todos
            .Select(g => new GrupoIndiceManual(g.Chave, g.Titulo, entradas
                .Where(e => e.Grupo == g.Chave)
                .Select(e => e.Entrada)
                .OrderBy(e => e.Ferramenta, StringComparer.Ordinal)
                .ToList()))
            .Where(g => g.Ferramentas.Count > 0)
            .ToList();

        var visaoGeral = ConteudoManual.Obter(ConteudoManual.VisaoGeral)?.Secoes
            .Select(s => new SecaoIndiceManual(s.Chave, s.Titulo)).ToList() ?? [];

        return new IndiceManual(Instrucoes, visaoGeral, grupos);
    }

    public static ManualFerramenta? VisaoGeral()
    {
        var documento = ConteudoManual.Obter(ConteudoManual.VisaoGeral);
        return documento is null
            ? null
            : new ManualFerramenta(ConteudoManual.VisaoGeral, ConteudoManual.VisaoGeral, "Visão geral", documento.Resumo,
                true, false, documento.Secoes, [], documento.Receitas);
    }

    public static ManualFerramenta Montar(IFinanceTool ferramenta)
    {
        var documento = ConteudoManual.Obter(ferramenta.Name);
        var campos = Campos(ferramenta);
        var secoes = new List<SecaoManual>();
        var tabela = new SecaoManual(ChaveCampos, "Campos (gerado do schema)", TabelaCampos(campos));

        if (documento is null)
        {
            secoes.Add(new SecaoManual("para_que_serve", "Para que serve", ConfirmacaoEscrita.Descricao(ferramenta)));
            secoes.Add(tabela);
        }
        else
        {
            // A tabela de campos entra logo depois de "quando usar" (ou da primeira seção).
            var posicao = documento.Secoes.ToList().FindIndex(s => s.Chave == "quando_usar");
            posicao = posicao < 0 ? Math.Min(1, documento.Secoes.Count) : posicao + 1;
            secoes.AddRange(documento.Secoes);
            secoes.Insert(posicao, tabela);
        }

        var grupo = documento?.Grupo ?? GruposManual.Outros;
        return new ManualFerramenta(
            ferramenta.Name,
            grupo,
            GruposManual.Titulo(grupo),
            documento?.Resumo is { Length: > 0 } resumo ? resumo : PrimeiraFrase(ferramenta.Description),
            FerramentasSomenteLeitura.Contem(ferramenta.Name),
            FerramentasComLote.Contem(ferramenta.Name),
            secoes,
            campos,
            documento?.Receitas ?? []);
    }

    /// <summary>Campos do schema enviado ao cliente (com "confirmacao", "itens" e "atomico" quando valem).</summary>
    public static IReadOnlyList<CampoManual> Campos(IFinanceTool ferramenta)
    {
        JsonObject? esquema;
        try
        {
            esquema = JsonNode.Parse(ConfirmacaoEscrita.Schema(ferramenta)) as JsonObject;
        }
        catch (JsonException)
        {
            return [];
        }

        if (esquema is null)
            return [];

        // Ferramenta com lote: o "required" sai do topo e vale por item; o manual mostra o da chamada individual.
        if (esquema["required"] is null
            && esquema["properties"]?[FerramentasComLote.CampoItens]?["items"]?["required"] is JsonArray obrigatoriosItem)
            esquema["required"] = obrigatoriosItem.DeepClone();

        return CamposDoObjeto(esquema);
    }

    private static List<CampoManual> CamposDoObjeto(JsonObject objeto)
    {
        if (objeto["properties"] is not JsonObject propriedades)
            return [];

        var obrigatorios = (objeto["required"] as JsonArray)?.Select(n => n?.ToString()).ToHashSet() ?? [];
        var campos = new List<CampoManual>();
        foreach (var (nome, valor) in propriedades)
        {
            if (valor is not JsonObject definicao)
                continue;

            var tipo = definicao["type"]?.ToString() ?? "string";
            var descricao = definicao["description"]?.ToString() ?? string.Empty;
            var valores = (definicao["enum"] as JsonArray)?.Select(v => v?.ToString() ?? string.Empty).ToList();
            IReadOnlyList<CampoManual>? itens = null;
            if (definicao["items"] is JsonObject item)
            {
                // O lote repete os campos da chamada individual: não duplica a tabela.
                if (nome != FerramentasComLote.CampoItens && item["properties"] is JsonObject)
                    itens = CamposDoObjeto(item);
                else if (item["type"]?.ToString() is { } tipoItem && item["properties"] is null)
                    tipo = $"array<{tipoItem}>";
                if (item["enum"] is JsonArray enumItem)
                    valores = enumItem.Select(v => v?.ToString() ?? string.Empty).ToList();
            }

            campos.Add(new CampoManual(nome, tipo, obrigatorios.Contains(nome), valores, descricao, Padrao(descricao), itens));
        }

        return campos;
    }

    /// <summary>"Padrão: X" ou "(padrão X)" da descrição do campo; null quando a descrição não declara padrão.</summary>
    internal static string? Padrao(string descricao)
    {
        var match = PadraoComDoisPontos.Match(descricao);
        if (!match.Success)
            match = PadraoEntreParenteses.Match(descricao);
        return match.Success ? match.Groups["valor"].Value.Trim() : null;
    }

    public static string TabelaCampos(IReadOnlyList<CampoManual> campos)
    {
        if (campos.Count == 0)
            return "Esta ferramenta não recebe campos.";

        var sb = new StringBuilder();
        sb.Append("Gerado do mesmo schema que a ferramenta usa (não diverge). Campo opcional omitido: vale o padrão indicado; ")
            .Append("sem padrão indicado, o campo não é aplicado — nas operações guiadas, o que for necessário e não puder ser inferido ")
            .Append("do cadastro/histórico volta como pergunta em status \"incompleto\". Campo fora desta lista é recusado.\n\n")
            .Append("| Campo | Tipo | Obrigatório | Valores aceitos | Padrão (se omitido) | Descrição |\n")
            .Append("|---|---|---|---|---|---|\n");
        foreach (var campo in campos)
            Linha(sb, campo, prefixo: string.Empty);
        return sb.ToString().TrimEnd();
    }

    private static void Linha(StringBuilder sb, CampoManual campo, string prefixo)
    {
        sb.Append("| `").Append(prefixo).Append(campo.Nome).Append("` | ")
            .Append(campo.Tipo).Append(" | ")
            .Append(campo.Obrigatorio ? "sim" : "não").Append(" | ")
            .Append(campo.Valores is { Count: > 0 } valores ? string.Join(", ", valores.Select(v => $"`{v}`")) : "—").Append(" | ")
            .Append(Escapar(campo.Padrao ?? "—")).Append(" | ")
            .Append(Escapar(campo.Descricao)).Append(" |\n");
        foreach (var item in campo.Itens ?? [])
            Linha(sb, item, $"{prefixo}{campo.Nome}[].");
    }

    private static string Escapar(string texto) => texto.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    private static EntradaIndiceManual Entrada(IFinanceTool ferramenta) =>
        new(ferramenta.Name,
            ConteudoManual.Obter(ferramenta.Name)?.Resumo is { Length: > 0 } resumo ? resumo : PrimeiraFrase(ferramenta.Description),
            FerramentasSomenteLeitura.Contem(ferramenta.Name),
            FerramentasComLote.Contem(ferramenta.Name));

    private static string PrimeiraFrase(string texto)
    {
        var fim = texto.IndexOf(". ", StringComparison.Ordinal);
        return fim < 0 ? texto : texto[..(fim + 1)];
    }

    /// <summary>Markdown de um manual (para a ferramenta consultar_manual).</summary>
    public static string Markdown(IEnumerable<SecaoManual> secoes)
    {
        var sb = new StringBuilder();
        foreach (var secao in secoes)
            sb.Append("## ").Append(secao.Titulo).Append(" (secao: ").Append(secao.Chave).Append(")\n\n").Append(secao.Markdown).Append("\n\n");
        return sb.ToString().TrimEnd();
    }

    /// <summary>Markdown compacto do índice.</summary>
    public static string Markdown(IndiceManual indice)
    {
        var sb = new StringBuilder();
        sb.Append("# Manual do MCP — índice\n\n").Append(indice.Instrucoes).Append("\n\n");
        sb.Append("Visão geral (ferramenta 'visao_geral'), seções: ")
            .Append(string.Join(", ", indice.VisaoGeral.Select(s => s.Chave))).Append("\n");
        foreach (var grupo in indice.Grupos)
        {
            sb.Append("\n## ").Append(grupo.Titulo).Append('\n');
            foreach (var f in grupo.Ferramentas)
            {
                sb.Append("- ").Append(f.Ferramenta)
                    .Append(f.SomenteLeitura ? " [leitura]" : " [escrita]")
                    .Append(f.AceitaLote ? " [lote]" : string.Empty)
                    .Append(": ").Append(f.Resumo).Append('\n');
            }
        }

        return sb.ToString().TrimEnd();
    }
}
