using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Identidade;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Contracts.Familias;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ControleFinanceiro.Infrastructure.Persistence;

namespace ControleFinanceiro.Api.Tests.Identidade;

public sealed class AuthFlowTests : IDisposable
{
    private const string SigningKey = "chave-de-teste-para-jwt-com-tamanho-suficiente-123456";

    private readonly CustomWebApplicationFactory _factory = new();
    private readonly WebApplicationFactory<Program> _selfJwtFactory;

    public AuthFlowTests()
    {
        _selfJwtFactory = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Auth:Mode", "SelfJwt");
            builder.UseSetting("Auth:JwtSigningKey", SigningKey);
            builder.UseSetting("Auth:GoogleClientId", "test-client-id");
            builder.ConfigureServices(services =>
            {
                services.AddScoped<IGoogleTokenValidator, FakeGoogleTokenValidator>();
            });
        });
    }

    public void Dispose()
    {
        _selfJwtFactory.Dispose();
        _factory.Dispose();
    }

    [Fact]
    public async Task LoginGoogle_PrimeiroLogin_DeveCriarUsuarioFamiliaETokens()
    {
        using var client = _selfJwtFactory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/auth/google",
            new GoogleLoginRequest("token-maria"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var payload = await response.Content.ReadFromJsonAsync<AuthTokenResponse>();
        payload.Should().NotBeNull();
        payload!.AccessToken.Should().NotBeNullOrWhiteSpace();
        payload.RefreshToken.Should().BeNullOrEmpty();
        GetRefreshTokenFromSetCookie(response).Should().NotBeNullOrWhiteSpace();
        payload.Usuario.Email.Should().Be("maria@example.com");
        payload.Usuario.Workspace.Nome.Should().Be("Espaco de Maria");
        payload.Usuario.Familia.Nome.Should().Be("Espaco de Maria");
        payload.Usuario.Familia.Papel.Should().Be("Administrador");
    }

    [Fact]
    public async Task LoginGoogle_TokenInvalido_DeveRetornar401()
    {
        using var client = _selfJwtFactory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/auth/google",
            new GoogleLoginRequest("token-invalido"));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task LoginGoogle_SegundoLogin_DeveReutilizarUsuarioEFamilia()
    {
        using var client = _selfJwtFactory.CreateClient();

        var primeiro = await LoginAsync(client, "token-maria");
        var segundo = await LoginAsync(client, "token-maria");

        segundo.Usuario.Id.Should().Be(primeiro.Usuario.Id);
        segundo.Usuario.Familia.Id.Should().Be(primeiro.Usuario.Familia.Id);
    }

    [Fact]
    public async Task FamiliaMinha_ComBearer_DeveRetornarMembros()
    {
        using var client = _selfJwtFactory.CreateClient();
        var login = await LoginAsync(client, "token-maria");

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/familias/minha");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var familia = await response.Content.ReadFromJsonAsync<FamiliaDetalheResponse>();
        familia!.Membros.Should().ContainSingle(m => m.Email == "maria@example.com");
        familia.MeuPapel.Should().Be("Administrador");
    }

    [Fact]
    public async Task AccessToken_AposEsquecimentoLgpd_DeixaDeAutenticar()
    {
        // SEG-09 (e): o access token continuava valendo até expirar depois do esquecimento.
        using var client = _selfJwtFactory.CreateClient();
        var login = await LoginAsync(client, "token-carla");

        using var esquecer = new HttpRequestMessage(HttpMethod.Post, "/api/v1/privacidade/exclusao-conta")
        {
            Content = JsonContent.Create(new ExcluirContaRequest(login.Usuario.Email, "token-carla")),
        };
        esquecer.Headers.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        var respostaEsquecer = await client.SendAsync(esquecer);
        respostaEsquecer.IsSuccessStatusCode.Should().BeTrue();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/familias/minha");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task FamiliaMinha_SemToken_DeveRetornar401()
    {
        using var client = _selfJwtFactory.CreateClient();

        var response = await client.GetAsync("/api/v1/familias/minha");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ObterConvite_Publico_DevePermitirAcessoSemLogin()
    {
        using var client = _selfJwtFactory.CreateClient();
        var loginMaria = await LoginAsync(client, "token-maria");
        var convite = await CriarConviteAsync(client, loginMaria.AccessToken, "joao@example.com");

        var response = await client.GetAsync($"/api/v1/familias/convites/{convite.Token}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var payload = await response.Content.ReadFromJsonAsync<ConviteDetalhePublicoResponse>();
        payload.Should().NotBeNull();
        payload!.EmailConvidado.Should().Be("joao@example.com");
        payload.Valido.Should().BeTrue();
    }

    [Fact]
    public async Task CriarWorkspace_DentroDoLimite_DeveCriarESetarSessaoNova()
    {
        using var client = _selfJwtFactory.CreateClient();
        var maria = await LoginAsync(client, "token-maria");

        var response = await SendJsonAsync(
            client,
            HttpMethod.Post,
            "/api/v1/familias",
            new CriarWorkspaceRequest(null),
            maria.AccessToken);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var payload = await response.Content.ReadFromJsonAsync<SelecionarFamiliaResponse>();
        payload.Should().NotBeNull();
        payload!.Sessao.Usuario.Workspace.Id.Should().NotBe(maria.Usuario.Workspace.Id);
        payload.Sessao.Usuario.Workspace.Papel.Should().Be("Administrador");
        GetRefreshTokenFromSetCookie(response).Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Convite_FluxoCompleto_DeveAdicionarSegundoUsuarioNaFamilia()
    {
        // SEG-22: o login não aceita convite sozinho; o convidado vê o convite e aceita explicitamente.
        using var client = _selfJwtFactory.CreateClient();
        var loginMaria = await LoginAsync(client, "token-maria");

        await CriarConviteAsync(client, loginMaria.AccessToken, "joao@example.com");

        var loginJoao = await LoginAsync(client, "token-joao");
        loginJoao.Usuario.Familia.Id.Should().NotBe(loginMaria.Usuario.Familia.Id);
        loginJoao.Usuario.Familia.Papel.Should().Be("Administrador");

        var recebidosResponse = await SendJsonAsync(client, HttpMethod.Get, "/api/v1/familias/convites-recebidos", (object?)null, loginJoao.AccessToken);
        recebidosResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var recebidos = await recebidosResponse.Content.ReadFromJsonAsync<List<ConviteRecebidoResponse>>();
        var recebido = recebidos.Should().ContainSingle().Subject;
        recebido.FamiliaId.Should().Be(loginMaria.Usuario.Familia.Id);
        recebido.Papel.Should().Be("Membro");

        var aceitar = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/familias/convites-recebidos/{recebido.Id}/aceitar",
            (object?)null, loginJoao.AccessToken);
        aceitar.StatusCode.Should().Be(HttpStatusCode.OK);
        var familia = await aceitar.Content.ReadFromJsonAsync<FamiliaDetalheResponse>();
        familia!.Id.Should().Be(loginMaria.Usuario.Familia.Id);

        var daMaria = await SendJsonAsync(client, HttpMethod.Get, "/api/v1/familias/minha", (object?)null, loginMaria.AccessToken);
        (await daMaria.Content.ReadFromJsonAsync<FamiliaDetalheResponse>())!.Membros.Should().HaveCount(2);
    }

    [Fact]
    public async Task AceitarConvite_ComContaDeOutroEmail_DeveSerRecusado()
    {
        using var client = _selfJwtFactory.CreateClient();
        var maria = await LoginAsync(client, "token-maria");
        var ana = await LoginAsync(client, "token-ana");
        var convite = await CriarConviteAsync(client, maria.AccessToken, "joao@example.com");

        var resposta = await AceitarConviteAsync(client, ana.AccessToken, convite.Token);

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await resposta.Content.ReadAsStringAsync()).Should().Contain("outro e-mail");
    }

    [Fact]
    public async Task RegenerarLinkConvite_DeveInvalidarTokenAnteriorEDevolverNovoSoNaResposta()
    {
        // UX-W-29: o token guardado é hash, então "copiar link" de convite pendente exige gerar outro.
        using var client = _selfJwtFactory.CreateClient();
        var maria = await LoginAsync(client, "token-maria");
        var convite = await CriarConviteAsync(client, maria.AccessToken, "regenerar@example.com");

        var resposta = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/familias/convites/{convite.Id}/regenerar-link",
            (object?)null, maria.AccessToken);

        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        var novo = (await resposta.Content.ReadFromJsonAsync<ConviteCriadoResponse>())!;
        novo.Id.Should().Be(convite.Id);
        novo.EmailConvidado.Should().Be("regenerar@example.com");
        novo.Token.Should().NotBeNullOrWhiteSpace().And.NotBe(convite.Token);
        novo.ExpiraEmUtc.Should().BeOnOrAfter(convite.ExpiraEmUtc);

        (await client.GetAsync($"/api/v1/familias/convites/{convite.Token}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var publico = await client.GetFromJsonAsync<ConviteDetalhePublicoResponse>($"/api/v1/familias/convites/{novo.Token}");
        publico!.Valido.Should().BeTrue();

        // A listagem da família continua sem token.
        var minha = await SendJsonAsync(client, HttpMethod.Get, "/api/v1/familias/minha", (object?)null, maria.AccessToken);
        var corpoMinha = await minha.Content.ReadAsStringAsync();
        corpoMinha.Should().NotContain(novo.Token).And.NotContain("\"token\"");

        // Auditoria: a troca fica registrada, sem o hash do token.
        using (var scope = _selfJwtFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var auditoria = await db.AuditTrailEntries.AsNoTracking()
                .Where(a => a.EntityName == "ConviteFamilia" && a.EntityId == convite.Id && a.Action == "Updated")
                .ToListAsync();
            var registro = auditoria.Should().ContainSingle().Subject;
            registro.ExecutedBy.Should().NotBe("system");
            registro.AfterJson.Should().Contain("TokenHash");
            var hashNovo = scope.ServiceProvider.GetRequiredService<ITokenService>().HashToken(novo.Token);
            registro.AfterJson.Should().NotContain(hashNovo);
        }
    }

    [Fact]
    public async Task RegenerarLinkConvite_DeOutraFamiliaOuRevogado_DeveRecusar()
    {
        using var client = _selfJwtFactory.CreateClient();
        var maria = await LoginAsync(client, "token-maria");
        var ana = await LoginAsync(client, "token-ana");
        var convite = await CriarConviteAsync(client, maria.AccessToken, "outro-regenerar@example.com");

        var deOutraFamilia = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/familias/convites/{convite.Id}/regenerar-link",
            (object?)null, ana.AccessToken);
        deOutraFamilia.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var inexistente = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/familias/convites/{Guid.NewGuid()}/regenerar-link",
            (object?)null, maria.AccessToken);
        inexistente.StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await SendJsonAsync(client, HttpMethod.Delete, $"/api/v1/familias/convites/{convite.Id}", (object?)null, maria.AccessToken))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        var revogado = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/familias/convites/{convite.Id}/regenerar-link",
            (object?)null, maria.AccessToken);
        revogado.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetAsync($"/api/v1/familias/convites/{convite.Token}")).StatusCode.Should().Be(HttpStatusCode.OK,
            "o link antigo continua existindo, mas inválido, porque nada foi regenerado");
    }

    [Fact]
    public async Task CriarConvite_ComPapelNumericoForaDoEnum_DeveRetornar400()
    {
        using var client = _selfJwtFactory.CreateClient();
        var maria = await LoginAsync(client, "token-maria");

        var resposta = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/familias/convites",
            new CriarConviteFamiliaRequest("joao@example.com", "7"), maria.AccessToken);

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task LoginGoogle_ComNonce_ValidaEAceitaUmaUnicaVez()
    {
        using var client = _selfJwtFactory.CreateClient();

        var divergente = await client.PostAsJsonAsync("/api/v1/auth/google", new GoogleLoginRequest("token-nonce", "outro-nonce"));
        divergente.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var valido = await client.PostAsJsonAsync("/api/v1/auth/google", new GoogleLoginRequest("token-nonce", "nonce-123"));
        valido.StatusCode.Should().Be(HttpStatusCode.OK);

        // O mesmo id_token (mesmo nonce) reapresentado é replay.
        var repetido = await client.PostAsJsonAsync("/api/v1/auth/google", new GoogleLoginRequest("token-nonce", "nonce-123"));
        repetido.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task LoginGoogle_EmailNaoVerificado_DeveRetornar401()
    {
        using var client = _selfJwtFactory.CreateClient();

        var resposta = await client.PostAsJsonAsync("/api/v1/auth/google", new GoogleLoginRequest("token-nao-verificado"));

        resposta.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Refresh_ReusoDeTokenJaTrocado_RevogaTodasAsSessoes()
    {
        using var client = _selfJwtFactory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/v1/auth/google", new GoogleLoginRequest("token-maria"));
        var antigo = GetRefreshTokenFromSetCookie(login)!;
        var rotacao = await client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(null));
        var atual = GetRefreshTokenFromSetCookie(rotacao)!;

        // Fora da janela de corrida entre abas: o token trocado há minutos reaparece.
        using (var scope = _selfJwtFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.RefreshTokens.Where(t => t.RevogadoEmUtc != null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevogadoEmUtc, DateTime.UtcNow.AddMinutes(-5)));
        }

        using var atacante = _selfJwtFactory.CreateClient();
        (await atacante.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(antigo)))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var dono = _selfJwtFactory.CreateClient();
        (await dono.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(atual)))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized, "o reuso revoga a família de sessões inteira");
    }

    [Fact]
    public async Task MembroRemovido_AccessTokenAntigoDeixaDeValer()
    {
        using var client = _selfJwtFactory.CreateClient();
        var maria = await LoginAsync(client, "token-maria");
        var joao = await LoginAsync(client, "token-joao");
        var convite = await CriarConviteAsync(client, maria.AccessToken, "joao@example.com");
        (await AceitarConviteAsync(client, joao.AccessToken, convite.Token)).StatusCode.Should().Be(HttpStatusCode.OK);
        var familiaDaMaria = await SendJsonAsync(client, HttpMethod.Get, "/api/v1/familias/minha", (object?)null, maria.AccessToken);
        var membroJoao = (await familiaDaMaria.Content.ReadFromJsonAsync<FamiliaDetalheResponse>())!.Membros
            .Single(m => m.UsuarioId == joao.Usuario.Id);
        var selecionar = await SendJsonAsync(client, HttpMethod.Post, $"/api/v1/familias/{maria.Usuario.Familia.Id}/selecionar",
            (object?)null, joao.AccessToken);
        var sessaoJoao = (await selecionar.Content.ReadFromJsonAsync<SelecionarFamiliaResponse>())!.Sessao;

        (await SendJsonAsync(client, HttpMethod.Get, "/api/v1/familias/minha", (object?)null, sessaoJoao.AccessToken))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendJsonAsync(client, HttpMethod.Delete, $"/api/v1/familias/membros/{membroJoao.Id}", (object?)null, maria.AccessToken))
            .IsSuccessStatusCode.Should().BeTrue();

        (await SendJsonAsync(client, HttpMethod.Get, "/api/v1/familias/minha", (object?)null, sessaoJoao.AccessToken))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Logout_ComOrigemDeOutroSite_DeveSerRecusado()
    {
        using var client = _selfJwtFactory.CreateClient();
        await LoginAsync(client, "token-maria");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout")
        {
            Content = JsonContent.Create(new LogoutRequest(null))
        };
        request.Headers.Add("Origin", "https://site-malicioso.example");
        var resposta = await client.SendAsync(request);

        resposta.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(null)))
            .StatusCode.Should().Be(HttpStatusCode.OK, "a sessão continua ativa");
    }

    [Fact]
    public async Task AceitarConvite_QuartaParticipacao_DeveFalharCom400()
    {
        using var client = _selfJwtFactory.CreateClient();

        var maria = await LoginAsync(client, "token-maria");
        var ana = await LoginAsync(client, "token-ana");
        var carla = await LoginAsync(client, "token-carla");
        var joao = await LoginAsync(client, "token-joao");

        var conviteMaria = await CriarConviteAsync(client, maria.AccessToken, "joao@example.com");
        var conviteAna = await CriarConviteAsync(client, ana.AccessToken, "joao@example.com");
        var conviteCarla = await CriarConviteAsync(client, carla.AccessToken, "joao@example.com");

        (await AceitarConviteAsync(client, joao.AccessToken, conviteMaria.Token)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await AceitarConviteAsync(client, joao.AccessToken, conviteAna.Token)).StatusCode.Should().Be(HttpStatusCode.OK);

        var quarta = await AceitarConviteAsync(client, joao.AccessToken, conviteCarla.Token);

        quarta.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var erro = await quarta.Content.ReadAsStringAsync();
        erro.Should().Contain("Limite máximo de 3 participações atingido");
    }

    [Fact]
    public async Task ListarFamiliasESelecionarAtiva_DeveEmitirNovaSessao()
    {
        using var client = _selfJwtFactory.CreateClient();

        var maria = await LoginAsync(client, "token-maria");
        var ana = await LoginAsync(client, "token-ana");
        var joao = await LoginAsync(client, "token-joao");

        var conviteMaria = await CriarConviteAsync(client, maria.AccessToken, "joao@example.com");
        var conviteAna = await CriarConviteAsync(client, ana.AccessToken, "joao@example.com");

        (await AceitarConviteAsync(client, joao.AccessToken, conviteMaria.Token)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await AceitarConviteAsync(client, joao.AccessToken, conviteAna.Token)).StatusCode.Should().Be(HttpStatusCode.OK);

        var loginJoaoResponse = await client.PostAsJsonAsync("/api/v1/auth/google", new GoogleLoginRequest("token-joao"));
        var refreshAntesDeSelecionar = GetRefreshTokenFromSetCookie(loginJoaoResponse);
        var joaoAtualizado = (await loginJoaoResponse.Content.ReadFromJsonAsync<AuthTokenResponse>())!;

        using var listarRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/familias");
        listarRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", joaoAtualizado.AccessToken);
        var listarResponse = await client.SendAsync(listarRequest);

        listarResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var familias = await listarResponse.Content.ReadFromJsonAsync<List<ParticipacaoFamiliaResponse>>();
        familias.Should().NotBeNull();
        familias!.Should().HaveCount(3);
        familias.Should().Contain(f => f.Id == joaoAtualizado.Usuario.Familia.Id && f.Ativa);

        var selecionarResponse = await SendJsonAsync(
            client,
            HttpMethod.Post,
            $"/api/v1/familias/{maria.Usuario.Familia.Id}/selecionar",
            body: (object?)null,
            joaoAtualizado.AccessToken);

        selecionarResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var sessao = await selecionarResponse.Content.ReadFromJsonAsync<SelecionarFamiliaResponse>();
        sessao.Should().NotBeNull();
        sessao!.Sessao.Usuario.Familia.Id.Should().Be(maria.Usuario.Familia.Id);
        sessao.Sessao.RefreshToken.Should().BeNullOrEmpty();
        GetRefreshTokenFromSetCookie(selecionarResponse).Should().NotBeNullOrWhiteSpace();

        using var minhaFamiliaRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/familias/minha");
        minhaFamiliaRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", sessao.Sessao.AccessToken);
        var minhaFamiliaResponse = await client.SendAsync(minhaFamiliaRequest);

        minhaFamiliaResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var familiaAtiva = await minhaFamiliaResponse.Content.ReadFromJsonAsync<FamiliaDetalheResponse>();
        familiaAtiva!.Id.Should().Be(maria.Usuario.Familia.Id);

        // SEG-25: trocar de workspace encerra a sessão anterior.
        using var outroCliente = _selfJwtFactory.CreateClient();
        (await outroCliente.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(refreshAntesDeSelecionar)))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Refresh_DeveRotacionarTokenEInvalidarAnterior()
    {
        using var client = _selfJwtFactory.CreateClient();

        var loginResponse = await client.PostAsJsonAsync("/api/v1/auth/google", new GoogleLoginRequest("token-maria"));
        loginResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var oldToken = GetRefreshTokenFromSetCookie(loginResponse);
        oldToken.Should().NotBeNullOrWhiteSpace();

        var refreshResponse = await client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(null));
        refreshResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var newToken = GetRefreshTokenFromSetCookie(refreshResponse);
        newToken.Should().NotBeNullOrWhiteSpace();
        newToken.Should().NotBe(oldToken);

        using var freshClient = _selfJwtFactory.CreateClient();
        var reuso = await freshClient.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(oldToken));
        reuso.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Logout_DeveRevogarRefreshToken()
    {
        using var client = _selfJwtFactory.CreateClient();
        var login = await LoginAsync(client, "token-maria");

        var logoutResponse = await client.PostAsJsonAsync(
            "/api/v1/auth/logout",
            new LogoutRequest(login.RefreshToken));

        logoutResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var refreshAposLogout = await client.PostAsJsonAsync(
            "/api/v1/auth/refresh",
            new RefreshTokenRequest(null));

        refreshAposLogout.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // R2-BE-30: a sessão (claim sid) revogada no logout derruba também o access token em uso.
    [Fact]
    public async Task Logout_AccessTokenDaSessaoDeixaDeValer()
    {
        using var client = _selfJwtFactory.CreateClient();
        var login = await LoginAsync(client, "token-maria");
        (await SendJsonAsync<object>(client, HttpMethod.Get, "/api/v1/familias/minha", null, login.AccessToken))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.PostAsJsonAsync("/api/v1/auth/logout", new LogoutRequest(null)))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await SendJsonAsync<object>(client, HttpMethod.Get, "/api/v1/familias/minha", null, login.AccessToken))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // R2-BE-30: a rotação do refresh token não derruba as requisições em andamento com o access
    // token anterior; passada a tolerância, só o token novo vale.
    [Fact]
    public async Task Refresh_AccessTokenAnteriorValeSoDuranteATolerancia()
    {
        using var client = _selfJwtFactory.CreateClient();
        var login = await LoginAsync(client, "token-maria");

        var refresh = await client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(null));
        var novo = (await refresh.Content.ReadFromJsonAsync<AuthTokenResponse>())!;

        (await SendJsonAsync<object>(client, HttpMethod.Get, "/api/v1/familias/minha", null, login.AccessToken))
            .StatusCode.Should().Be(HttpStatusCode.OK, "a troca acabou de acontecer");

        using (var scope = _selfJwtFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var haDoisMinutos = DateTime.UtcNow.AddMinutes(-2);
            await db.RefreshTokens.Where(t => t.RevogadoEmUtc != null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevogadoEmUtc, haDoisMinutos));
        }

        (await SendJsonAsync<object>(client, HttpMethod.Get, "/api/v1/familias/minha", null, login.AccessToken))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await SendJsonAsync<object>(client, HttpMethod.Get, "/api/v1/familias/minha", null, novo.AccessToken))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // R2-BE-20: convites pendentes têm teto por família.
    [Fact]
    public async Task CriarConvite_AlemDoTetoDePendentes_DeveRetornar400()
    {
        using var client = _selfJwtFactory.CreateClient();
        var login = await LoginAsync(client, "token-maria");
        for (var i = 0; i < FamiliaAppService.MaxConvitesPendentesPorFamilia; i++)
            await CriarConviteAsync(client, login.AccessToken, $"convidado{i}@example.com");

        var excedente = await SendJsonAsync(client, HttpMethod.Post, "/api/v1/familias/convites",
            new CriarConviteFamiliaRequest("mais-um@example.com", "Membro"), login.AccessToken);

        excedente.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static async Task<ConviteCriadoResponse> CriarConviteAsync(HttpClient client, string accessToken, string email)
    {
        var response = await SendJsonAsync(
            client,
            HttpMethod.Post,
            "/api/v1/familias/convites",
            new CriarConviteFamiliaRequest(email, "Membro"),
            accessToken);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<ConviteCriadoResponse>())!;
    }

    private static Task<HttpResponseMessage> AceitarConviteAsync(HttpClient client, string accessToken, string token) =>
        SendJsonAsync(client, HttpMethod.Post, $"/api/v1/familias/convites/{token}/aceitar", body: (object?)null, accessToken);

    private static string? GetRefreshTokenFromSetCookie(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var cookies)) return null;
        foreach (var cookie in cookies)
        {
            if (!cookie.StartsWith("refreshToken=", StringComparison.OrdinalIgnoreCase)) continue;
            var nameValue = cookie.Split(';')[0];
            var eq = nameValue.IndexOf('=');
            return eq >= 0 ? nameValue[(eq + 1)..] : null;
        }
        return null;
    }

    private static async Task<AuthTokenResponse> LoginAsync(HttpClient client, string idToken)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/google", new GoogleLoginRequest(idToken));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<AuthTokenResponse>())!;
    }

    private static async Task<HttpResponseMessage> SendJsonAsync<TBody>(
        HttpClient client,
        HttpMethod method,
        string url,
        TBody? body,
        string accessToken)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    private sealed class FakeGoogleTokenValidator : IGoogleTokenValidator
    {
        public Task<GoogleUserInfo> ValidateAsync(string idToken, CancellationToken cancellationToken)
        {
            return idToken switch
            {
                "token-maria" => Task.FromResult(
                    new GoogleUserInfo("google-sub-maria", "maria@example.com", "Maria", null)),
                "token-joao" => Task.FromResult(
                    new GoogleUserInfo("google-sub-joao", "joao@example.com", "Joao", null)),
                "token-ana" => Task.FromResult(
                    new GoogleUserInfo("google-sub-ana", "ana@example.com", "Ana", null)),
                "token-carla" => Task.FromResult(
                    new GoogleUserInfo("google-sub-carla", "carla@example.com", "Carla", null)),
                "token-nonce" => Task.FromResult(
                    new GoogleUserInfo("google-sub-nonce", "nonce@example.com", "Nonce", null,
                        Nonce: "nonce-123", ExpiraEmUtc: DateTime.UtcNow.AddHours(1))),
                "token-nao-verificado" => Task.FromResult(
                    new GoogleUserInfo("google-sub-nv", "nv@example.com", "Nao Verificado", null, EmailVerificado: false)),
                _ => throw new AuthenticationFailedException("Token Google inválido.")
            };
        }
    }
}


