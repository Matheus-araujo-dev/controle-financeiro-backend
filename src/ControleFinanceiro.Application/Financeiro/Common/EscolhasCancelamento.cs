using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Domain.Financeiro;

namespace ControleFinanceiro.Application.Financeiro.Common;

/// <summary>
/// Perguntas obrigatórias ao cancelar uma conta (mesmas da tela): conta originada de compra planejada
/// pergunta se cancela o planejamento; conta recorrente pergunta se pausa a recorrência. Sem valor padrão:
/// tela, API, lote e MCP precisam mandar a escolha explícita.
/// </summary>
public static class EscolhasCancelamento
{
    public const string MensagemPlanejamento =
        "Esta conta nasceu de uma compra planejada: informe se o planejamento deve ser cancelado (CancelarPlanejamentoRelacionado true) ou voltar a 'planejada' (false).";

    public const string MensagemRecorrencia =
        "Esta conta pertence a uma recorrência: informe se a recorrência deve ser pausada, cancelando as ocorrências futuras não pagas (PausarRecorrenciaRelacionada true), ou mantida (false).";

    /// <summary>Só pergunta quando o cancelamento é possível (já cancelada/liquidada cai no erro próprio).</summary>
    public static bool Cancelavel(Guid statusContaId) =>
        statusContaId != StatusConta.CanceladaId && statusContaId != StatusConta.LiquidadaId && statusContaId != StatusConta.ParcialId;

    public static void Exigir(bool temPlanejamento, bool? cancelarPlanejamento, bool ehRecorrente, bool? pausarRecorrencia)
    {
        if (temPlanejamento && cancelarPlanejamento is null)
            throw ValidationExceptionFactory.Create("CancelarPlanejamentoRelacionado", MensagemPlanejamento);
        if (ehRecorrente && pausarRecorrencia is null)
            throw ValidationExceptionFactory.Create("PausarRecorrenciaRelacionada", MensagemRecorrencia);
    }
}
