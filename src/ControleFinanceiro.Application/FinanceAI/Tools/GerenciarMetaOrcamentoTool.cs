using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.Financeiro.Orcamentos;
using ControleFinanceiro.Contracts.Financeiro.Orcamentos;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Adaptador do agente para metas de orçamento: delega ao <see cref="OrcamentoAppService"/>
/// (ARQ-01), que só aceita categorias de despesa sem filhas, como na tela.
/// </summary>
public sealed class GerenciarMetaOrcamentoTool(OrcamentoAppService orcamentos, IClock clock) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "gerenciar_meta_orcamento";
    public string Description => "Cria, atualiza ou exclui metas de orçamento por categoria e competência. Criar numa categoria/competência que já tem meta atualiza o valor. Para consultar metas vs realizado, use buscar_metas_orcamento.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "acao":              { "type": "string",  "enum": ["criar", "atualizar", "excluir"], "description": "Ação a executar" },
            "metaId":            { "type": "string",  "description": "ID da meta (obrigatório para atualizar e excluir)" },
            "contaGerencialId":  { "type": "string",  "description": "ID da categoria de despesa (criar)" },
            "competencia":       { "type": "string",  "description": "Competência no formato yyyy-MM (criar)" },
            "valorMeta":         { "type": "number",  "description": "Valor da meta em reais (criar e atualizar)" }
          },
          "required": ["acao"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        return args.Texto("acao") switch
        {
            "criar" => await SalvarAsync(
                args.IdObrigatorio("contaGerencialId"),
                args.TextoObrigatorio("competencia", "Competência é obrigatória (formato yyyy-MM)."),
                args,
                cancellationToken),
            "atualizar" => await AtualizarAsync(args, cancellationToken),
            "excluir" => await ExcluirAsync(args, cancellationToken),
            _ => RespostaFerramenta.AcaoInvalida("criar", "atualizar", "excluir")
        };
    }

    private async Task<string> AtualizarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var meta = await orcamentos.ObterMetaAsync(args.IdObrigatorio("metaId"), ct);
        return meta is null
            ? RespostaFerramenta.NaoEncontrado("metaId", "Meta de orçamento não encontrada.")
            : await SalvarAsync(meta.ContaGerencialId, meta.Competencia, args, ct);
    }

    private async Task<string> SalvarAsync(Guid contaGerencialId, string competencia, ArgumentosFerramenta args, CancellationToken ct)
    {
        var meta = await orcamentos.UpsertMetaAsync(
            new UpsertMetaOrcamentoRequest(contaGerencialId, competencia, args.Decimal("valorMeta") ?? 0m),
            ct);

        return RespostaFerramenta.Sucesso(
            $"Meta de orçamento salva: R$ {meta.ValorMeta:N2} para a competência {meta.Competencia}.",
            new { metaId = meta.Id });
    }

    private async Task<string> ExcluirAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("metaId");
        var meta = await orcamentos.ObterMetaAsync(id, ct);
        if (meta is null || !await orcamentos.RemoverMetaAsync(id, ct))
            return RespostaFerramenta.NaoEncontrado("metaId", "Meta de orçamento não encontrada.");

        return RespostaFerramenta.Sucesso($"Meta de orçamento da competência {meta.Competencia} excluída.");
    }
}
