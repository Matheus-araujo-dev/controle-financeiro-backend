using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class ListarPessoasTool(IAppDbContext db) : IFinanceTool
{
    public string Name => "listar_pessoas";
    public string Description => "Busca pessoas cadastradas (membros, fornecedores e clientes), com filtro por nome, mostrando o cadastro completo como na tela: documento, e-mail, telefone, papéis (pagador/recebedor), categorias padrão e chaves Pix. Nas ferramentas de lançamento basta informar o nome; use esta para ver ou conferir o cadastro de uma pessoa.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "nome": { "type": "string", "description": "Filtro parcial por nome (opcional)." }
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var filtroNome = System.Text.Json.Nodes.JsonNode.Parse(inputJson)?["nome"]?.GetValue<string>();

        var query = db.Pessoas.AsNoTracking().Include(p => p.ChavesPix).Where(p => p.Ativo);

        if (!string.IsNullOrWhiteSpace(filtroNome))
            query = query.Where(p => p.Nome.Contains(filtroNome));

        // Materializa com as chaves e projeta em memória: enum.ToString() dentro de
        // projeção aninhada não traduz no PostgreSQL.
        var cadastradas = await query.OrderBy(p => p.Nome).ToListAsync(cancellationToken);
        var pessoas = cadastradas.Select(p => new
        {
            id = p.Id,
            nome = p.Nome,
            tipo = p.TipoPessoa.ToString(),
            cpfCnpj = p.CpfCnpj,
            email = p.Email,
            telefone = p.Telefone,
            observacao = p.Observacao,
            ehPagador = p.EhPagador,
            ehRecebedor = p.EhRecebedor,
            contaGerencialDespesaId = p.ContaGerencialDespesaId,
            contaGerencialReceitaId = p.ContaGerencialReceitaId,
            chavesPix = p.ChavesPix.Select(c => new { tipo = c.Tipo.ToString(), chave = c.Chave }).ToArray()
        }).ToArray();

        return JsonSerializer.Serialize(new { total = pessoas.Length, pessoas });
    }
}
