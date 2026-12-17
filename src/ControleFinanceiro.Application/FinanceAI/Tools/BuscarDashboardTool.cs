using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Dashboard;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Dashboard;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Paridade tela x MCP: cada consulta chama o mesmo serviço do endpoint /dashboard/* que a tela usa,
/// com os mesmos filtros, e devolve a mesma resposta (em camelCase). Nenhuma consulta própria.
/// </summary>
public sealed class BuscarDashboardTool(
    DashboardAppService dashboardService,
    DashboardAnomaliasService anomaliasService,
    RelatoriosAppService relatorios,
    IClock clock) : IFinanceTool
{
    private const int MaximoDias = 365;

    public string Name => "buscar_dashboard";
    public string Description => "Consulta os mesmos dados das telas Dashboard e Relatórios (mesmos serviços e filtros): resumo (KPIs, vencidas, a vencer), fluxo_caixa (saldo inicial, movimentações, recorrências; visão caixa ou competência), anomalias (alertas de cobranças), contas_gerenciais_resumo/serie/lancamentos, responsaveis_resumo, central_previsao_resumo/itens (aba Previsões), comparativo_mensal, resultado_mes e resultado_mes_composicao (widget Receitas vs Despesas), dre, alertas_inteligentes e inadimplencia (aging), como as abas de Relatórios.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "consulta":          { "type": "string", "enum": ["anomalias", "resumo", "fluxo_caixa", "contas_gerenciais_resumo", "contas_gerenciais_serie", "contas_gerenciais_lancamentos", "responsaveis_resumo", "central_previsao_resumo", "central_previsao_itens", "comparativo_mensal", "resultado_mes", "resultado_mes_composicao", "dre", "alertas_inteligentes", "inadimplencia"], "description": "Tipo de consulta. dre/alertas_inteligentes/inadimplencia = abas DRE doméstica, Alertas inteligentes e Inadimplência (aging) dos Relatórios. resultado_mes = widget Receitas vs Despesas (regra única por vencimento); resultado_mes_composicao lista os lançamentos que o compõem" },
            "competencia":       { "type": "string", "description": "Mês de referência YYYY-MM, como o filtro de mês da tela (padrão: mês atual). Com competência a janela é o mês inteiro e 'dias'/'dataInicial' são ignorados (igual à API)" },
            "dataInicial":       { "type": "string", "description": "Data inicial YYYY-MM-DD para janela em dias (resumo, fluxo_caixa, contas_gerenciais_*, responsaveis_resumo, central_previsao_*). Só vale sem competência" },
            "dias":              { "type": "integer", "description": "Tamanho da janela em dias a partir de dataInicial/hoje (1-365). Só vale sem competência. No resumo são os dias projetados" },
            "contaBancariaIds":  { "type": "array", "items": { "type": "string" }, "description": "resumo e fluxo_caixa: IDs das contas bancárias (filtro 'Contas' do dashboard). Vazio = todas" },
            "visao":             { "type": "string", "enum": ["Caixa", "Economica"], "description": "fluxo_caixa: Caixa (por vencimento, padrão) ou Economica (competência, por emissão)" },
            "tipo":              { "type": "string", "description": "contas_gerenciais_*: Despesa ou Receita (resumo: vazio = ambos). resultado_mes_composicao: Receita ou Despesa (padrão Despesa)" },
            "responsavelId":     { "type": "string", "description": "contas_gerenciais_resumo, dre e inadimplencia: ID do responsável (filtro Responsável das abas)" },
            "contaGerencialId":  { "type": "string", "description": "ID da conta gerencial (GUID) para filtrar série ou lançamentos" },
            "origem":            { "type": "array", "items": { "type": "string", "enum": ["Recorrencia", "Parcela", "CompraRecorrenteImportada", "CompraPlanejada", "ContaFuturaGerada"] }, "description": "central_previsao_*: uma ou mais origens (vazio = todas)" },
            "status":            { "type": "array", "items": { "type": "string", "enum": ["Realizado", "Previsto", "Substituido"] }, "description": "central_previsao_*: um ou mais status (vazio = todos)" },
            "data":              { "type": "string", "description": "central_previsao_itens: só os itens deste dia (YYYY-MM-DD)" },
            "meses":             { "type": "integer", "description": "comparativo_mensal: quantidade de meses (2 a 12, padrão 6), igual à tela; fora disso é erro" },
            "tipoInadimplencia": { "type": "array", "items": { "type": "string", "enum": ["pagar", "receber"] }, "description": "inadimplencia: pagar e/ou receber (vazio = ambos)" },
            "busca":             { "type": "string", "description": "inadimplencia: texto, como a busca da aba" }
          },
          "required": ["consulta"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        try
        {
            var input = JsonNode.Parse(string.IsNullOrWhiteSpace(inputJson) ? "{}" : inputJson) as JsonObject ?? [];
            var consulta = Texto(input, "consulta");
            var competencia = Competencia(input);
            var dataInicial = Data(input, "dataInicial");
            var dias = Inteiro(input, "dias");
            if (dias is < 1 or > MaximoDias)
                throw new ArgumentException($"dias deve estar entre 1 e {MaximoDias}.");
            var tipo = Texto(input, "tipo");
            var contaGerencialId = Id(input, "contaGerencialId");

            object resposta = consulta switch
            {
                "anomalias" => await anomaliasService.ObterAsync(competencia ?? MesAtual(), cancellationToken),
                "resumo" => await dashboardService.ObterResumoAsync(new DashboardResumoQueryRequest
                {
                    MesReferencia = competencia,
                    DataReferencia = dataInicial,
                    DiasProjetados = dias ?? 15,
                    ContaBancariaIds = Ids(input, "contaBancariaIds")
                }, cancellationToken),
                "fluxo_caixa" => await FluxoCaixaAsync(input, competencia, dataInicial, dias, cancellationToken),
                "contas_gerenciais_resumo" => await dashboardService.ObterContasGerenciaisResumoAsync(new DashboardContaGerencialResumoQueryRequest
                {
                    MesReferencia = JanelaMes(competencia, dataInicial), DataInicial = dataInicial, Dias = dias ?? 30,
                    Tipo = tipo, ResponsavelId = Id(input, "responsavelId")
                }, cancellationToken),
                "contas_gerenciais_serie" => await dashboardService.ObterContasGerenciaisSerieAsync(new DashboardContaGerencialSerieQueryRequest
                {
                    MesReferencia = JanelaMes(competencia, dataInicial), DataInicial = dataInicial, Dias = dias ?? 30,
                    Tipo = tipo, ContaGerencialId = contaGerencialId
                }, cancellationToken),
                "contas_gerenciais_lancamentos" => await dashboardService.ObterContaGerencialLancamentosAsync(new DashboardContaGerencialLancamentosQueryRequest
                {
                    MesReferencia = JanelaMes(competencia, dataInicial), DataInicial = dataInicial, Dias = dias ?? 30,
                    Tipo = tipo, ContaGerencialId = contaGerencialId
                }, cancellationToken),
                "responsaveis_resumo" => await dashboardService.ObterResumoPorResponsavelAsync(new DashboardResponsavelQueryRequest
                {
                    MesReferencia = JanelaMes(competencia, dataInicial), DataInicial = dataInicial, Dias = dias ?? 30
                }, cancellationToken),
                "central_previsao_resumo" => await dashboardService.ObterCentralPrevisaoResumoAsync(new DashboardCentralPrevisaoQueryRequest
                {
                    MesReferencia = JanelaMes(competencia, dataInicial), DataInicial = dataInicial, Dias = dias ?? 30,
                    Origem = Origens(input), Status = Status(input)
                }, cancellationToken),
                "central_previsao_itens" => await dashboardService.ObterCentralPrevisaoItensAsync(new DashboardCentralPrevisaoItensQueryRequest
                {
                    MesReferencia = JanelaMes(competencia, dataInicial), DataInicial = dataInicial, Dias = dias ?? 30,
                    Data = Data(input, "data"), Origem = Origens(input), Status = Status(input)
                }, cancellationToken),
                "comparativo_mensal" => await dashboardService.ObterComparativoMensalAsync(new DashboardComparativoMensalQueryRequest
                {
                    Meses = Inteiro(input, "meses") ?? 6,
                    MesReferencia = competencia
                }, cancellationToken),
                "dre" => await relatorios.ObterDreAsync(new RelatorioDreQueryRequest
                {
                    MesReferencia = competencia, ResponsavelId = Id(input, "responsavelId")
                }, cancellationToken),
                "alertas_inteligentes" => await relatorios.ObterAlertasInteligentesAsync(
                    new RelatorioAlertasInteligentesQueryRequest { MesReferencia = competencia }, cancellationToken),
                "inadimplencia" => await relatorios.ObterInadimplenciaAsync(new RelatorioInadimplenciaQueryRequest
                {
                    MesReferencia = competencia, Tipo = Lista(input, "tipoInadimplencia"),
                    Search = Texto(input, "busca"), ResponsavelId = Id(input, "responsavelId")
                }, cancellationToken),
                "resultado_mes" => await ResultadoMesAsync(competencia, cancellationToken),
                "resultado_mes_composicao" => await ResultadoMesComposicaoAsync(competencia, tipo, cancellationToken),
                _ => throw new ArgumentException("Consulta inválida. Use: anomalias, resumo, fluxo_caixa, contas_gerenciais_resumo, contas_gerenciais_serie, contas_gerenciais_lancamentos, responsaveis_resumo, central_previsao_resumo, central_previsao_itens, comparativo_mensal, resultado_mes, resultado_mes_composicao, dre, alertas_inteligentes ou inadimplencia.")
            };
            return AgenteJson.Serializar(resposta);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException or JsonException
                                   or Common.Exceptions.ApplicationValidationException)
        {
            var detalhes = ex is Common.Exceptions.ApplicationValidationException v && v.Errors.Count > 0
                ? string.Join(" ", v.Errors.SelectMany(e => e.Value))
                : ex.Message.Split(" (Parameter")[0];
            return JsonSerializer.Serialize(new { erro = detalhes });
        }
    }

    private async Task<object> FluxoCaixaAsync(JsonObject input, string? competencia, DateOnly? dataInicial, int? dias, CancellationToken ct)
    {
        var visaoTexto = Texto(input, "visao");
        var visao = DashboardFluxoCaixaVisao.Caixa;
        if (visaoTexto is not null && (int.TryParse(visaoTexto, out _) || !Enum.TryParse(visaoTexto, true, out visao) || !Enum.IsDefined(visao)))
            throw new ArgumentException("visao inválida. Use Caixa ou Economica.");

        var fluxo = await dashboardService.ObterFluxoCaixaAsync(new DashboardFluxoCaixaQueryRequest
        {
            MesReferencia = JanelaMes(competencia, dataInicial),
            DataInicial = dataInicial,
            Dias = dias ?? 15,
            Visao = visao,
            ContaBancariaIds = Ids(input, "contaBancariaIds")
        }, ct);

        // Mesma resposta do endpoint /dashboard/fluxo-caixa, com os totais da própria lista de dias.
        return new
        {
            fluxo.Visao,
            fluxo.DataInicial,
            fluxo.Dias,
            fluxo.RiscoSaldoNegativo,
            saldoInicial = fluxo.Itens.FirstOrDefault()?.SaldoInicial ?? 0m,
            totalEntradas = fluxo.Itens.Sum(i => i.EntradasPrevistas),
            totalSaidas = fluxo.Itens.Sum(i => i.SaidasPrevistas),
            saldoFinalPrevisto = fluxo.Itens.LastOrDefault()?.SaldoFinalPrevisto ?? 0m,
            fluxo.Itens
        };
    }

    private async Task<object> ResultadoMesAsync(string? competencia, CancellationToken ct)
    {
        var mes = DateOnly.ParseExact(competencia ?? MesAtual(), "yyyy-MM");
        return await dashboardService.ObterResultadoMesAsync(mes.Year, mes.Month, ct);
    }

    private async Task<object> ResultadoMesComposicaoAsync(string? competencia, string? tipo, CancellationToken ct)
    {
        var mes = DateOnly.ParseExact(competencia ?? MesAtual(), "yyyy-MM");
        var chave = string.Equals(tipo, "Receita", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(tipo, "receitas", StringComparison.OrdinalIgnoreCase) ? "receitas" : "despesas";
        return await dashboardService.ObterResultadoMesComposicaoAsync(mes.Year, mes.Month, chave, ct);
    }

    // Sem competência e sem dataInicial, a tela usa o mês de referência (atual).
    private string? JanelaMes(string? competencia, DateOnly? dataInicial) =>
        competencia ?? (dataInicial is null ? MesAtual() : null);

    private string MesAtual() => DataReferencia.Hoje(clock).ToString("yyyy-MM");

    private static string? Competencia(JsonObject input)
    {
        var texto = Texto(input, "competencia");
        if (texto is null) return null;
        if (!DateOnly.TryParseExact(texto, "yyyy-MM", out var mes) || mes.Year is < 2 or > 9998)
            throw new ArgumentException("competencia inválida. Use YYYY-MM (ex: 2026-12).");
        return texto;
    }

    private static string? Texto(JsonObject input, string campo) =>
        input[campo] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    private static int? Inteiro(JsonObject input, string campo)
    {
        if (input[campo] is not JsonValue v) return null;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<string>(out var s) && int.TryParse(s, out i)) return i;
        throw new ArgumentException($"{campo} deve ser um número inteiro.");
    }

    private static DateOnly? Data(JsonObject input, string campo)
    {
        var texto = Texto(input, campo);
        if (texto is null) return null;
        return DateOnly.TryParseExact(texto, "yyyy-MM-dd", out var d)
            ? d
            : throw new ArgumentException($"{campo} inválida. Use YYYY-MM-DD.");
    }

    private static Guid? Id(JsonObject input, string campo)
    {
        var texto = Texto(input, campo);
        if (texto is null) return null;
        return Guid.TryParse(texto, out var id) ? id : throw new ArgumentException($"{campo} deve ser um ID (GUID).");
    }

    private static IReadOnlyCollection<string> Lista(JsonObject input, string campo) => input[campo] switch
    {
        JsonArray arr => arr.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToJsonString() ?? string.Empty).ToList(),
        JsonValue v when v.TryGetValue<string>(out var s) => [s],
        null => [],
        _ => throw new ArgumentException($"{campo} deve ser uma lista.")
    };

    private static IReadOnlyCollection<Guid>? Ids(JsonObject input, string campo)
    {
        var ids = Lista(input, campo)
            .Select(s => Guid.TryParse(s, out var id) ? id : throw new ArgumentException($"{campo}: '{s}' não é um ID (GUID)."))
            .Distinct().ToArray();
        return ids.Length == 0 ? null : ids;
    }

    private static IReadOnlyCollection<DashboardCentralPrevisaoOrigem> Origens(JsonObject input) =>
        CentralPrevisaoFiltros.Parse<DashboardCentralPrevisaoOrigem>(Lista(input, "origem"), "origem");

    private static IReadOnlyCollection<DashboardCentralPrevisaoStatus> Status(JsonObject input) =>
        CentralPrevisaoFiltros.Parse<DashboardCentralPrevisaoStatus>(Lista(input, "status"), "status");
}
