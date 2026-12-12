using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Domain.Identidade;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed record ToolContext(
    Guid FamiliaId,
    Guid UsuarioId,
    PapelFamilia Papel,
    string NomeFamilia,
    string? ArquivoAnexoPath = null,
    string? ArquivoAnexoNome = null,
    IAgentFileService? FileService = null)
{
    public List<AgentFileOutput> ArquivosGerados { get; } = [];

    /// <summary>
    /// Turno em que a ferramenta roda (uma mensagem do usuário no chat/WhatsApp, uma
    /// chamada no MCP). Código de confirmação emitido neste turno não confirma (SEG-12).
    /// </summary>
    public Guid TurnoId { get; init; } = Guid.NewGuid();
}

public interface IFinanceTool
{
    string Name { get; }
    string Description { get; }
    string InputSchema { get; }
    Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken);
}
