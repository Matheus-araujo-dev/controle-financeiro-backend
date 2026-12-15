using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.Identidade;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Família/espaço atual e membros (tela Espaços), somente leitura. Convites pendentes
/// aparecem sem token. API keys e configuração da LLM ficam fora do agente de propósito:
/// a API proíbe autenticação por API key nesses recursos (uma chave roubada não lista
/// nem gerencia outras chaves nem a configuração da LLM), então expô-los aqui furaria
/// essa regra — ver docs/AGENTE_IA_E_MCP.md.
/// </summary>
public sealed class BuscarFamiliaTool(FamiliaAppService familias) : IFinanceTool
{
    public string Name => "buscar_familia";
    public string Description => "Mostra a família/espaço atual, meu papel, os membros (nome, e-mail e papel) e convites pendentes, como a tela de Espaços. Somente leitura: convidar, remover membro e mudar papel é na tela.";
    public string InputSchema => """{"type":"object","properties":{},"required":[]}""";

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var familia = await familias.ObterMinhaFamiliaAsync(cancellationToken);
        if (familia is null)
            return RespostaFerramenta.NaoEncontrado("familia", "Família não encontrada para esta credencial.");

        return AgenteJson.Serializar(new
        {
            id = familia.Id,
            nome = familia.Nome,
            meuPapel = familia.MeuPapel,
            membros = familia.Membros.Select(m => new
            {
                id = m.Id,
                nome = m.Nome,
                email = m.Email,
                papel = m.Papel
            }),
            convitesPendentes = familia.ConvitesPendentes.Select(c => new
            {
                id = c.Id,
                emailConvidado = c.EmailConvidado,
                papel = c.Papel,
                status = c.Status,
                expiraEmUtc = c.ExpiraEmUtc
            })
        });
    }
}
