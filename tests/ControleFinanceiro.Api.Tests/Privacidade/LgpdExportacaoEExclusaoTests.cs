using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common;
using ControleFinanceiro.Application.Privacidade;
using ControleFinanceiro.Contracts.Alertas;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.Infrastructure.Privacidade;
using ControleFinanceiro.SharedKernel.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControleFinanceiro.Api.Tests.Privacidade;

/// <summary>
/// LGPD (R2-BE-32, etapa 2): exportação dos dados (pessoal e da família), exclusão de conta e de
/// família com expurgo real, confirmação com reautenticação e isolamento entre famílias.
/// </summary>
public sealed class LgpdExportacaoEExclusaoTests : IAsyncLifetime
{
    private const string MarcadorMaria = "MARIA-LGPD";
    private const string MarcadorPedro = "PEDRO-LGPD";
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF");
    private static readonly DateOnly Hoje = DatasNegocio.Hoje;

    private HostVariasFamilias _host = null!;

    public async Task InitializeAsync() => _host = await HostVariasFamilias.CriarAsync();

    public async Task DisposeAsync() => await _host.DisposeAsync();

    // ─── Exportação ───────────────────────────────────────────────────────────

    [Fact]
    public async Task ExportacaoPessoal_TrazSoOsDadosDoProprioUsuario_EFicaAuditada()
    {
        var (maria, sessaoMaria) = await _host.EntrarAsync("maria");
        var (pedro, sessaoPedro) = await _host.EntrarAsync("pedro");
        await MontarFamiliaAsync(maria, sessaoMaria, MarcadorMaria);
        await MontarFamiliaAsync(pedro, sessaoPedro, MarcadorPedro);

        var resposta = await maria.GetAsync("/api/v1/privacidade/exportacao");

        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        resposta.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        resposta.Content.Headers.ContentDisposition!.FileName.Should().StartWith("meus-dados-");
        var texto = await resposta.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(texto);
        json.RootElement.GetProperty("usuario").GetProperty("email").GetString().Should().Be("maria@example.com");
        json.RootElement.GetProperty("familias").GetArrayLength().Should().Be(1);
        json.RootElement.GetProperty("inscricoesPush")[0].GetProperty("endpoint").GetString().Should().Contain(MarcadorMaria);
        json.RootElement.GetProperty("conversasAssistente")[0].GetProperty("mensagens")[0]
            .GetProperty("conteudo").GetString().Should().Contain(MarcadorMaria);
        json.RootElement.GetProperty("whatsapp").GetArrayLength().Should().Be(1);
        texto.Should().NotContain("pedro@example.com").And.NotContain(MarcadorPedro);
        texto.Should().NotContain("tokenHash").And.NotContain("p256dh");

        (await ContarAuditoriaAsync(PrivacidadeAppService.EventoExportacaoPessoal, sessaoMaria.Usuario.Id)).Should().Be(1);
        (await ContarAuditoriaAsync(PrivacidadeAppService.EventoExportacaoPessoal, sessaoPedro.Usuario.Id)).Should().Be(0);
    }

    [Fact]
    public async Task ExportacaoDaFamilia_ZipComDadosEAnexos_SemSegredosNemOutraFamilia()
    {
        var (maria, sessaoMaria) = await _host.EntrarAsync("maria");
        var (pedro, sessaoPedro) = await _host.EntrarAsync("pedro");
        await MontarFamiliaAsync(maria, sessaoMaria, MarcadorMaria);
        await MontarFamiliaAsync(pedro, sessaoPedro, MarcadorPedro);

        var resposta = await maria.GetAsync("/api/v1/privacidade/exportacao/familia");

        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        resposta.Content.Headers.ContentType!.MediaType.Should().Be("application/zip");
        using var zip = new ZipArchive(await resposta.Content.ReadAsStreamAsync(), ZipArchiveMode.Read);
        var arquivos = zip.Entries.ToDictionary(e => e.FullName, LerTexto);

        arquivos.Keys.Should().Contain(["manifesto.json", "dados/contas_pagar.json", "dados/pessoas.json", "dados/membros.json", "dados/api_keys.json"]);
        arquivos["dados/contas_pagar.json"].Should().Contain(MarcadorMaria);
        arquivos["dados/membros.json"].Should().Contain("maria@example.com");
        arquivos.Keys.Should().Contain(k => k.StartsWith("anexos/", StringComparison.Ordinal) && k.EndsWith("boleto.pdf", StringComparison.Ordinal));
        using (var manifesto = JsonDocument.Parse(arquivos["manifesto.json"]))
        {
            manifesto.RootElement.GetProperty("familia").GetProperty("id").GetGuid().Should().Be(sessaoMaria.Usuario.Familia.Id);
            manifesto.RootElement.GetProperty("tabelas").GetProperty("contas_pagar").GetInt32().Should().BeGreaterThan(0);
            manifesto.RootElement.GetProperty("anexos")[0].GetProperty("incluido").GetBoolean().Should().BeTrue();
        }

        var tudo = string.Join("\n", arquivos.Where(a => a.Key.EndsWith(".json", StringComparison.Ordinal)).Select(a => a.Value));
        tudo.Should().NotContain(MarcadorPedro).And.NotContain("pedro@example.com");
        tudo.Should().NotContain(sessaoPedro.Usuario.Familia.Id.ToString());
        tudo.Should().NotContain("keyHash").And.NotContain("tokenHash").And.NotContain("chaveProtegida");
        // Dados pessoais de cada membro ficam fora da exportação da família.
        arquivos.Keys.Should().NotContain(k => k.Contains("ai_conversas") || k.Contains("pushsubscriptions") || k.Contains("whatsapp_usuarios"));

        (await ContarAuditoriaAsync(PrivacidadeAppService.EventoExportacaoFamilia, sessaoMaria.Usuario.Familia.Id)).Should().Be(1);
    }

    [Theory]
    [InlineData("Membro")]
    [InlineData("Visualizador")]
    public async Task ExportacaoDaFamilia_SoAdministrador(string papel)
    {
        var (maria, sessao) = await _host.EntrarAsync("maria");
        var (outro, _) = await _host.EntrarNaFamiliaAsync(maria, sessao.Usuario.Familia.Id, "joao", papel);

        var familia = await outro.GetAsync("/api/v1/privacidade/exportacao/familia");
        var pessoal = await outro.GetAsync("/api/v1/privacidade/exportacao");

        familia.StatusCode.Should().Be(HttpStatusCode.Forbidden, await familia.Content.ReadAsStringAsync());
        pessoal.StatusCode.Should().Be(HttpStatusCode.OK, "cada membro exporta os próprios dados");
        (await pessoal.Content.ReadAsStringAsync()).Should().Contain("joao@example.com").And.NotContain("maria@example.com");
    }

    [Fact]
    public async Task Exportacao_ComApiKey_Recusa()
    {
        var (maria, _) = await _host.EntrarAsync("maria");
        var chave = await (await maria.PostAsJsonAsync("/api/v1/api-keys", new CriarApiKeyRequest("Integração")))
            .LerAsync<ApiKeyCriadaResponse>();
        using var integracao = _host.ClienteAnonimo();
        integracao.DefaultRequestHeaders.Add("X-Api-Key", chave.Key);

        (await integracao.GetAsync("/api/v1/privacidade/exportacao")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await integracao.GetAsync("/api/v1/privacidade/exportacao/familia")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await integracao.PostAsJsonAsync("/api/v1/privacidade/exclusao-familia", new ExcluirFamiliaRequest("x")))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Exportacao_SemLogin_Retorna401()
    {
        using var anonimo = _host.ClienteAnonimo();

        (await anonimo.GetAsync("/api/v1/privacidade/exportacao")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonimo.GetAsync("/api/v1/privacidade/exportacao/familia")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ─── Exclusão de conta ────────────────────────────────────────────────────

    [Theory]
    [InlineData("outro@example.com", "token-maria", HttpStatusCode.BadRequest)]
    [InlineData("maria@example.com", null, HttpStatusCode.BadRequest)]
    [InlineData("maria@example.com", "token-pedro", HttpStatusCode.Forbidden)]
    [InlineData("maria@example.com", "token-antigo-maria", HttpStatusCode.BadRequest)]
    [InlineData("maria@example.com", "invalido", HttpStatusCode.Unauthorized)]
    public async Task ExclusaoDeConta_SemConfirmacaoOuReautenticacaoValida_NaoApagaNada(
        string confirmacao, string? idToken, HttpStatusCode esperado)
    {
        var (maria, sessao) = await _host.EntrarAsync("maria");
        await _host.EntrarAsync("pedro");
        await MontarFamiliaAsync(maria, sessao, MarcadorMaria);
        var antes = await ContarLinhasDaFamiliaAsync(sessao.Usuario.Familia.Id);

        var resposta = await maria.PostAsJsonAsync("/api/v1/privacidade/exclusao-conta", new ExcluirContaRequest(confirmacao, idToken));

        resposta.StatusCode.Should().Be(esperado, await resposta.Content.ReadAsStringAsync());
        (await ContarLinhasDaFamiliaAsync(sessao.Usuario.Familia.Id)).Should().BeEquivalentTo(antes);
        (await maria.GetAsync("/api/v1/familias/minha")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ExclusaoDeConta_UltimoMembro_ExpurgaAFamiliaInteira_ESoEla()
    {
        var (maria, sessaoMaria) = await _host.EntrarAsync("maria");
        var (pedro, sessaoPedro) = await _host.EntrarAsync("pedro");
        var familiaMaria = sessaoMaria.Usuario.Familia.Id;
        var familiaPedro = sessaoPedro.Usuario.Familia.Id;
        await MontarFamiliaAsync(maria, sessaoMaria, MarcadorMaria);
        await MontarFamiliaAsync(pedro, sessaoPedro, MarcadorPedro);
        // Pedro foi convidado por Maria e ainda não aceitou: o convite guarda o e-mail dele.
        (await maria.PostAsJsonAsync("/api/v1/familias/convites",
            new ControleFinanceiro.Contracts.Familias.CriarConviteFamiliaRequest("pedro@example.com", "Membro"))).EnsureSuccessStatusCode();
        var linhasPedroAntes = await ContarLinhasDaFamiliaAsync(familiaPedro);
        (await ContarLinhasDaFamiliaAsync(familiaMaria)).Values.Sum().Should().BeGreaterThan(20);
        (await ContarAuditoriaComConteudoAsync(familiaMaria)).Should().BeGreaterThan(0);

        var resposta = await maria.PostAsJsonAsync("/api/v1/privacidade/exclusao-conta",
            new ExcluirContaRequest(" Maria@Example.com ", "token-maria"));

        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        var resultado = await resposta.LerAsync<ExclusaoDadosResponse>();
        resultado.Should().Be(new ExclusaoDadosResponse(true, 1, 0));

        // Nenhuma tabela guarda linha da família de Maria; a de Pedro continua igual.
        (await ContarLinhasDaFamiliaAsync(familiaMaria)).Where(t => t.Value > 0).Should().BeEmpty();
        (await ContarLinhasDaFamiliaAsync(familiaPedro)).Should().BeEquivalentTo(linhasPedroAntes);
        (await pedro.GetAsync("/api/v1/contas-pagar")).StatusCode.Should().Be(HttpStatusCode.OK);

        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Familias.AnyAsync(f => f.Id == familiaMaria)).Should().BeFalse();
            var usuario = await db.Usuarios.AsNoTracking().SingleAsync(u => u.Id == sessaoMaria.Usuario.Id);
            usuario.Ativo.Should().BeFalse();
            usuario.Email.Should().EndWith("@anonimizado.local");
            usuario.GoogleSubject.Should().NotContain("maria");
            (await db.RefreshTokens.AnyAsync(t => t.UsuarioId == usuario.Id && t.RevogadoEmUtc == null)).Should().BeFalse();
            (await db.AiMensagens.AnyAsync(m => m.Conteudo.Contains(MarcadorMaria))).Should().BeFalse();
            (await db.AlertasDigitaisEnviados.AnyAsync(a => a.UsuarioId == usuario.Id)).Should().BeFalse();
            (await db.AlertasWhatsappEnviados.AnyAsync(a => a.Telefone == Telefone(MarcadorMaria))).Should().BeFalse();

            // Auditoria: fica a linha, sem autor identificável e sem conteúdo.
            var trilha = await db.AuditTrailEntries.AsNoTracking()
                .Where(a => a.FamiliaId == familiaMaria || a.EntityId == usuario.Id).ToListAsync();
            trilha.Should().NotBeEmpty();
            trilha.Where(a => a.EntityName != PrivacidadeAppService.EventoExclusaoConta)
                .Should().OnlyContain(a => a.BeforeJson == null && a.AfterJson == null);
            (await db.AuditTrailEntries.AnyAsync(a => a.ExecutedBy == "maria@example.com")).Should().BeFalse();
            (await db.AuditTrailEntries.AnyAsync(a =>
                (a.AfterJson != null && a.AfterJson.Contains("maria@example.com"))
                || (a.BeforeJson != null && a.BeforeJson.Contains("maria@example.com")))).Should().BeFalse();
            (await db.AuditTrailEntries.AnyAsync(a => a.ExecutedBy == "pedro@example.com" && a.AfterJson != null)).Should().BeTrue();
        }

        // A sessão antiga caiu e o mesmo login do Google começa uma conta nova, vazia.
        (await maria.GetAsync("/api/v1/familias/minha")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var (mariaDeNovo, novaSessao) = await _host.EntrarAsync("maria");
        novaSessao.Usuario.Id.Should().NotBe(sessaoMaria.Usuario.Id);
        novaSessao.Usuario.Familia.Id.Should().NotBe(familiaMaria);
        var contas = await mariaDeNovo.GetStringAsync("/api/v1/contas-pagar");
        contas.Should().NotContain(MarcadorMaria);
    }

    [Fact]
    public async Task ExclusaoDeConta_MembroDeFamiliaCompartilhada_SaiSemApagarAFamilia()
    {
        var (maria, sessaoMaria) = await _host.EntrarAsync("maria");
        var familia = sessaoMaria.Usuario.Familia.Id;
        await MontarFamiliaAsync(maria, sessaoMaria, MarcadorMaria);
        var (joao, sessaoJoao) = await _host.EntrarNaFamiliaAsync(maria, familia, "joao", "Membro");
        var antes = (await ContarLinhasDaFamiliaAsync(familia)).Where(t => t.Key != "membros_familia" && t.Key != "convites_familia")
            .ToDictionary(t => t.Key, t => t.Value);

        var resposta = await joao.PostAsJsonAsync("/api/v1/privacidade/exclusao-conta",
            new ExcluirContaRequest("joao@example.com", "token-joao"));

        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        (await resposta.LerAsync<ExclusaoDadosResponse>()).FamiliasExpurgadas.Should().Be(1, "a família própria do João, criada no primeiro login, ficou sem membros");
        var depois = (await ContarLinhasDaFamiliaAsync(familia)).Where(t => t.Key != "membros_familia" && t.Key != "convites_familia")
            .ToDictionary(t => t.Key, t => t.Value);
        depois.Should().BeEquivalentTo(antes);
        (await maria.GetAsync("/api/v1/contas-pagar")).StatusCode.Should().Be(HttpStatusCode.OK);
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.MembrosFamilia.AnyAsync(m => m.UsuarioId == sessaoJoao.Usuario.Id)).Should().BeFalse();
        (await db.ConvitesFamilia.AnyAsync(c => c.EmailConvidado == "joao@example.com")).Should().BeFalse();
    }

    [Fact]
    public async Task ExclusaoDeConta_UnicoAdministradorComOutrosMembros_Retorna422()
    {
        var (maria, sessao) = await _host.EntrarAsync("maria");
        await _host.EntrarNaFamiliaAsync(maria, sessao.Usuario.Familia.Id, "joao", "Membro");

        var resposta = await maria.PostAsJsonAsync("/api/v1/privacidade/exclusao-conta",
            new ExcluirContaRequest("maria@example.com", "token-maria"));

        resposta.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await resposta.Content.ReadAsStringAsync());
        (await maria.GetAsync("/api/v1/familias/minha")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ─── Exclusão de família ──────────────────────────────────────────────────

    [Fact]
    public async Task ExclusaoDeFamilia_SoAdministradorComNomeExato_ExpurgaEDerrubaOsMembros()
    {
        var (maria, sessaoMaria) = await _host.EntrarAsync("maria");
        var (pedro, sessaoPedro) = await _host.EntrarAsync("pedro");
        var familia = sessaoMaria.Usuario.Familia.Id;
        await MontarFamiliaAsync(maria, sessaoMaria, MarcadorMaria);
        await MontarFamiliaAsync(pedro, sessaoPedro, MarcadorPedro);
        var (joao, sessaoJoao) = await _host.EntrarNaFamiliaAsync(maria, familia, "joao", "Membro");
        var linhasPedro = await ContarLinhasDaFamiliaAsync(sessaoPedro.Usuario.Familia.Id);
        var nome = sessaoMaria.Usuario.Familia.Nome;

        var membro = await joao.PostAsJsonAsync("/api/v1/privacidade/exclusao-familia", new ExcluirFamiliaRequest(nome, "token-joao"));
        var nomeErrado = await maria.PostAsJsonAsync("/api/v1/privacidade/exclusao-familia", new ExcluirFamiliaRequest("outro nome", "token-maria"));
        var semGoogle = await maria.PostAsJsonAsync("/api/v1/privacidade/exclusao-familia", new ExcluirFamiliaRequest(nome));
        var outraFamilia = await pedro.PostAsJsonAsync("/api/v1/privacidade/exclusao-familia", new ExcluirFamiliaRequest(nome, "token-pedro"));

        membro.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        nomeErrado.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        semGoogle.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        outraFamilia.StatusCode.Should().Be(HttpStatusCode.BadRequest, "o nome da família de Maria não confirma a exclusão da família de Pedro");
        (await ContarLinhasDaFamiliaAsync(familia)).Values.Sum().Should().BeGreaterThan(20);

        var resposta = await maria.PostAsJsonAsync("/api/v1/privacidade/exclusao-familia", new ExcluirFamiliaRequest(nome, "token-maria"));

        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        (await resposta.LerAsync<ExclusaoDadosResponse>()).Should().Be(new ExclusaoDadosResponse(false, 1, 0));
        (await ContarLinhasDaFamiliaAsync(familia)).Where(t => t.Value > 0).Should().BeEmpty();
        (await ContarLinhasDaFamiliaAsync(sessaoPedro.Usuario.Familia.Id)).Should().BeEquivalentTo(linhasPedro);
        (await maria.GetAsync("/api/v1/contas-pagar")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await joao.GetAsync("/api/v1/contas-pagar")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // As contas de usuário continuam: Maria entra de novo e recebe um espaço novo.
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.Usuarios.AsNoTracking().SingleAsync(u => u.Id == sessaoMaria.Usuario.Id)).Ativo.Should().BeTrue();
        (await db.Usuarios.AsNoTracking().SingleAsync(u => u.Id == sessaoJoao.Usuario.Id)).Ativo.Should().BeTrue();
        var (_, novaSessao) = await _host.EntrarAsync("maria");
        novaSessao.Usuario.Id.Should().Be(sessaoMaria.Usuario.Id);
        novaSessao.Usuario.Familia.Id.Should().NotBe(familia);
    }

    // ─── Familia.Ativa ────────────────────────────────────────────────────────

    [Fact]
    public async Task FamiliaDesativada_NaoEntraEmJobsNemLoginNemApiKey_EALimpezaExpurga()
    {
        var (maria, sessaoMaria) = await _host.EntrarAsync("maria");
        var (pedro, sessaoPedro) = await _host.EntrarAsync("pedro");
        var familia = sessaoMaria.Usuario.Familia.Id;
        await MontarFamiliaAsync(maria, sessaoMaria, MarcadorMaria);
        await MontarFamiliaAsync(pedro, sessaoPedro, MarcadorPedro);
        var chave = await (await maria.PostAsJsonAsync("/api/v1/api-keys", new CriarApiKeyRequest("Robô")))
            .LerAsync<ApiKeyCriadaResponse>();
        using var integracao = _host.ClienteAnonimo();
        integracao.DefaultRequestHeaders.Add("X-Api-Key", chave.Key);
        (await integracao.GetAsync("/api/v1/contas-pagar")).StatusCode.Should().Be(HttpStatusCode.OK);

        // Família excluída pelo fluxo novo cujo expurgo não rodou (ex.: falha no expurgo imediato).
        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Familias.SingleAsync(f => f.Id == familia)).Desativar(DateTime.UtcNow);
            await db.SaveChangesAsync();
        }

        var visitadas = new List<Guid>();
        await WorkspaceJobRunner.RunAsync<AppDbContext>(
            _host.Services.GetRequiredService<IServiceScopeFactory>(),
            (db, _) =>
            {
                visitadas.Add(db.WorkspaceCorrente!.Value);
                return Task.CompletedTask;
            },
            NullLogger.Instance,
            CancellationToken.None);
        visitadas.Should().Contain(sessaoPedro.Usuario.Familia.Id).And.NotContain(familia);

        (await integracao.GetAsync("/api/v1/contas-pagar")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await maria.GetAsync("/api/v1/contas-pagar")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var (_, novaSessao) = await _host.EntrarAsync("maria");
        novaSessao.Usuario.Familia.Id.Should().NotBe(familia, "o login não devolve uma família desativada");

        using (var scope = _host.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<LimpezaPeriodicaService>().ExecutarAsync(CancellationToken.None);
        }

        (await ContarLinhasDaFamiliaAsync(familia)).Where(t => t.Value > 0).Should().BeEmpty();
        (await ContarLinhasDaFamiliaAsync(sessaoPedro.Usuario.Familia.Id)).Values.Sum().Should().BeGreaterThan(20);
        using var verificacao = _host.Services.CreateScope();
        (await verificacao.ServiceProvider.GetRequiredService<AppDbContext>().Familias.AnyAsync(f => f.Id == familia)).Should().BeFalse();
    }

    [Fact]
    public async Task FamiliaDesativadaAntesDoExpurgoExistir_SemDataDeDesativacao_ALimpezaNaoApaga()
    {
        var (maria, sessaoMaria) = await _host.EntrarAsync("maria");
        var familia = sessaoMaria.Usuario.Familia.Id;
        await MontarFamiliaAsync(maria, sessaoMaria, MarcadorMaria);
        var linhasAntes = (await ContarLinhasDaFamiliaAsync(familia)).Values.Sum();
        linhasAntes.Should().BeGreaterThan(20);

        // Estado deixado pela versão anterior: inativa, sem data de desativação.
        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE familias SET \"Ativa\" = false, \"DesativadaEmUtc\" = NULL WHERE \"Id\" = {familia}");
        }

        using (var scope = _host.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<LimpezaPeriodicaService>().ExecutarAsync(CancellationToken.None);
        }

        (await ContarLinhasDaFamiliaAsync(familia)).Values.Sum().Should().Be(linhasAntes);
        using var verificacao = _host.Services.CreateScope();
        (await verificacao.ServiceProvider.GetRequiredService<AppDbContext>().Familias.AnyAsync(f => f.Id == familia)).Should().BeTrue();
        (await maria.GetAsync("/api/v1/contas-pagar")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Expurgo_RecusaFamiliaAtiva()
    {
        var (_, sessao) = await _host.EntrarAsync("maria");
        using var scope = _host.Services.CreateScope();
        var dados = scope.ServiceProvider.GetRequiredService<IDadosFamilia>();

        var ativa = () => dados.ExpurgarAsync(sessao.Usuario.Familia.Id, CancellationToken.None);
        var vazia = () => dados.ExpurgarAsync(Guid.Empty, CancellationToken.None);

        await ativa.Should().ThrowAsync<InvalidOperationException>();
        await vazia.Should().ThrowAsync<ArgumentException>();
    }

    // ─── Apoio ────────────────────────────────────────────────────────────────

    private static string Telefone(string marcador) => marcador == MarcadorMaria ? "5511911110001" : "5511922220002";

    private static string LerTexto(ZipArchiveEntry entrada)
    {
        using var leitor = new StreamReader(entrada.Open(), Encoding.UTF8);
        return leitor.ReadToEnd();
    }

    /// <summary>Cadastros, contas (com recorrência e cartão), transferência, anexo, API key, push e dados pessoais.</summary>
    private async Task MontarFamiliaAsync(HttpClient cliente, AuthTokenResponse sessao, string marcador)
    {
        var fixture = await FinancialFixtureSeed.CreateAsync(cliente);
        var inicio = new DateOnly(Hoje.Year, Hoje.Month, 15);
        var conta = await cliente.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(
            fixture, 120m, inicio, inicio, $"{marcador} assinatura",
            recorrencia: new ControleFinanceiro.Contracts.Financeiro.Common.RecorrenciaConfigRequest(
                ControleFinanceiro.Contracts.Financeiro.Common.TipoPeriodicidadeRecorrencia.Mensal,
                ControleFinanceiro.Contracts.Financeiro.Common.TipoDiaRecorrencia.DiaFixo, 15, inicio, null, true, null)));
        await cliente.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(
            fixture, 80m, Hoje, Hoje.AddDays(20), $"{marcador} compra no cartão",
            formaPagamentoId: fixture.FormaPagamentoCartaoId, cartaoId: fixture.CartaoId));
        var destino = await cliente.CriarContaBancariaAsync("Reserva");
        (await cliente.EnviarAsync("/api/v1/transferencias",
            new ControleFinanceiro.Contracts.Financeiro.Transferencias.CriarTransferenciaRequest(
                fixture.ContaBancariaId, destino, 10m, Hoje, $"{marcador} transferência"))).EnsureSuccessStatusCode();

        var arquivo = new ByteArrayContent(Pdf);
        arquivo.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        using var formulario = new MultipartFormDataContent { { arquivo, "arquivo", "boleto.pdf" } };
        (await cliente.PostAsync($"/api/v1/anexos/contas-pagar/{conta.Id}", formulario)).EnsureSuccessStatusCode();

        (await cliente.PostAsJsonAsync("/api/v1/api-keys", new CriarApiKeyRequest($"{marcador} integração"))).EnsureSuccessStatusCode();
        (await cliente.PostAsJsonAsync("/api/v1/alertas/push/subscriptions",
            new RegistrarPushSubscriptionRequest($"https://push.example.com/{marcador}", "p256dh-chave", "auth-segredo"))).EnsureSuccessStatusCode();

        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var familiaId = sessao.Usuario.Familia.Id;
        db.DefinirWorkspaceCorrente(familiaId);
        var conversa = AiConversa.Criar(familiaId, sessao.Usuario.Id, CanalAi.Web);
        db.AiConversas.Add(conversa);
        db.AiMensagens.Add(AiMensagem.Criar(conversa.Id, "user", $"{marcador} quanto gastei?"));
        db.WhatsappUsuarios.Add(WhatsappUsuario.Criar(familiaId, sessao.Usuario.Id, Telefone(marcador)));
        db.ConfiguracoesNotificacao.Add(ConfiguracaoNotificacao.CriarPadrao(familiaId, sessao.Usuario.Id));
        db.AlertasDigitaisEnviados.Add(AlertaDigitalEnviado.Registrar(sessao.Usuario.Id, "push", "vencimento", $"{marcador}-1", Hoje));
        db.AlertasWhatsappEnviados.Add(AlertaWhatsappEnviado.Registrar(Telefone(marcador), "vencimento", $"{marcador}-1", Hoje));
        await db.SaveChangesAsync();
    }

    /// <summary>Linhas por tabela com o FamiliaId dado, em todas as tabelas do modelo que têm a coluna.</summary>
    private async Task<Dictionary<string, int>> ContarLinhasDaFamiliaAsync(Guid familiaId)
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contagem = new Dictionary<string, int>();
        foreach (var entidade in db.Model.GetEntityTypes()
            .Where(e => e.FindProperty(nameof(ITenantEntity.FamiliaId))?.ClrType == typeof(Guid) && e.GetTableName() is not null))
        {
            var tabela = entidade.GetTableName()!;
#pragma warning disable EF1002 // nome da tabela vem do modelo do EF.
            contagem[tabela.ToLowerInvariant()] = await db.Database
                .SqlQueryRaw<int>($"SELECT COUNT(*) AS \"Value\" FROM \"{tabela}\" WHERE \"FamiliaId\" = {{0}}", familiaId)
                .SingleAsync();
#pragma warning restore EF1002
        }

        contagem.Should().HaveCountGreaterThan(35, "o expurgo e esta contagem valem para todas as tabelas com FamiliaId");
        return contagem;
    }

    private async Task<int> ContarAuditoriaAsync(string evento, Guid entidadeId)
    {
        using var scope = _host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditTrailEntries
            .CountAsync(a => a.EntityName == evento && a.EntityId == entidadeId);
    }

    private async Task<int> ContarAuditoriaComConteudoAsync(Guid familiaId)
    {
        using var scope = _host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditTrailEntries
            .CountAsync(a => a.FamiliaId == familiaId && a.AfterJson != null);
    }
}
