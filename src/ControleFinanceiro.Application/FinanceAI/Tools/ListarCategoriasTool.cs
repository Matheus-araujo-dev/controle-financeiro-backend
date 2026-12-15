using System.Text.Json;
using ControleFinanceiro.Application.Cadastros.ContasGerenciais;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Cadastros.ContasGerenciais;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>Lista categorias (contas gerenciais) pelos mesmos filtros da tela (ContaGerencialAppService).</summary>
public sealed class ListarCategoriasTool(ContaGerencialAppService categorias, IClock clock) : IFinanceTool
{
    public string Name => "listar_categorias";
    public string Description => "Lista categorias (contas gerenciais) com os filtros da tela: busca por código/descrição, tipo (receita/despesa), conta pai, membro padrão, uso lançável/estrutural, padrão de recebimento de fatura e ativo, com paginação. Para lançar, carregar_contexto já traz as categorias que aceitam lançamento; use esta para gerenciar a hierarquia.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "busca": { "type": "string", "description": "Busca parcial por código ou descrição." },
            "tipo": { "type": "string", "enum": ["receita", "despesa"], "description": "Tipo da conta gerencial." },
            "contaPaiNome": { "type": "string", "description": "Filtro parcial pela descrição da conta pai." },
            "membroPadraoNome": { "type": "string", "description": "Filtro parcial pelo nome do membro padrão." },
            "aceitaLancamentos": { "type": "boolean", "description": "true = só lançáveis (folhas), false = só estruturais (com filhas)." },
            "padraoRecebimentoFatura": { "type": "boolean", "description": "Filtrar pela padrão de recebimento de fatura de cartão." },
            "ativo": { "type": "boolean", "description": "true = só ativas (padrão), false = só inativas." },
            "incluirInativos": { "type": "boolean", "description": "true = ativas e inativas." },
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
        var resultado = await categorias.ListarAsync(new ContaGerencialListQueryRequest
        {
            Search = args.Texto("busca"),
            Tipo = args.Opcao<ContaGerencialTipo>("tipo"),
            ContaPai = args.Texto("contaPaiNome"),
            MembroPadrao = args.Texto("membroPadraoNome"),
            AceitaLancamentos = args.Booleano("aceitaLancamentos"),
            EhPadraoRecebimentoFaturaCartao = args.Booleano("padraoRecebimentoFatura"),
            Ativo = incluirInativos ? null : args.Booleano("ativo") ?? true,
            Page = args.Inteiro("pagina", 1) ?? 1,
            PageSize = args.Inteiro("limite", 1) ?? 200
        }, cancellationToken);

        return JsonSerializer.Serialize(new
        {
            total = resultado.TotalItems,
            exibindo = resultado.Items.Count,
            pagina = resultado.Page,
            limite = resultado.PageSize,
            totalPaginas = resultado.TotalPages,
            temProximaPagina = resultado.Page < resultado.TotalPages,
            categorias = resultado.Items.Select(c => new
            {
                id = c.Id,
                descricao = c.Descricao,
                codigo = c.Codigo,
                tipo = c.Tipo.ToString(),
                contaPaiId = c.ContaPaiId,
                contaPai = c.ContaPaiDescricao,
                membroPadrao = c.MembroPadraoNome,
                ativo = c.Ativo,
                aceitaLancamentos = c.AceitaLancamentos,
                padraoRecebimentoFatura = c.EhPadraoRecebimentoFaturaCartao,
                contaContraria = c.ContaGerencialContrariaNome
            })
        });
    }
}
