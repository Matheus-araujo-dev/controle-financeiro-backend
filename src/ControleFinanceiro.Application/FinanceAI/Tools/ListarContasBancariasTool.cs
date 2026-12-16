using System.Text.Json;
using ControleFinanceiro.Application.Cadastros.ContasBancarias;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Cadastros.ContasBancarias;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Mesma listagem da tela Contas bancárias (ContaBancariaAppService, GET /contas-bancarias): mesmos
/// filtros, campos e resumo. A ferramenta só traduz os argumentos e devolve o resultado do serviço.
/// </summary>
public sealed class ListarContasBancariasTool(ContaBancariaAppService contasBancarias, IClock clock) : IFinanceTool
{
    public string Name => "listar_contas_bancarias";
    public string Description => "Contas bancárias com os mesmos filtros, campos e resumo da tela (banco, agência, número, tipo, saldo inicial e data, limite compartilhado dos cartões, ícone, cor, responsável — a pessoa que responde pelas transferências da conta no extrato). Para saldo atual use buscar_saldo_atual.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "apenasAtivas": { "type": "boolean", "description": "true (padrão) = só ativas; false = ativas e inativas" },
            "ativo":        { "type": "boolean", "description": "Filtro Status da tela: true = ativas, false = só inativas (tem precedência sobre apenasAtivas)" },
            "busca":        { "type": "string", "description": "Busca em nome, banco e número da conta (sem diferenciar maiúsculas)" },
            "banco":        { "type": "string" },
            "agencia":      { "type": "string" },
            "numeroConta":  { "type": "string" },
            "tiposConta":   { "type": "array", "items": { "type": "string" }, "description": "Corrente, Poupanca, Investimento..." },
            "pagina":       { "type": "integer" },
            "limite":       { "type": "integer", "description": "1-1000, padrão 1000" }
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        var ativo = args.Booleano("ativo") ?? ((args.Booleano("apenasAtivas") ?? true) ? true : null);
        var tipos = args.Lista("tiposConta")?.Select(x => x?.GetValue<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToList();

        var r = await contasBancarias.ListarAsync(new ContaBancariaListQueryRequest
        {
            Page = args.Inteiro("pagina", 1) ?? 1,
            PageSize = Math.Min(args.Inteiro("limite", 1) ?? PageRequest.MaxPageSize, PageRequest.MaxPageSize),
            SortBy = "nome",
            Search = args.Texto("busca"),
            Banco = args.Texto("banco"),
            Agencia = args.Texto("agencia"),
            NumeroConta = args.Texto("numeroConta"),
            Ativo = ativo,
            TiposConta = tipos is { Count: > 0 } ? tipos : null
        }, cancellationToken);

        return JsonSerializer.Serialize(new
        {
            total = r.TotalItems,
            pagina = r.Page,
            totalPaginas = r.TotalPages,
            resumo = r.Summary,
            contas = r.Items
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }
}
