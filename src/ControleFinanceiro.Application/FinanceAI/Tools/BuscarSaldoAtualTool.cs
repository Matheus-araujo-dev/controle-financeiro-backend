using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class BuscarSaldoAtualTool(IAppDbContext db, IClock clock) : IFinanceTool
{
    public string Name => "buscar_saldo_atual";
    public string Description => "Retorna o saldo atual de cada conta bancária da família. Use para qualquer pergunta sobre saldo, quanto tem na conta, ou saldo de uma conta específica (ex: 'saldo do picpay', 'quanto tenho no nubank', 'meu saldo'). Pode filtrar por contaBancariaId.";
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

        var saldos = await SaldoContasBancarias.PorContaAsync(db, hoje, cancellationToken);
        if (contaBancariaId.HasValue)
            saldos = saldos.Where(c => c.Id == contaBancariaId.Value).ToList();

        var resultado = saldos
            .Select(c => new { id = c.Id, nome = c.Nome, saldoAtual = c.Saldo })
            .ToList();

        return JsonSerializer.Serialize(new
        {
            data = hoje.ToString("dd/MM/yyyy"),
            contas = resultado,
            totalGeral = resultado.Sum(r => r.saldoAtual)
        });
    }
}
