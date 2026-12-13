using System.ComponentModel.DataAnnotations;

namespace ControleFinanceiro.Contracts.FinanceAI;

/// <summary>
/// Configuração vigente da LLM para a família. A chave nunca é devolvida:
/// <see cref="TemChaveConfigurada"/> e <see cref="Ultimos4DaChave"/> são o
/// máximo que a API expõe sobre ela.
/// </summary>
public sealed record ConfiguracaoLlmResponse(
    string Provider,
    string? BaseUrl,
    string FastModel,
    string ReasoningModel,
    int MaxTokens,
    bool Enabled,
    bool TemChaveConfigurada,
    string? Ultimos4DaChave,
    string OrigemConfiguracao,
    int SolicitacoesMusePendentes,
    DateTime? AtualizadoEm,
    string? AtualizadoPor);

public sealed record SalvarConfiguracaoLlmRequest(
    [Required] string Provider,
    string? BaseUrl,
    [Required] string FastModel,
    [Required] string ReasoningModel,
    [Range(1, 8192)] int MaxTokens,
    bool Enabled,
    string? Chave,
    bool LimparChave);

public sealed record MuseMensagemResponse(string Role, string Content);

public sealed record MuseToolResponse(string Name, string Description, string InputSchema);

public sealed record MuseSolicitacaoPendenteResponse(
    Guid Id,
    Guid FamiliaId,
    string Tier,
    string SystemPrompt,
    IReadOnlyList<MuseMensagemResponse> Messages,
    IReadOnlyList<MuseToolResponse>? Tools,
    DateTime CriadaEm,
    DateTime ExpiraEm);

public sealed record ResponderMuseSolicitacaoRequest(
    [Required] Guid SolicitacaoId,
    [Required, StringLength(ResponderMuseSolicitacaoRequest.TamanhoMaximoCompletionJson)] string CompletionJson)
{
    /// <summary>Teto do JSON devolvido pelo worker (PERF-09): 256 mil caracteres.</summary>
    public const int TamanhoMaximoCompletionJson = 256 * 1024;
}

public sealed record MuseSolicitacaoRespostaResponse(
    Guid SolicitacaoId,
    string Status,
    DateTime RespondidaEm);
