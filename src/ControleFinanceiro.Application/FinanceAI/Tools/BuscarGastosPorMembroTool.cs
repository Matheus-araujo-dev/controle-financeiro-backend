using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.Financeiro.Participantes;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class BuscarGastosPorMembroTool(IAppDbContext db, IClock clock) : IFinanceTool
{
    public string Name => "buscar_gastos_por_membro";
    public string Description => "Retorna gastos de um membro em um período. Administrador pode consultar qualquer pessoa; Membro deve informar o próprio membroId.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "mes": { "type": "integer", "description": "Mês (1-12); padrão: mês atual" },
            "ano": { "type": "integer", "description": "Ano (ex: 2026); padrão: ano atual" },
            "membroId": { "type": "string", "description": "ID da pessoa (opcional). Se omitido, retorna todos (apenas Administrador)." }
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        var (mes, ano) = args.MesAno(DataReferencia.Hoje(clock));
        Guid? membroId = args.Id("membroId");

        // Membro deve informar membroId (próprio) — não pode listar todos
        if (context.Papel != PapelFamilia.Administrador && !membroId.HasValue)
            return JsonSerializer.Serialize(new { erro = "Informe o membroId para consultar seus gastos." });

        var inicio = new DateOnly(ano, mes, 1);
        var fim = inicio.AddMonths(1).AddDays(-1);

        // Conta única dividida: cada membro entra com a sua cota, não o total no principal.
        var contas = db.ContasPagar.AsNoTracking()
            .Where(cp => cp.DataVencimento >= inicio && cp.DataVencimento <= fim && cp.StatusContaId != StatusConta.CanceladaId);
        var linhas = CotasPorPessoa.PorPagador(db, contas);
        if (membroId.HasValue)
            linhas = linhas.Where(l => l.PessoaId == membroId.Value);

        var porMembro = await linhas
            .GroupBy(l => l.PessoaId)
            .Select(g => new { PessoaId = g.Key, Total = g.Sum(l => l.Valor), Quantidade = g.Count() })
            .ToListAsync(cancellationToken);
        var ids = porMembro.Where(g => g.PessoaId.HasValue).Select(g => g.PessoaId!.Value).ToList();
        var nomes = await db.Pessoas.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Nome, cancellationToken);
        var gastos = porMembro
            .Select(g => new
            {
                membroId = g.PessoaId,
                nome = g.PessoaId is { } id && nomes.TryGetValue(id, out var nome) ? nome : "Sem membro",
                total = g.Total,
                quantidadeLancamentos = g.Quantidade
            })
            .OrderByDescending(g => g.total)
            .ToList();

        return JsonSerializer.Serialize(new
        {
            periodo = $"{mes:D2}/{ano}",
            totalGeral = gastos.Sum(g => g.total),
            responsaveis = gastos
        });
    }
}
