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

    /// <summary>
    /// Tempo mínimo entre a emissão do código e a confirmação. No MCP cada chamada é uma
    /// requisição independente (não há "turno" do usuário), então o intervalo impede que o
    /// modelo cliente confirme a própria escrita logo em seguida (R2-BE-34).
    /// </summary>
    public TimeSpan EsperaMinimaConfirmacao { get; init; } = TimeSpan.Zero;

    /// <summary>
    /// Escopo da API key que autenticou a chamada (null quando é usuário logado).
    /// Permite liberar uma ferramenta de administrador só para chave de escrita,
    /// sem promover o papel do membro (ex.: gerenciar_categoria).
    /// </summary>
    public string? EscopoApiKey { get; init; }
}

public interface IFinanceTool
{
    string Name { get; }
    string Description { get; }
    string InputSchema { get; }
    Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken);
}
