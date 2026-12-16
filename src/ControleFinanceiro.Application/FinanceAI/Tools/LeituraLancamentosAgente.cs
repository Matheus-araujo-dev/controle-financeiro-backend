using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;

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
    IReadOnlyList<string> StatusCodigos,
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
    bool? Parcelado,
    IReadOnlyCollection<Guid>? PessoaIds,
    IReadOnlyCollection<Guid>? ResponsavelIds,
    IReadOnlyCollection<Guid>? FormaPagamentoIds,
    string? OrdenarPor,
    SortDirection Direcao,
    int Pagina,
    int Limite)
{
    public int TotalPaginas(int total) => total == 0 ? 0 : (int)Math.Ceiling(total / (double)Limite);

    /// <summary>
    /// Sem status informado: Pendente+Vencida, o mesmo padrão da tela (e a mesma regra de status efetivo
    /// do <c>ContaPagarQueryService</c>: pendente com vencimento passado conta como Vencida).
    /// </summary>
    public IReadOnlyCollection<string> StatusEfetivos => StatusCodigos.Count > 0
        ? StatusCodigos
        : ["PENDENTE", "VENCIDA"];

    public ContaPagarListQueryRequest ParaContasPagar() => new()
    {
        Page = Pagina,
        PageSize = Limite,
        SortBy = OrdenarPor ?? "dataVencimento",
        SortDirection = Direcao,
        FormaPagamentoIds = FormaPagamentoIds,
        Search = Busca,
        Descricao = Descricao,
        NumeroDocumento = NumeroDocumento,
        RecebedorId = PessoaId,
        RecebedorIds = PessoaIds,
        PagadorIds = ResponsavelIds,
        RecebedorNome = PessoaNome,
        PagadorNome = ResponsavelNome,
        FormaPagamentoNome = FormaPagamentoNome,
        CartaoNome = CartaoNome,
        ContaGerencialNome = CategoriaNome,
        StatusCodigos = StatusEfetivos,
        DataVencimentoInicial = VencimentoDe == DateOnly.MinValue ? null : VencimentoDe,
        DataVencimentoFinal = VencimentoAte == DateOnly.MaxValue ? null : VencimentoAte,
        DataEmissaoInicial = EmissaoDe,
        DataEmissaoFinal = EmissaoAte,
        ValorMinimo = ValorMinimo,
        ValorMaximo = ValorMaximo,
        EhRecorrente = Recorrente,
        EhParcelado = Parcelado
    };

    public ContaReceberListQueryRequest ParaContasReceber() => new()
    {
        Page = Pagina,
        PageSize = Limite,
        SortBy = OrdenarPor ?? "dataVencimento",
        SortDirection = Direcao,
        FormaPagamentoIds = FormaPagamentoIds,
        Search = Busca,
        Descricao = Descricao,
        NumeroDocumento = NumeroDocumento,
        PagadorId = PessoaId,
        PagadorIds = PessoaIds,
        RecebedorIds = ResponsavelIds,
        PagadorNome = PessoaNome,
        RecebedorNome = ResponsavelNome,
        FormaPagamentoNome = FormaPagamentoNome,
        ContaGerencialNome = CategoriaNome,
        StatusCodigos = StatusEfetivos,
        DataVencimentoInicial = VencimentoDe == DateOnly.MinValue ? null : VencimentoDe,
        DataVencimentoFinal = VencimentoAte == DateOnly.MaxValue ? null : VencimentoAte,
        DataEmissaoInicial = EmissaoDe,
        DataEmissaoFinal = EmissaoAte,
        ValorMinimo = ValorMinimo,
        ValorMaximo = ValorMaximo,
        EhRecorrente = Recorrente,
        EhParcelado = Parcelado
    };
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
        else if (args.Informado("mes") || args.Informado("ano"))
        {
            de = new DateOnly(ano, mes, 1);
            ate = de.AddMonths(1).AddDays(-1);
            periodo = $"{mes:D2}/{ano}";
        }
        else
        {
            // Padrão da tela: sem período (todos os vencimentos), só Pendente+Vencida.
            de = DateOnly.MinValue;
            ate = DateOnly.MaxValue;
            periodo = "todos os vencimentos";
        }
        if (ate < de)
            throw ValidationExceptionFactory.Create("vencimentoAte", "vencimentoAte deve ser maior ou igual a vencimentoDe.");

        var statusCodigos = new List<string>();
        void AdicionarStatus(string? texto)
        {
            if (string.IsNullOrWhiteSpace(texto)) return;
            var codigo = MapStatus(texto)
                ?? throw ValidationExceptionFactory.Create("status",
                    $"'{texto}' não é um status válido. Use: pendente, vencida, parcial, liquidada, em_fatura, futuro, cancelada.");
            if (!statusCodigos.Contains(codigo)) statusCodigos.Add(codigo);
        }
        AdicionarStatus(args.Texto("status"));
        if (JsonNode.Parse(inputJson)?["statuses"] is JsonArray lista)
            foreach (var item in lista)
                AdicionarStatus(item is JsonValue v && v.TryGetValue<string>(out var s) ? s : null);

        var pagina = args.Inteiro("pagina", 1) ?? 1;
        var limite = Math.Min(args.Inteiro("limite", 1) ?? 30, LimiteMaximoPagina);

        return new FiltrosLancamentos(
            de, ate, periodo, statusCodigos,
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
            args.Booleano("parcelado") ?? args.Booleano("ehParcelado"),
            Ids(args, "pessoaIds"),
            Ids(args, "responsavelIds"),
            Ids(args, "formaPagamentoIds"),
            args.Texto("ordenarPor"),
            string.Equals(args.Texto("direcao"), "desc", StringComparison.OrdinalIgnoreCase) ? SortDirection.Desc : SortDirection.Asc,
            pagina, limite);
    }

    private static IReadOnlyCollection<Guid>? Ids(ArgumentosFerramenta args, string campo)
    {
        if (args.Lista(campo) is not { Count: > 0 } lista) return null;
        return lista.Select(item =>
        {
            var texto = item?.GetValue<string>();
            return Guid.TryParse(texto, out var id)
                ? id
                : throw ValidationExceptionFactory.Create(campo, $"'{texto}' não é um ID válido.");
        }).Distinct().ToArray();
    }

    private static string? MapStatus(string status) => status.Trim().ToLowerInvariant().Replace(' ', '_') switch
    {
        "pendente" => "PENDENTE",
        "liquidada" or "paga" or "recebida" => "LIQUIDADA",
        "vencida" => "VENCIDA",
        "em_fatura" => "EM_FATURA",
        "futuro" => "FUTURO",
        "parcial" => "PARCIAL",
        "cancelada" => "CANCELADA",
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
        "vencimentoDe": { "type": "string", "description": "Vencimento a partir de (DD/MM/YYYY ou YYYY-MM-DD); substitui mes/ano. Sem período nenhum, lista todos os vencimentos (padrão da tela)" },
        "vencimentoAte": { "type": "string", "description": "Vencimento até (DD/MM/YYYY ou YYYY-MM-DD)" },
        "emissaoDe": { "type": "string", "description": "Emissão a partir de" },
        "emissaoAte": { "type": "string", "description": "Emissão até" },
        "valorMinimo": { "type": "number", "description": "Valor líquido mínimo" },
        "valorMaximo": { "type": "number", "description": "Valor líquido máximo" },
        "recorrente": { "type": "boolean", "description": "true = só recorrentes; false = só não recorrentes" },
        "parcelado": { "type": "boolean", "description": "true = só parceladas; false = só à vista" },
        "pessoaIds": { "type": "array", "items": { "type": "string" }, "description": "Várias contrapartes (filtro Pessoa da tela)" },
        "responsavelIds": { "type": "array", "items": { "type": "string" }, "description": "Vários membros responsáveis (filtro Membro da tela)" },
        "formaPagamentoIds": { "type": "array", "items": { "type": "string" }, "description": "Várias formas de pagamento" },
        "ordenarPor": { "type": "string", "enum": ["dataVencimento", "descricao", "recebedorNome", "formaPagamentoNome", "statusCodigo", "valorLiquido"], "description": "Ordenação, como as colunas da tela (padrão dataVencimento)" },
        "direcao": { "type": "string", "enum": ["asc", "desc"], "description": "Direção (padrão asc)" },
        "pagina": { "type": "integer", "description": "Página (a partir de 1, padrão 1)" },
        "limite": { "type": "integer", "description": "Registros por página (1-1000, padrão 30); pagine com 'pagina' para enumerar tudo" }
        """;
}
