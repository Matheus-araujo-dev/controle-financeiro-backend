using System.Net.Http.Headers;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.FinanceAI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Infrastructure.FinanceAI;

/// <summary>
/// <see cref="ILlmClient"/> (e <see cref="ILlmVisionClient"/>) resolvido por
/// requisição: lê a configuração vigente da família no banco (ou o appsettings
/// quando não há linha no banco) e delega ao cliente do provedor. A resolução
/// em startup foi removida — trocar o provedor na UI não exige restart.
/// </summary>
public sealed class ResolvingLlmClient(
    ILlmEffectiveOptionsResolver optionsResolver,
    IHttpClientFactory httpClientFactory,
    MuseLlmClient museClient,
    ILoggerFactory loggerFactory) : ILlmClient, ILlmVisionClient
{
    /// <summary>HttpClient nomeado que só conecta em endereço público (ver <see cref="ConexaoDestinoPublico"/>).</summary>
    public const string ClienteBaseUrlDaFamilia = "OpenAiCompatible.BaseUrlDaFamilia";

    public async Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        var opts = await optionsResolver.ResolverAsync(cancellationToken);

        GarantirConfigurado(opts);

        if (opts.IsMuse)
            return await museClient.CompleteAsync(request, cancellationToken);

        var client = CriarClienteHttp(opts);
        return await client.CompleteAsync(request, cancellationToken);
    }

    public async Task<string?> AnalisarImagemAsync(
        string systemPrompt,
        string userText,
        string imagemBase64,
        string mimeType,
        CancellationToken cancellationToken)
    {
        var opts = await optionsResolver.ResolverAsync(cancellationToken);

        GarantirConfigurado(opts);

        if (opts.IsMuse)
        {
            // O worker Muse recebe a imagem dentro do LlmRequest (base64).
            var request = new LlmRequest(
                LlmModelTier.Reasoning,
                systemPrompt,
                [new LlmMessage(LlmRole.User, userText) { ImageBase64 = imagemBase64, ImageMimeType = mimeType }]);
            var completion = await museClient.CompleteAsync(request, cancellationToken);
            return completion.Text;
        }

        var client = (ILlmVisionClient)CriarClienteHttp(opts);
        return await client.AnalisarImagemAsync(systemPrompt, userText, imagemBase64, mimeType, cancellationToken);
    }

    /// <summary>
    /// Sem chave utilizável não há para onde mandar a pergunta. Antes caía num dublê de teste
    /// que respondia texto fixo; agora o usuário recebe 503 com a orientação. A chave gravada
    /// pela família vem vazia também quando não pôde ser descriptografada.
    /// </summary>
    private static void GarantirConfigurado(LlmOptions opts)
    {
        if (!opts.Enabled)
            throw new LlmUnavailableException(
                "O assistente de IA está desativado. Ative-o e informe a chave do provedor nas configurações de IA.");

        if (string.IsNullOrWhiteSpace(opts.ApiKey) && !opts.IsMuse)
            throw new LlmUnavailableException(
                "A chave do provedor de IA não está configurada ou não pôde ser lida. Cadastre a chave novamente nas configurações de IA.");
    }

    /// <summary>
    /// Cria o cliente HTTP do provedor com as credenciais vigentes (por
    /// requisição). Os HttpClients nomeados carregam as políticas de
    /// resiliência; BaseAddress e Authorization são definidos por chamada.
    /// </summary>
    private ILlmClient CriarClienteHttp(LlmOptions opts)
    {
        if (opts.IsOpenAiCompatible)
        {
            // BaseUrl gravada pela família é dado de usuário: só https para destino
            // público, por um cliente que confere o IP resolvido antes de conectar.
            var baseUrlDaFamilia = opts.DefinidaPelaFamilia && !string.IsNullOrWhiteSpace(opts.BaseUrl);
            if (baseUrlDaFamilia && !DestinoExternoSeguro.UrlPermitida(opts.BaseUrl))
                throw new LlmUnavailableException(0, "BaseUrl da LLM recusada: use https e um endereço público.");

            var http = httpClientFactory.CreateClient(baseUrlDaFamilia ? ClienteBaseUrlDaFamilia : "OpenAiCompatible");
            // Sem BaseUrl configurada, o padrão genérico é o endpoint público
            // da OpenAI — nenhum outro provedor é assumido (o MiniMax foi removido).
            var baseUrl = string.IsNullOrWhiteSpace(opts.BaseUrl)
                ? "https://api.openai.com/v1/"
                : opts.BaseUrl.TrimEnd('/') + "/";
            http.BaseAddress = new Uri(baseUrl);
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opts.ApiKey);
            http.Timeout = TimeSpan.FromSeconds(60);
            return new OpenAiCompatibleLlmClient(
                http,
                Options.Create(opts),
                loggerFactory.CreateLogger<OpenAiCompatibleLlmClient>());
        }

        var anthropic = httpClientFactory.CreateClient("Anthropic");
        anthropic.BaseAddress = new Uri("https://api.anthropic.com/v1/");
        anthropic.DefaultRequestHeaders.Add("x-api-key", opts.ApiKey);
        anthropic.DefaultRequestHeaders.Add("anthropic-version", "2023-06-01");
        anthropic.Timeout = TimeSpan.FromSeconds(60);
        return new AnthropicLlmClient(
            anthropic,
            Options.Create(opts),
            loggerFactory.CreateLogger<AnthropicLlmClient>());
    }
}
