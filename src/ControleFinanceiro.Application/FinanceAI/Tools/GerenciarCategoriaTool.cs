using ControleFinanceiro.Application.Cadastros.ContasGerenciais;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Cadastros.ContasGerenciais;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>Adaptador do agente para categorias: delega ao <see cref="ContaGerencialAppService"/> (ARQ-01).</summary>
public sealed class GerenciarCategoriaTool(ContaGerencialAppService categorias, IClock clock, ControleFinanceiro.Application.Common.Lixeira.ExclusaoLancamentoService? exclusoes = null) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "gerenciar_categoria";
    public string Description => "Gerencia categorias financeiras (contas gerenciais): criar nova, atualizar existente ou excluir (para a lixeira, só sem nenhum vínculo; com vínculo, inative com atualizar ativo=false). Administradores ou chave de API de escrita. Para ver a árvore de categorias, use listar_categorias.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "acao":                            { "type": "string",  "enum": ["criar", "atualizar", "excluir"], "description": "Ação a executar. Na atualização, campo omitido mantém o atual e null ou \"\" limpa campo anulável (codigo, contaPaiId, membroPadraoId, contaGerencialContrariaId)" },
            "categoriaId":                     { "type": "string",  "description": "ID da categoria (obrigatório para atualizar/excluir)" },
            "codigo":                          { "type": "string",  "description": "Código da categoria (opcional)" },
            "descricao":                       { "type": "string",  "description": "Descrição/nome da categoria" },
            "tipo":                            { "type": "string",  "enum": ["receita", "despesa"], "description": "Tipo: receita ou despesa" },
            "contaPaiId":                      { "type": "string",  "description": "ID da categoria pai (opcional, para subcategorias)" },
            "membroPadraoId":             { "type": "string",  "description": "ID do membro padrão (opcional)" },
            "ativo":                           { "type": "boolean", "description": "Se está ativa (padrão: true)" },
            "ehPadraoRecebimentoFaturaCartao": { "type": "boolean", "description": "Se é padrão para recebimento de fatura (apenas receita)" },
            "contaGerencialContrariaId":       { "type": "string",  "description": "Conta de reembolso/contrária, do tipo oposto (opcional; nome ou ID; null limpa na atualização)" }
          },
          "required": ["acao"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        return args.Texto("acao") switch
        {
            "criar" => await CriarAsync(args, cancellationToken),
            "atualizar" => await AtualizarAsync(args, cancellationToken),
            "excluir" when exclusoes is not null => await ExcluirAsync(args, exclusoes, cancellationToken),
            _ => RespostaFerramenta.AcaoInvalida("criar", "atualizar", "excluir")
        };
    }

    private static async Task<string> ExcluirAsync(
        ArgumentosFerramenta args, ControleFinanceiro.Application.Common.Lixeira.ExclusaoLancamentoService exclusoes, CancellationToken ct)
    {
        var id = args.IdObrigatorio("categoriaId");
        return await exclusoes.ExcluirCategoriaAsync(id, ct)
            ? RespostaFerramenta.Sucesso("Categoria movida para a lixeira (restaurável por 30 dias).", new { categoriaId = id })
            : RespostaFerramenta.NaoEncontrado("categoriaId", "Categoria não encontrada.");
    }

    private async Task<string> CriarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var descricao = args.TextoObrigatorio("descricao", "Descrição da categoria é obrigatória.");
        var tipo = args.Opcao<ContaGerencialTipo>("tipo")
            ?? throw ValidationExceptionFactory.Create("tipo", "Tipo é obrigatório. Use: receita ou despesa.");

        var categoria = await categorias.CriarAsync(new CriarContaGerencialRequest(
            args.Texto("codigo"),
            descricao,
            tipo,
            args.Id("contaPaiId"),
            args.Id("membroPadraoId"),
            args.Booleano("ativo") ?? true,
            args.Booleano("ehPadraoRecebimentoFaturaCartao") ?? false,
            args.Id("contaGerencialContrariaId")), ct);

        return RespostaFerramenta.Sucesso($"Categoria '{categoria.Descricao}' ({categoria.Tipo}) criada com sucesso.", new { categoriaId = categoria.Id });
    }

    private async Task<string> AtualizarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("categoriaId");
        var atual = await categorias.ObterPorIdAsync(id, ct);
        if (atual is null)
            return RespostaFerramenta.NaoEncontrado("categoriaId", "Categoria não encontrada.");

        var categoria = await categorias.AtualizarAsync(id, new AtualizarContaGerencialRequest(
            args.OuAtual("codigo", atual.Codigo, () => args.Texto("codigo")),
            args.Texto("descricao") ?? atual.Descricao,
            args.Opcao<ContaGerencialTipo>("tipo") ?? atual.Tipo,
            args.OuAtual("contaPaiId", atual.ContaPaiId, () => args.Id("contaPaiId")),
            args.OuAtual("membroPadraoId", atual.MembroPadraoId, () => args.Id("membroPadraoId")),
            args.Booleano("ativo") ?? atual.Ativo,
            args.Booleano("ehPadraoRecebimentoFaturaCartao") ?? atual.EhPadraoRecebimentoFaturaCartao,
            args.OuAtual("contaGerencialContrariaId", atual.ContaGerencialContrariaId, () => args.Id("contaGerencialContrariaId"))), ct);

        return categoria is null
            ? RespostaFerramenta.NaoEncontrado("categoriaId", "Categoria não encontrada.")
            : RespostaFerramenta.Sucesso($"Categoria '{categoria.Descricao}' atualizada com sucesso.", new { categoriaId = categoria.Id });
    }
}
