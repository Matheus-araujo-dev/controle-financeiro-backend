using ControleFinanceiro.Application.Cadastros.ContasBancarias;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Cadastros.ContasBancarias;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>Saldo atual por conta: o mesmo valor da tela Contas bancárias e do bloco "Saldo por conta" (<see cref="ContaBancariaAppService.ListarAsync"/>).</summary>
public sealed class BuscarSaldoAtualTool(ContaBancariaAppService contas, IClock clock) : IFinanceTool
{
    public string Name => "buscar_saldo_atual";
    public string Description => "Retorna o saldo atual de cada conta bancária ativa, igual à tela Contas bancárias e ao bloco Saldo por conta do dashboard. Use para qualquer pergunta sobre saldo (ex: 'saldo do picpay', 'quanto tenho no nubank', 'meu saldo'). Pode filtrar por contaBancariaId.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "contaBancariaId": { "type": "string", "description": "ID da conta bancária (opcional). Se omitido, retorna todas." }
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var hoje = DataReferencia.Hoje(clock);
        var contaBancariaId = ArgumentosFerramenta.De(inputJson, hoje).Id("contaBancariaId");

        var lista = await contas.ListarAsync(new ContaBancariaListQueryRequest { Ativo = true, Page = 1, PageSize = 1000 }, cancellationToken);
        var resultado = lista.Items
            .Where(c => !contaBancariaId.HasValue || c.Id == contaBancariaId.Value)
            .OrderBy(c => c.Nome)
            .Select(c => new { id = c.Id, nome = c.Nome, saldoAtual = c.SaldoAtual })
            .ToList();

        return AgenteJson.Serializar(new
        {
            data = hoje.ToString("dd/MM/yyyy"),
            contas = resultado,
            totalGeral = resultado.Sum(r => r.saldoAtual)
        });
    }
}
