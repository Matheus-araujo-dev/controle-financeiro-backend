using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.Financeiro.Investimentos;
using ControleFinanceiro.Contracts.Financeiro.Investimentos;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>Mesma listagem da tela Investimentos e do card do Dashboard (GET /investimentos): <see cref="InvestimentoAppService.ListarAsync"/>.</summary>
public sealed class BuscarInvestimentosTool(InvestimentoAppService investimentos, IClock clock) : IFinanceTool
{
    public string Name => "buscar_investimentos";
    public string Description => "Lista os investimentos com os mesmos filtros da tela Investimentos: busca, tipo, encerrado (padrão false, igual ao dashboard) e conta bancária vinculada.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "encerrado":    { "type": "boolean", "description": "false = ativos (padrão, igual ao dashboard); true = só encerrados" },
            "incluirEncerrados": { "type": "boolean", "description": "Se true, lista ativos e encerrados (tela sem filtro)" },
            "apenasAtivos": { "type": "boolean", "description": "Compatibilidade: true = encerrado false; false = todos" },
            "tipo":         { "type": "string", "enum": ["renda_fixa","renda_variavel","fundo_imobiliario","criptomoeda","outro"], "description": "Filtrar por tipo (opcional)" },
            "busca":        { "type": "string", "description": "Texto no nome/emissor, como a busca da tela" },
            "contaBancariaVinculadaId": { "type": "string", "description": "ID da conta bancária vinculada" }
          }
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        bool? encerrado = args.Booleano("incluirEncerrados") == true || args.Booleano("apenasAtivos") == false
            ? null
            : args.Booleano("encerrado") ?? false;
        var tipoTexto = args.Texto("tipo");
        TipoInvestimento? tipo = tipoTexto switch
        {
            null => null,
            "renda_fixa" => TipoInvestimento.RendaFixa,
            "renda_variavel" => TipoInvestimento.RendaVariavel,
            "fundo_imobiliario" => TipoInvestimento.FundoImobiliario,
            "criptomoeda" => TipoInvestimento.Criptomoeda,
            "outro" => TipoInvestimento.Outro,
            _ => throw new ArgumentException("tipo inválido. Use renda_fixa, renda_variavel, fundo_imobiliario, criptomoeda ou outro.")
        };

        var itens = new List<InvestimentoResumoResponse>();
        for (var page = 1; ; page++)
        {
            var r = await investimentos.ListarAsync(new InvestimentoListQuery(page, 100, args.Texto("busca"), tipo, encerrado,
                args.Id("contaBancariaVinculadaId")), cancellationToken);
            itens.AddRange(r.Items);
            if (page >= r.TotalPages) break;
        }

        return AgenteJson.Serializar(new
        {
            total = itens.Count,
            totalInvestido = itens.Sum(i => i.ValorInvestido),
            totalAtual = itens.Sum(i => i.ValorAtual),
            rendimentoTotal = itens.Sum(i => i.Rendimento),
            investimentos = itens.Select(i => new
            {
                id = i.Id,
                nome = i.Nome,
                emissor = i.Emissor,
                tipo = i.TipoLabel,
                liquidez = i.LiquidezLabel,
                valorInvestido = i.ValorInvestido,
                valorAtual = i.ValorAtual,
                rendimento = i.Rendimento,
                rendimentoPercent = decimal.Round(i.RendimentoPercent, 2),
                dataAplicacao = i.DataAplicacao.ToString("dd/MM/yyyy"),
                dataVencimento = i.DataVencimento?.ToString("dd/MM/yyyy"),
                taxaAnual = i.TaxaAnual,
                contaBancariaVinculadaId = i.ContaBancariaVinculadaId,
                contaBancaria = i.ContaBancariaNome,
                encerrado = i.Encerrado
            })
        });
    }
}
