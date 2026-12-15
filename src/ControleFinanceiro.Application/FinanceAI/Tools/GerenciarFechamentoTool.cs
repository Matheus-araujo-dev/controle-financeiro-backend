using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.Financeiro.Fechamentos;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Adaptador do agente para fechamentos mensais: delega ao <see cref="FechamentoMensalAppService"/>
/// (ARQ-01), passando o usuário do contexto da ferramenta — no WhatsApp não há usuário de requisição.
/// Fechar usa o mesmo diagnóstico de bloqueios da tela.
/// </summary>
public sealed class GerenciarFechamentoTool(FechamentoMensalAppService fechamentos, IClock clock) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "gerenciar_fechamento";
    public string Description => "Gerencia fechamentos mensais: fechar um mês (só quando não há bloqueios) ou reabrir um mês fechado (requer justificativa). Para consultar, use buscar_fechamentos_mensais.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "acao":           { "type": "string",  "enum": ["fechar", "reabrir"], "description": "Ação a executar" },
            "competencia":    { "type": "string",  "description": "Competência no formato YYYY-MM" },
            "justificativa":  { "type": "string",  "description": "Justificativa para reabertura (obrigatória para reabrir)" }
          },
          "required": ["acao", "competencia"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        var acao = args.Texto("acao");
        if (acao is not ("fechar" or "reabrir"))
            return RespostaFerramenta.AcaoInvalida("fechar", "reabrir");

        var texto = args.TextoObrigatorio("competencia", "Competência é obrigatória (formato YYYY-MM).");
        if (!Competencia.TryParse(texto, out var competencia))
            throw ValidationExceptionFactory.Create("competencia", "Competência deve seguir o formato YYYY-MM.");

        if (acao == "fechar")
        {
            var fechado = await fechamentos.FecharAsync(competencia.ToString(), context.UsuarioId, cancellationToken);
            return RespostaFerramenta.Sucesso(
                $"Mês {fechado.Competencia} fechado. Receitas R$ {fechado.TotalReceitas:N2}, despesas R$ {fechado.TotalDespesas:N2}.",
                new { competencia = fechado.Competencia, status = fechado.Status });
        }

        var justificativa = args.TextoObrigatorio("justificativa", "Justificativa é obrigatória para reabrir um mês.");
        var reaberto = await fechamentos.ReabrirAsync(competencia.ToString(), justificativa, context.UsuarioId, cancellationToken);
        return RespostaFerramenta.Sucesso(
            $"Mês {reaberto.Competencia} reaberto com sucesso. Justificativa: {justificativa}",
            new { competencia = reaberto.Competencia, status = reaberto.Status });
    }
}
