using System.Text.Json;
using ControleFinanceiro.Application.Cadastros.Pessoas;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Lista pessoas pelos mesmos filtros da tela de Pessoas (PessoaAppService),
/// mostrando o cadastro completo: documento, e-mail, telefone, observação,
/// papéis (pagador/recebedor), categorias padrão e chaves Pix.
/// </summary>
public sealed class ListarPessoasTool(PessoaAppService pessoas, IAppDbContext db, IClock clock) : IFinanceTool
{
    public string Name => "listar_pessoas";
    public string Description => "Busca pessoas cadastradas (membros, fornecedores e clientes) com os filtros da tela: nome/busca, tipo (fisica/juridica), ativo, pagador/recebedor, documento, e-mail e telefone, com paginação, mostrando o cadastro completo como na tela: documento, e-mail, telefone, observação, papéis (pagador/recebedor), categorias padrão e chaves Pix. Nas ferramentas de lançamento basta informar o nome; use esta para ver ou conferir o cadastro de uma pessoa.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "nome": { "type": "string", "description": "Filtro parcial por nome (opcional)." },
            "busca": { "type": "string", "description": "Busca parcial em nome, documento e e-mail." },
            "tipo": { "type": "string", "enum": ["fisica", "juridica"], "description": "Tipo de pessoa." },
            "ativo": { "type": "boolean", "description": "true = só ativas (padrão), false = só inativas." },
            "incluirInativos": { "type": "boolean", "description": "true = ativas e inativas." },
            "ehPagador": { "type": "boolean", "description": "Filtrar por papel pagador." },
            "ehRecebedor": { "type": "boolean", "description": "Filtrar por papel recebedor." },
            "documento": { "type": "string", "description": "Filtro parcial por CPF/CNPJ." },
            "email": { "type": "string", "description": "Filtro parcial por e-mail." },
            "telefone": { "type": "string", "description": "Filtro parcial por telefone." },
            "pagina": { "type": "integer", "description": "Página (a partir de 1, padrão 1)." },
            "limite": { "type": "integer", "description": "Registros por página (1-1000, padrão 200)." }
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        var incluirInativos = args.Booleano("incluirInativos") ?? false;
        var resultado = await pessoas.ListarAsync(new PessoaListQueryRequest
        {
            Search = args.Texto("busca") ?? args.Texto("nome"),
            TipoPessoa = args.Opcao<PessoaTipo>("tipo"),
            Ativo = incluirInativos ? null : args.Booleano("ativo") ?? true,
            EhPagador = args.Booleano("ehPagador"),
            EhRecebedor = args.Booleano("ehRecebedor"),
            Documento = args.Texto("documento"),
            Email = args.Texto("email"),
            Telefone = args.Texto("telefone"),
            Page = args.Inteiro("pagina", 1) ?? 1,
            PageSize = args.Inteiro("limite", 1) ?? 200
        }, cancellationToken);

        // O resumo da tela não traz observação nem chaves Pix; completa o cadastro
        // dos itens da página (materializa e projeta em memória: enum.ToString()
        // dentro de projeção aninhada não traduz no PostgreSQL).
        var ids = resultado.Items.Select(p => p.Id).ToArray();
        var complementos = await db.Pessoas.AsNoTracking()
            .Include(p => p.ChavesPix)
            .Where(p => ids.Contains(p.Id))
            .ToListAsync(cancellationToken);
        var complementoPorId = complementos.ToDictionary(p => p.Id);

        return JsonSerializer.Serialize(new
        {
            total = resultado.TotalItems,
            exibindo = resultado.Items.Count,
            pagina = resultado.Page,
            limite = resultado.PageSize,
            totalPaginas = resultado.TotalPages,
            temProximaPagina = resultado.Page < resultado.TotalPages,
            resumo = new
            {
                total = resultado.Summary.Total,
                ativos = resultado.Summary.Ativos,
                inativos = resultado.Summary.Inativos,
                fisicas = resultado.Summary.Fisicas,
                juridicas = resultado.Summary.Juridicas
            },
            pessoas = resultado.Items.Select(p => new
            {
                id = p.Id,
                nome = p.Nome,
                tipo = p.TipoPessoa.ToString(),
                cpfCnpj = p.CpfCnpj,
                email = p.Email,
                telefone = p.Telefone,
                observacao = complementoPorId.TryGetValue(p.Id, out var cadastro) ? cadastro.Observacao : null,
                ativo = p.Ativo,
                ehPagador = p.EhPagador,
                ehRecebedor = p.EhRecebedor,
                contaGerencialDespesaId = p.ContaGerencialDespesaId,
                contaGerencialReceitaId = p.ContaGerencialReceitaId,
                chavesPix = (complementoPorId.TryGetValue(p.Id, out var comChaves)
                        ? comChaves.ChavesPix
                        : Enumerable.Empty<ControleFinanceiro.Domain.Cadastros.Pessoas.PessoaChavePix>())
                    .Select(c => new { tipo = c.Tipo.ToString(), chave = c.Chave, padrao = c.Padrao }).ToArray()
            })
        });
    }
}
