using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Contracts.Agente;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

/// <summary>
/// INF-04: assinatura das chamadas do bridge com timestamp e nonce (proteção contra replay),
/// com migração em duas fases (transição → obrigatória).
/// </summary>
public sealed class WhatsappWebhookAssinaturaTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private const string Rota = "/api/v1/agente/whatsapp/mensagem";
    private const string ApiKey = "segredo-interno";
    private const string Segredo = "segredo-hmac";

    private readonly CustomWebApplicationFactory _factory = factory;

    private WebApplicationFactory<Program> Configurada(string? segredo, bool obrigatoria = false) =>
        _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("WhatsappBridge:ApiKey", ApiKey);
            builder.UseSetting("WhatsappBridge:HmacSecret", segredo ?? string.Empty);
            builder.UseSetting("WhatsappBridge:AssinaturaObrigatoria", obrigatoria ? "true" : "false");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IWhatsappMensagemService>();
                services.AddSingleton<IWhatsappMensagemService>(new MensagemServiceFalso());
            });
        });

    private static string Corpo(string messageId = "msg-1", string texto = "olá, lançamento de café") =>
        JsonSerializer.Serialize(new WhatsappMensagemInboundRequest(
            Telefone: "5531900000000",
            Tipo: "texto",
            Texto: texto,
            MidiaBase64: null,
            MimeType: null,
            MessageId: messageId,
            Timestamp: DateTimeOffset.UtcNow), new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static string Hmac(string segredo, string dados) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(segredo), Encoding.UTF8.GetBytes(dados)))
            .ToLowerInvariant();

    private static HttpRequestMessage Requisicao(
        string corpo,
        string? segredoV1 = null,
        DateTimeOffset? quando = null,
        string? nonce = null,
        string? segredoLegado = null,
        string? corpoAssinado = null)
    {
        var requisicao = new HttpRequestMessage(HttpMethod.Post, Rota)
        {
            Content = new StringContent(corpo, Encoding.UTF8, "application/json")
        };
        requisicao.Headers.Add("X-Internal-ApiKey", ApiKey);

        var assinado = corpoAssinado ?? corpo;
        if (segredoV1 is not null)
        {
            var ts = (quando ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            var n = nonce ?? Guid.NewGuid().ToString();
            requisicao.Headers.Add("X-Bridge-Timestamp", ts);
            requisicao.Headers.Add("X-Bridge-Nonce", n);
            requisicao.Headers.Add("X-Bridge-Signature", "v1=" + Hmac(segredoV1, $"{ts}.{n}.{assinado}"));
        }

        if (segredoLegado is not null)
            requisicao.Headers.Add("X-Signature", Hmac(segredoLegado, assinado));

        return requisicao;
    }

    [Fact]
    public async Task SemSegredo_EmTransicao_AceitaSemAssinatura()
    {
        using var app = Configurada(segredo: null);
        using var client = app.CreateClient();

        var resposta = await client.SendAsync(Requisicao(Corpo()));

        resposta.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task SemSegredo_ComAssinaturaObrigatoria_Retorna503()
    {
        using var app = Configurada(segredo: null, obrigatoria: true);
        using var client = app.CreateClient();

        var resposta = await client.SendAsync(Requisicao(Corpo()));

        resposta.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task AssinaturaV1Valida_ComAcentos_Aceita()
    {
        using var app = Configurada(Segredo);
        using var client = app.CreateClient();

        var resposta = await client.SendAsync(Requisicao(Corpo(texto: "R$ 12,50 no café — açúcar"), segredoV1: Segredo));

        resposta.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AssinaturaV1DeOutroCorpo_Rejeita()
    {
        using var app = Configurada(Segredo);
        using var client = app.CreateClient();

        var resposta = await client.SendAsync(
            Requisicao(Corpo(texto: "adulterado"), segredoV1: Segredo, corpoAssinado: Corpo()));

        resposta.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AssinaturaV1ComSegredoErrado_Rejeita()
    {
        using var app = Configurada(Segredo);
        using var client = app.CreateClient();

        var resposta = await client.SendAsync(Requisicao(Corpo(), segredoV1: "outro-segredo"));

        resposta.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(-10)]
    [InlineData(10)]
    public async Task TimestampForaDaJanela_Rejeita(int minutos)
    {
        using var app = Configurada(Segredo);
        using var client = app.CreateClient();

        var resposta = await client.SendAsync(
            Requisicao(Corpo(), segredoV1: Segredo, quando: DateTimeOffset.UtcNow.AddMinutes(minutos)));

        resposta.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task NonceRepetido_Rejeita()
    {
        using var app = Configurada(Segredo);
        using var client = app.CreateClient();
        var corpo = Corpo();
        var quando = DateTimeOffset.UtcNow;
        var nonce = Guid.NewGuid().ToString();

        var primeira = await client.SendAsync(Requisicao(corpo, segredoV1: Segredo, quando: quando, nonce: nonce));
        var replay = await client.SendAsync(Requisicao(corpo, segredoV1: Segredo, quando: quando, nonce: nonce));

        primeira.StatusCode.Should().Be(HttpStatusCode.OK);
        replay.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ComSegredo_SemNenhumaAssinatura_Rejeita()
    {
        using var app = Configurada(Segredo);
        using var client = app.CreateClient();

        var resposta = await client.SendAsync(Requisicao(Corpo()));

        resposta.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task EmTransicao_AssinaturaLegadaValida_Aceita()
    {
        using var app = Configurada(Segredo);
        using var client = app.CreateClient();

        var resposta = await client.SendAsync(Requisicao(Corpo(), segredoLegado: Segredo));

        resposta.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task EmTransicao_AssinaturaLegadaInvalida_Rejeita()
    {
        using var app = Configurada(Segredo);
        using var client = app.CreateClient();

        var resposta = await client.SendAsync(Requisicao(Corpo(), segredoLegado: "outro-segredo"));

        resposta.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AssinaturaObrigatoria_SoAssinaturaLegada_Rejeita()
    {
        using var app = Configurada(Segredo, obrigatoria: true);
        using var client = app.CreateClient();

        var legado = await client.SendAsync(Requisicao(Corpo(), segredoLegado: Segredo));
        var v1 = await client.SendAsync(Requisicao(Corpo(), segredoV1: Segredo, segredoLegado: Segredo));

        legado.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        v1.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ApiKeyErrada_ComAssinaturaValida_Rejeita()
    {
        using var app = Configurada(Segredo);
        using var client = app.CreateClient();
        var requisicao = Requisicao(Corpo(), segredoV1: Segredo);
        requisicao.Headers.Remove("X-Internal-ApiKey");
        requisicao.Headers.Add("X-Internal-ApiKey", "chave-errada");

        var resposta = await client.SendAsync(requisicao);

        resposta.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task RespostaDeMidia_PreservaConteudoDoArquivo()
    {
        // INF-03: o controller descartava MidiaBase64/MimeType/NomeArquivo das respostas.
        using var app = Configurada(segredo: null);
        using var client = app.CreateClient();

        var resposta = await client.SendAsync(Requisicao(Corpo()));

        resposta.StatusCode.Should().Be(HttpStatusCode.OK);
        var corpo = await resposta.Content.ReadFromJsonAsync<WhatsappMensagemInboundResponse>();
        corpo!.Respostas.Should().HaveCount(2);
        corpo.Respostas[1].Should().BeEquivalentTo(new WhatsappRespostaDto(
            "midia", "grafico.png", null, MidiaBase64: "cG5n", MimeType: "image/png", NomeArquivo: "grafico.png"));
    }

    private sealed class MensagemServiceFalso : IWhatsappMensagemService
    {
        public Task<WhatsappMensagemResponse?> ProcessarAsync(WhatsappMensagemRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<WhatsappMensagemResponse?>(new WhatsappMensagemResponse(
            [
                new WhatsappResposta("texto", "ok"),
                new WhatsappResposta("midia", "grafico.png", MidiaBase64: "cG5n", MimeType: "image/png", NomeArquivo: "grafico.png")
            ]));
    }
}
