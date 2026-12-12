using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;

namespace ControleFinanceiro.Application.FinanceAI;

/// <summary>
/// Envolve o cliente de LLM para que TODA chamada ao provedor conte no orçamento diário da
/// família (SEG-08): o loop do agente, insights, categorização, sugestões de conciliação e a
/// visão das importações do WhatsApp. A família é a do workspace corrente; sem workspace a
/// chamada não tem a quem ser atribuída e segue sem contagem.
/// </summary>
public sealed class LlmComOrcamento(
    ILlmClient cliente,
    ILlmVisionClient visao,
    IOrcamentoAgenteService orcamento,
    IAppDbContext db) : ILlmClient, ILlmVisionClient
{
    /// <summary>Tokens estimados de uma imagem quando o provedor não informa o uso (visão).</summary>
    public const int TokensEstimadosPorImagem = 1600;

    public async Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        var familiaId = await GarantirOrcamentoAsync(cancellationToken);
        var completion = await cliente.CompleteAsync(request, cancellationToken);
        if (familiaId is { } familia)
            await orcamento.RegistrarAsync(familia, completion.Usage, cancellationToken);
        return completion;
    }

    public async Task<string?> AnalisarImagemAsync(
        string systemPrompt,
        string userText,
        string imagemBase64,
        string mimeType,
        CancellationToken cancellationToken)
    {
        var familiaId = await GarantirOrcamentoAsync(cancellationToken);
        var resposta = await visao.AnalisarImagemAsync(systemPrompt, userText, imagemBase64, mimeType, cancellationToken);
        if (familiaId is { } familia)
            await orcamento.RegistrarAsync(familia, EstimarUsoDeVisao(systemPrompt, userText, resposta), cancellationToken);
        return resposta;
    }

    /// <summary>A interface de visão não devolve o uso: estima pelo tamanho dos textos (~4 caracteres por token).</summary>
    public static LlmUsage EstimarUsoDeVisao(string systemPrompt, string userText, string? resposta) =>
        new(TokensEstimadosPorImagem + (systemPrompt.Length + userText.Length) / 4, (resposta?.Length ?? 0) / 4);

    private async Task<Guid?> GarantirOrcamentoAsync(CancellationToken cancellationToken)
    {
        if (db.WorkspaceCorrente is not { } familiaId || familiaId == Guid.Empty)
            return null;

        if (await orcamento.ExcedidoAsync(familiaId, cancellationToken))
            throw new LlmUnavailableException(OrcamentoAgenteService.MensagemExcedido);

        return familiaId;
    }
}
