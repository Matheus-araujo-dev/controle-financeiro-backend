using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Adaptador do agente para regras de recorrência: delega ao <see cref="RecorrenciaAppService"/>
/// (ARQ-01). Assim pausar cancela as ocorrências futuras não pagas e retomar as regenera, como na
/// tela — antes a ferramenta só mudava a flag da regra.
/// </summary>
public sealed class GerenciarRecorrenciaTool(RecorrenciaAppService recorrencias, IClock clock) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "gerenciar_recorrencia";
    public string Description => "Gerencia regras de recorrência: pausar, retomar ou encerrar uma recorrência existente (encerrar pausa antes, se preciso, e termina a regra hoje). Apenas administradores.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "recorrenciaId": { "type": "string", "description": "ID da regra de recorrência" },
            "acao":          { "type": "string", "enum": ["pausar", "retomar", "encerrar"], "description": "Ação a executar" }
          },
          "required": ["recorrenciaId", "acao"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        var acao = args.Texto("acao");
        if (acao is not ("pausar" or "retomar" or "encerrar"))
            return RespostaFerramenta.AcaoInvalida("pausar", "retomar", "encerrar");

        var id = args.IdObrigatorio("recorrenciaId");
        switch (acao)
        {
            case "pausar":
                await recorrencias.PausarAsync(id, cancellationToken);
                return RespostaFerramenta.Sucesso("Recorrência pausada com sucesso. Ocorrências futuras não pagas foram canceladas.", new { recorrenciaId = id });

            case "retomar":
                await recorrencias.RetomarAsync(id, cancellationToken);
                return RespostaFerramenta.Sucesso("Recorrência retomada com sucesso.", new { recorrenciaId = id });

            default:
                var atual = await recorrencias.ObterAsync(id, cancellationToken);
                if (atual is null)
                    return RespostaFerramenta.NaoEncontrado("recorrenciaId", "Regra de recorrência não encontrada.");

                // A tela exige pausar antes de encerrar; o agente faz os dois passos pelo mesmo serviço.
                if (atual.Ativa)
                    await recorrencias.PausarAsync(id, cancellationToken);

                await recorrencias.EncerrarAsync(id, cancellationToken);
                return RespostaFerramenta.Sucesso("Recorrência encerrada com sucesso.", new { recorrenciaId = id });
        }
    }
}
