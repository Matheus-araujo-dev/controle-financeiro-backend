using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Domain.Financeiro;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Filtros ricos + paginação das buscas de lançamentos (paridade com os filtros da tela de
/// Movimentações). Sem teto arbitrário de 50: <c>limite</c> é o tamanho da página (até o
/// teto de listagem da própria tela, 1000) e <c>pagina</c> navega — a resposta traz total
/// de registros/páginas para enumerar o mês inteiro.
/// </summary>
internal sealed record FiltrosLancamentos(
    DateOnly VencimentoDe,
    DateOnly VencimentoAte,
    string PeriodoDescricao,
    IReadOnlyList<Guid> StatusIds,
    bool IncluirCanceladas,
    Guid? PessoaId,
    string? PessoaNome,
    string? ResponsavelNome,
    string? FormaPagamentoNome,
    string? CategoriaNome,
    string? CartaoNome,
    string? Busca,
    string? Descricao,
    string? NumeroDocumento,
    DateOnly? EmissaoDe,
    DateOnly? EmissaoAte,
    decimal? ValorMinimo,
    decimal? ValorMaximo,
    bool? Recorrente,
    int Pagina,
    int Limite)
{
    public int TotalPaginas(int total) => total == 0 ? 0 : (int)Math.Ceiling(total / (double)Limite);
}

internal static class LeituraLancamentosAgente
{
    internal const int LimiteMaximoPagina = 1000;

    public static FiltrosLancamentos Ler(ArgumentosFerramenta args, string inputJson, DateOnly hoje, bool ehPagar)
    {
        var (mes, ano) = args.MesAno(hoje);
        var vencimentoDe = args.Data("vencimentoDe") ?? args.Data("dataVencimentoInicial");
        var vencimentoAte = args.Data("vencimentoAte") ?? args.Data("dataVencimentoFinal");
        DateOnly de, ate;
        string periodo;
        if (vencimentoDe is not null || vencimentoAte is not null)
        {
            de = vencimentoDe ?? DateOnly.MinValue;
            ate = vencimentoAte ?? DateOnly.MaxValue;
            periodo = $"{(vencimentoDe?.ToString("dd/MM/yyyy") ?? "…")} a {(vencimentoAte?.ToString("dd/MM/yyyy") ?? "…")}";
        }
        else
        {
            de = new DateOnly(ano, mes, 1);
            ate = de.AddMonths(1).AddDays(-1);
            periodo = $"{mes:D2}/{ano}";
        }
        if (ate < de)
            throw ValidationExceptionFactory.Create("vencimentoAte", "vencimentoAte deve ser maior ou igual a vencimentoDe.");

        var statusIds = new List<Guid>();
        var incluirCanceladas = false;
        void AdicionarStatus(string? texto)
        {
            if (string.IsNullOrWhiteSpace(texto)) return;
            var id = MapStatus(texto);
            if (id is null)
                throw ValidationExceptionFactory.Create("status",
                    $"'{texto}' não é um status válido. Use: pendente, vencida, parcial, liquidada, em_fatura, futuro, cancelada.");
            if (id == StatusConta.CanceladaId) incluirCanceladas = true;
            if (!statusIds.Contains(id.Value)) statusIds.Add(id.Value);
        }
        AdicionarStatus(args.Texto("status"));
        if (JsonNode.Parse(inputJson)?["statuses"] is JsonArray lista)
            foreach (var item in lista)
                AdicionarStatus(item is JsonValue v && v.TryGetValue<string>(out var s) ? s : null);

        var pagina = args.Inteiro("pagina", 1) ?? 1;
        var limite = Math.Min(args.Inteiro("limite", 1) ?? 30, LimiteMaximoPagina);

        return new FiltrosLancamentos(
            de, ate, periodo, statusIds, incluirCanceladas,
            args.Id("pessoaId"),
            args.Texto("pessoaNome") ?? args.Texto(ehPagar ? "recebedorNome" : "pagadorNome"),
            args.Texto("responsavelNome") ?? args.Texto(ehPagar ? "pagadorNome" : "recebedorNome"),
            args.Texto("formaPagamentoNome"),
            args.Texto("categoriaNome") ?? args.Texto("contaGerencialNome"),
            ehPagar ? args.Texto("cartaoNome") : null,
            args.Texto("busca"),
            args.Texto("descricao"),
            args.Texto("numeroDocumento"),
            args.Data("emissaoDe"),
            args.Data("emissaoAte"),
            args.Decimal("valorMinimo"),
            args.Decimal("valorMaximo"),
            args.Booleano("recorrente") ?? args.Booleano("ehRecorrente"),
            pagina, limite);
    }

    private static Guid? MapStatus(string status) => status.Trim().ToLowerInvariant().Replace(' ', '_') switch
    {
        "pendente" => StatusConta.PendenteId,
        "liquidada" or "paga" or "recebida" => StatusConta.LiquidadaId,
        "vencida" => StatusConta.VencidaId,
        "em_fatura" => StatusConta.EmFaturaId,
        "futuro" => StatusConta.FuturoId,
        "parcial" => StatusConta.ParcialId,
        "cancelada" => StatusConta.CanceladaId,
        _ => null
    };

    internal const string SchemaFiltros = """
        "busca": { "type": "string", "description": "Busca parcial em descrição, pessoa e número do documento" },
        "descricao": { "type": "string", "description": "Filtro parcial pela descrição" },
        "numeroDocumento": { "type": "string", "description": "Filtro parcial pelo número do documento" },
        "pessoaNome": { "type": "string", "description": "Filtro parcial pelo nome da contraparte" },
        "responsavelNome": { "type": "string", "description": "Filtro parcial pelo nome do responsável" },
        "formaPagamentoNome": { "type": "string", "description": "Filtro parcial pela forma de pagamento" },
        "categoriaNome": { "type": "string", "description": "Filtro parcial pela categoria (rateio)" },
        "statuses": { "type": "array", "items": { "type": "string" }, "description": "Vários status de uma vez (pendente, vencida, parcial, liquidada, em_fatura, futuro, cancelada)" },
        "vencimentoDe": { "type": "string", "description": "Vencimento a partir de (DD/MM/YYYY ou YYYY-MM-DD); com vencimentoAte, substitui mes/ano" },
        "vencimentoAte": { "type": "string", "description": "Vencimento até (DD/MM/YYYY ou YYYY-MM-DD)" },
        "emissaoDe": { "type": "string", "description": "Emissão a partir de" },
        "emissaoAte": { "type": "string", "description": "Emissão até" },
        "valorMinimo": { "type": "number", "description": "Valor líquido mínimo" },
        "valorMaximo": { "type": "number", "description": "Valor líquido máximo" },
        "recorrente": { "type": "boolean", "description": "true = só recorrentes; false = só não recorrentes" },
        "pagina": { "type": "integer", "description": "Página (a partir de 1, padrão 1)" },
        "limite": { "type": "integer", "description": "Registros por página (1-1000, padrão 30); pagine com 'pagina' para enumerar tudo" }
        """;
}
