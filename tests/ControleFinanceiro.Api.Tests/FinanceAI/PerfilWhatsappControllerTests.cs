using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Contracts.Agente;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

public sealed class PerfilWhatsappControllerTests : IAsyncLifetime
{
    private const string Numero = "5531999998888";

    private readonly WhatsappOutboundFalso _bridge = new();
    private readonly CustomWebApplicationFactory _factory;

    public PerfilWhatsappControllerTests()
    {
        _factory = new CustomWebApplicationFactory(services =>
        {
            services.RemoveAll<IWhatsappOutboundService>();
            services.AddSingleton<IWhatsappOutboundService>(_bridge);
        });
    }

    public Task InitializeAsync() => _factory.InitializeAsync();

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    // O dev-auth usa o header X-Debug-User como userId quando ele é um Guid; semeando um Usuario real
    // com esse Id, as FKs de WhatsappUsuario/WhatsappConfigAlerta (→ Usuario) ficam satisfeitas.
    private async Task<HttpClient> CriarClientComUsuarioSeedAsync()
    {
        Guid usuarioId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var usuario = Usuario.Criar("sub-perfil", "perfil@test.local", "Perfil Teste", null);
            db.Usuarios.Add(usuario);
            await db.SaveChangesAsync();
            usuarioId = usuario.Id;
        }

        return _factory.CreateAuthenticatedClient(usuarioId.ToString());
    }

    private async Task<string?> ReceberDoWhatsappAsync(string telefone, string texto)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var resposta = await scope.ServiceProvider.GetRequiredService<IWhatsappMensagemService>().ProcessarAsync(
            new WhatsappMensagemRequest(telefone, "texto", texto, null, null, Guid.NewGuid().ToString(), DateTimeOffset.UtcNow),
            CancellationToken.None);
        return resposta?.Respostas.FirstOrDefault()?.Conteudo;
    }

    [Fact]
    public async Task Registrar_NaoAtivaONumero_EEnviaCodigoParaEle()
    {
        using var client = await CriarClientComUsuarioSeedAsync();

        var inicial = await client.GetFromJsonAsync<WhatsappPerfilResponse>("/api/v1/perfil/whatsapp");
        inicial!.Telefone.Should().BeNull();
        inicial.Ativo.Should().BeFalse();

        var registrar = await client.PutAsJsonAsync("/api/v1/perfil/whatsapp",
            new WhatsappRegistrarRequest("+55 (31) 99999-8888"));

        registrar.StatusCode.Should().Be(HttpStatusCode.OK);
        var registrado = await registrar.Content.ReadFromJsonAsync<WhatsappPerfilResponse>();
        registrado!.Telefone.Should().Be(Numero);
        registrado.Ativo.Should().BeFalse("informar o número não prova que ele é do usuário");
        registrado.VerificadoEm.Should().BeNull();
        registrado.VerificacaoPendente.Should().BeTrue();

        _bridge.Enviadas.Should().ContainSingle();
        _bridge.Enviadas[0].Telefone.Should().Be(Numero);
        _bridge.UltimoCodigo(Numero).Should().MatchRegex(@"^\d{6}$");
        (await registrar.Content.ReadAsStringAsync()).Should().NotContain(_bridge.UltimoCodigo(Numero),
            "o código só pode chegar pelo WhatsApp do número");
    }

    [Fact]
    public async Task FluxoCompleto_ConfirmaPeloWhatsapp_AtualizaEDesativa()
    {
        using var client = await CriarClientComUsuarioSeedAsync();
        await client.PutAsJsonAsync("/api/v1/perfil/whatsapp", new WhatsappRegistrarRequest(Numero));

        var resposta = await ReceberDoWhatsappAsync(Numero, _bridge.UltimoCodigo(Numero));

        resposta.Should().Be(WhatsappVinculoService.RespostaConfirmado);
        var apos = await client.GetFromJsonAsync<WhatsappPerfilResponse>("/api/v1/perfil/whatsapp");
        apos!.Telefone.Should().Be(Numero);
        apos.Ativo.Should().BeTrue();
        apos.VerificadoEm.Should().NotBeNull();
        apos.VerificacaoPendente.Should().BeFalse();

        // Salvar de novo o mesmo número confirmado não derruba o vínculo nem reenvia código.
        var repetir = await client.PutAsJsonAsync("/api/v1/perfil/whatsapp", new WhatsappRegistrarRequest(Numero));
        (await repetir.Content.ReadFromJsonAsync<WhatsappPerfilResponse>())!.Ativo.Should().BeTrue();
        _bridge.Enviadas.Should().ContainSingle();

        // Trocar de número exige confirmar o novo (passado o intervalo mínimo entre códigos).
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().WhatsappUsuarios
                .IgnoreQueryFilters()
                .ExecuteUpdateAsync(s => s.SetProperty(w => w.CodigoEnviadoEm, DateTimeOffset.UtcNow.AddMinutes(-5)));
        }

        var atualizar = await client.PutAsJsonAsync("/api/v1/perfil/whatsapp",
            new WhatsappRegistrarRequest("5531777776666"));
        var atualizado = await atualizar.Content.ReadFromJsonAsync<WhatsappPerfilResponse>();
        atualizado!.Telefone.Should().Be("5531777776666");
        atualizado.Ativo.Should().BeFalse();
        _bridge.Enviadas.Last().Telefone.Should().Be("5531777776666");

        var desativar = await client.DeleteAsync("/api/v1/perfil/whatsapp");
        desativar.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var final = await client.GetFromJsonAsync<WhatsappPerfilResponse>("/api/v1/perfil/whatsapp");
        final!.Ativo.Should().BeFalse();
        final.VerificacaoPendente.Should().BeFalse();
    }

    [Fact]
    public async Task CodigoErrado_OuVindoDeOutroNumero_NaoAtiva()
    {
        using var client = await CriarClientComUsuarioSeedAsync();
        await client.PutAsJsonAsync("/api/v1/perfil/whatsapp", new WhatsappRegistrarRequest(Numero));
        var codigo = _bridge.UltimoCodigo(Numero);
        var errado = codigo == "000000" ? "111111" : "000000";

        var respostaErrada = await ReceberDoWhatsappAsync(Numero, errado);
        var respostaDeOutroNumero = await ReceberDoWhatsappAsync("5511900001111", codigo);

        respostaErrada.Should().Be(WhatsappVinculoService.RespostaCodigoInvalido);
        respostaDeOutroNumero.Should().BeNull("quem não tem o número não confirma, mesmo sabendo o código");
        var apos = await client.GetFromJsonAsync<WhatsappPerfilResponse>("/api/v1/perfil/whatsapp");
        apos!.Ativo.Should().BeFalse();
    }

    [Fact]
    public async Task Registrar_DuasVezesSeguidas_NaoDisparaMensagensEmSerie()
    {
        using var client = await CriarClientComUsuarioSeedAsync();
        await client.PutAsJsonAsync("/api/v1/perfil/whatsapp", new WhatsappRegistrarRequest(Numero));

        var segunda = await client.PutAsJsonAsync("/api/v1/perfil/whatsapp", new WhatsappRegistrarRequest("5511900002222"));

        segunda.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await segunda.Content.ReadAsStringAsync()).Should().Contain(WhatsappVinculoService.MensagemAguardeNovoCodigo);
        _bridge.Enviadas.Should().ContainSingle();
    }

    [Fact]
    public async Task Registrar_ComTelefoneInvalido_DeveRetornar400()
    {
        using var client = await CriarClientComUsuarioSeedAsync();

        var resposta = await client.PutAsJsonAsync("/api/v1/perfil/whatsapp",
            new WhatsappRegistrarRequest("123"));

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _bridge.Enviadas.Should().BeEmpty();
    }

    [Fact]
    public async Task Alertas_DeveRetornarPadraoEPermitirAtualizar()
    {
        using var client = await CriarClientComUsuarioSeedAsync();

        var padrao = await client.GetFromJsonAsync<WhatsappAlertasResponse>("/api/v1/perfil/whatsapp/alertas");
        padrao!.ReceberVencimento.Should().BeTrue();
        padrao.DiasAntecedenciaVencimento.Should().Be(3);
        padrao.ReceberLimiteCategoria.Should().BeFalse();

        var atualizar = await client.PutAsJsonAsync("/api/v1/perfil/whatsapp/alertas",
            new WhatsappAlertasRequest(false, 7, true, true));
        atualizar.StatusCode.Should().Be(HttpStatusCode.OK);
        var atualizado = await atualizar.Content.ReadFromJsonAsync<WhatsappAlertasResponse>();
        atualizado!.ReceberVencimento.Should().BeFalse();
        atualizado.DiasAntecedenciaVencimento.Should().Be(7);
        atualizado.ReceberLimiteCategoria.Should().BeTrue();
        atualizado.ReceberLimiteResponsavel.Should().BeTrue();

        var relido = await client.GetFromJsonAsync<WhatsappAlertasResponse>("/api/v1/perfil/whatsapp/alertas");
        relido!.DiasAntecedenciaVencimento.Should().Be(7);
    }

    [Fact]
    public async Task Endpoints_SemAutenticacao_DeveRetornar401()
    {
        using var client = _factory.CreateAnonymousClient();

        var resposta = await client.GetAsync("/api/v1/perfil/whatsapp");

        resposta.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── SEG-27: QR de pareamento da bridge ──────────────────────────────────

    [Theory]
    [InlineData("Membro")]
    [InlineData("Visualizador")]
    public async Task Qr_PapelQueNaoEAdministrador_DeveRetornar403SemConsultarABridge(string papel)
    {
        using var client = _factory.CreateAuthenticatedClient();
        client.DefaultRequestHeaders.Add("X-Debug-Papel", papel);

        var resposta = await client.GetAsync("/api/v1/perfil/whatsapp/qr");

        resposta.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await resposta.Content.ReadAsStringAsync()).Should().NotContain("QRSECRETO");
        _bridge.ConsultasQr.Should().Be(0);
    }

    [Fact]
    public async Task Qr_Administrador_DeveReceberOQr()
    {
        using var client = _factory.CreateAuthenticatedClient();

        var qr = await client.GetFromJsonAsync<WhatsappBridgeQrResponse>("/api/v1/perfil/whatsapp/qr");

        qr!.Status.Should().Be("qr");
        qr.Qr.Should().Contain("QRSECRETO");
    }

    [Theory]
    [InlineData("dono@exemplo.com", HttpStatusCode.OK)]
    [InlineData("DONO@exemplo.com", HttpStatusCode.OK)]
    [InlineData("outro@exemplo.com", HttpStatusCode.Forbidden)]
    [InlineData("usuario-sem-email", HttpStatusCode.Forbidden)]
    public async Task Qr_ComListaDeAdministradoresDaInstalacao_SoElesRecebem(string usuario, HttpStatusCode esperado)
    {
        using var configurada = _factory.WithWebHostBuilder(builder =>
            builder.UseSetting("WhatsappBridge:EmailsAdministradores:0", "dono@exemplo.com"));
        using var client = configurada.CreateClient();
        client.DefaultRequestHeaders.Add("X-Debug-User", usuario);

        var resposta = await client.GetAsync("/api/v1/perfil/whatsapp/qr");

        resposta.StatusCode.Should().Be(esperado);
    }

    [Fact]
    public async Task Qr_ComApiKey_DeveRetornar403()
    {
        using var admin = _factory.CreateAuthenticatedClient();
        var criada = await admin.PostAsJsonAsync("/api/v1/api-keys",
            new ControleFinanceiro.Contracts.Auth.CriarApiKeyRequest("Chave teste", null));
        var chave = (await criada.Content.ReadFromJsonAsync<ControleFinanceiro.Contracts.Auth.ApiKeyCriadaResponse>())!.Key;
        using var client = _factory.CreateAnonymousClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", chave);

        var resposta = await client.GetAsync("/api/v1/perfil/whatsapp/qr");

        resposta.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _bridge.ConsultasQr.Should().Be(0);
    }

    private async Task<HttpClient> ClientComApiKeyAsync()
    {
        using var admin = _factory.CreateAuthenticatedClient();
        var criada = await admin.PostAsJsonAsync("/api/v1/api-keys",
            new ControleFinanceiro.Contracts.Auth.CriarApiKeyRequest("Chave teste", null));
        var chave = (await criada.Content.ReadFromJsonAsync<ControleFinanceiro.Contracts.Auth.ApiKeyCriadaResponse>())!.Key;
        var client = _factory.CreateAnonymousClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", chave);
        return client;
    }

    // ARQ-10: com API key o "usuário" é o Id da chave; gravar preferências pessoais estourava FK (500).
    [Fact]
    public async Task PerfilEAlertas_ComApiKey_DevemRetornar403()
    {
        using var client = await ClientComApiKeyAsync();

        (await client.PutAsJsonAsync("/api/v1/perfil/whatsapp", new WhatsappRegistrarRequest(Numero)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PutAsJsonAsync("/api/v1/perfil/whatsapp/alertas", new WhatsappAlertasRequest(true, 3, false, false)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PutAsJsonAsync("/api/v1/alertas/configuracao",
                new ControleFinanceiro.Contracts.Alertas.SalvarConfiguracaoNotificacaoRequest(false, null, true, 3, false, false, true, 1, false)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
