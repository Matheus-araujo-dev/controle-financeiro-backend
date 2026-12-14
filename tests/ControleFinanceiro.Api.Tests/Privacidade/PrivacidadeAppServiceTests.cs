using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Privacidade;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.Infrastructure.Privacidade;

namespace ControleFinanceiro.Api.Tests.Privacidade;

public sealed class PrivacidadeAppServiceTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory = factory;

    // ─── Fakes ────────────────────────────────────────────────────────────────

    private sealed class FakeCurrentUser(string? userId) : ICurrentUser
    {
        public bool IsAuthenticated => userId is not null;
        public string? UserId => userId;
        public string? UserEmail => null;
        public Guid? WorkspaceId => null;
        public Guid? FamiliaId => null;
        public string? Papel => "Administrador";
    }

    private sealed class FakeClock(DateTime utcNow) : IClock
    {
        public DateTime UtcNow => utcNow;
    }

    // ─── Helper ───────────────────────────────────────────────────────────────

    private static ServicoDeTeste CriarServico(IAppDbContext db, string? userId = null)
    {
        var contexto = (AppDbContext)db;
        var clock = new FakeClock(DateTime.UtcNow);
        var servico = new PrivacidadeAppService(
            db,
            new FakeCurrentUser(userId),
            clock,
            googleTokenValidator: null!,
            new DadosFamilia(contexto),
            new AuditoriaPrivacidade(contexto, clock),
            arquivosAnexos: null!,
            new AtomicOperation(contexto),
            NullLogger<PrivacidadeAppService>.Instance);
        return new ServicoDeTeste(servico, db, userId);
    }

    /// <summary>Preenche a confirmação digitada (o e-mail da conta), como a tela faz.</summary>
    private sealed class ServicoDeTeste(PrivacidadeAppService servico, IAppDbContext db, string? userId)
    {
        public async Task SolicitarEsquecimentoAsync(CancellationToken cancellationToken)
        {
            var email = Guid.TryParse(userId, out var id)
                ? await db.Usuarios.AsNoTracking().Where(u => u.Id == id).Select(u => u.Email).SingleOrDefaultAsync(cancellationToken)
                : null;
            await servico.SolicitarEsquecimentoAsync(
                new ControleFinanceiro.Contracts.Auth.ExcluirContaRequest(email ?? "sem-conta@example.com"),
                exigirReautenticacao: false,
                cancellationToken);
        }
    }

    // ─── Testes ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task SolicitarEsquecimentoAsync_UsuarioNaoAutenticado_LancaUnauthorized()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var servico = CriarServico(db, userId: null);

        var act = async () => await servico.SolicitarEsquecimentoAsync(CancellationToken.None);
        await act.Should().ThrowAsync<UnauthorizedAccessException>().WithMessage("*autenticado*");
    }

    [Fact]
    public async Task SolicitarEsquecimentoAsync_UserIdInvalido_LancaUnauthorized()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var servico = CriarServico(db, userId: "nao-e-um-guid");

        var act = async () => await servico.SolicitarEsquecimentoAsync(CancellationToken.None);
        await act.Should().ThrowAsync<UnauthorizedAccessException>().WithMessage("*inválido*");
    }

    [Fact]
    public async Task SolicitarEsquecimentoAsync_UsuarioNaoEncontrado_LancaInvalidOperation()
    {
        await _factory.ResetDatabaseAsync();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var servico = CriarServico(db, userId: Guid.NewGuid().ToString());

        var act = async () => await servico.SolicitarEsquecimentoAsync(CancellationToken.None);
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*não encontrado*");
    }

    [Fact]
    public async Task SolicitarEsquecimentoAsync_UsuarioValido_AnomimizaEmailENome()
    {
        await _factory.ResetDatabaseAsync();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var usuario = Usuario.Criar("sub-lgpd-test", "real-email@example.com", "Nome Real", null);
        db.Usuarios.Add(usuario);
        await db.SaveChangesAsync(CancellationToken.None);

        var servico = CriarServico(db, userId: usuario.Id.ToString());
        await servico.SolicitarEsquecimentoAsync(CancellationToken.None);

        var usuarioAtualizado = await db.Usuarios.AsNoTracking()
            .SingleAsync(u => u.Id == usuario.Id, CancellationToken.None);

        usuarioAtualizado.Email.Should().Contain("anonimizado.local");
        usuarioAtualizado.Email.Should().NotContain("real-email");
        usuarioAtualizado.Nome.Should().Be("Usuário Removido");
        usuarioAtualizado.Ativo.Should().BeFalse();
    }

    [Fact]
    public async Task SolicitarEsquecimentoAsync_ComRefreshTokensAtivos_RevogaTodos()
    {
        await _factory.ResetDatabaseAsync();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var usuario = Usuario.Criar("sub-tokens-test", "tokens@example.com", "Com Tokens", null);
        db.Usuarios.Add(usuario);

        var expira = DateTime.UtcNow.AddDays(30);
        var token1 = RefreshToken.Criar(usuario.Id, "hash-1", expira);
        var token2 = RefreshToken.Criar(usuario.Id, "hash-2", expira);
        db.RefreshTokens.AddRange(token1, token2);

        await db.SaveChangesAsync(CancellationToken.None);

        var servico = CriarServico(db, userId: usuario.Id.ToString());
        await servico.SolicitarEsquecimentoAsync(CancellationToken.None);

        var tokens = await db.RefreshTokens.AsNoTracking()
            .Where(t => t.UsuarioId == usuario.Id)
            .ToListAsync(CancellationToken.None);

        tokens.Should().HaveCount(2);
        tokens.All(t => t.RevogadoEmUtc.HasValue).Should().BeTrue();
    }

    [Fact]
    public async Task SolicitarEsquecimentoAsync_NaoAfetaOutrosUsuarios()
    {
        await _factory.ResetDatabaseAsync();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var usuarioAlvo = Usuario.Criar("sub-alvo", "alvo@example.com", "Usuário Alvo", null);
        var usuarioOutro = Usuario.Criar("sub-outro", "outro@example.com", "Usuário Outro", null);
        db.Usuarios.AddRange(usuarioAlvo, usuarioOutro);
        await db.SaveChangesAsync(CancellationToken.None);

        var servico = CriarServico(db, userId: usuarioAlvo.Id.ToString());
        await servico.SolicitarEsquecimentoAsync(CancellationToken.None);

        var outro = await db.Usuarios.AsNoTracking()
            .SingleAsync(u => u.Id == usuarioOutro.Id, CancellationToken.None);

        outro.Email.Should().Be("outro@example.com");
        outro.Nome.Should().Be("Usuário Outro");
        outro.Ativo.Should().BeTrue();
    }

    [Fact]
    public async Task SolicitarEsquecimentoAsync_ComWhatsappVinculado_RemoveWhatsapp()
    {
        await _factory.ResetDatabaseAsync();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var familia = await CriarFamiliaMinimAsync(db);
        var usuario = Usuario.Criar("sub-wpp-test", "wpp@example.com", "Com WhatsApp", null);
        usuario.DefinirFamiliaAtiva(familia);
        db.Usuarios.Add(usuario);

        var wpp = WhatsappUsuario.Criar(familia, usuario.Id, "5531988880000");
        db.WhatsappUsuarios.Add(wpp);

        await db.SaveChangesAsync(CancellationToken.None);

        var servico = CriarServico(db, userId: usuario.Id.ToString());
        await servico.SolicitarEsquecimentoAsync(CancellationToken.None);

        var wppRestante = await db.WhatsappUsuarios.AsNoTracking()
            .Where(w => w.UsuarioId == usuario.Id)
            .ToListAsync(CancellationToken.None);

        wppRestante.Should().BeEmpty();
    }

    [Fact]
    public async Task SolicitarEsquecimentoAsync_DoisUsuarios_AmbosAnonimizadosSemViolarIndiceUnico()
    {
        // LOG-04: todo anonimizado recebia GoogleSubject vazio e o segundo violava o índice único.
        await _factory.ResetDatabaseAsync();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var primeiro = Usuario.Criar("sub-um", "um@example.com", "Um", null);
        var segundo = Usuario.Criar("sub-dois", "dois@example.com", "Dois", null);
        db.Usuarios.AddRange(primeiro, segundo);
        await db.SaveChangesAsync(CancellationToken.None);

        await CriarServico(db, primeiro.Id.ToString()).SolicitarEsquecimentoAsync(CancellationToken.None);
        await CriarServico(db, segundo.Id.ToString()).SolicitarEsquecimentoAsync(CancellationToken.None);

        var anonimizados = await db.Usuarios.AsNoTracking()
            .Where(u => u.Id == primeiro.Id || u.Id == segundo.Id)
            .ToListAsync(CancellationToken.None);

        anonimizados.Should().HaveCount(2).And.OnlyContain(u => !u.Ativo);
        anonimizados.Select(u => u.GoogleSubject).Should().OnlyHaveUniqueItems()
            .And.NotContain(["sub-um", "sub-dois"]);
    }

    [Fact]
    public async Task SolicitarEsquecimentoAsync_UnicoMembro_RemoveParticipacaoEExpurgaAFamilia()
    {
        await _factory.ResetDatabaseAsync();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var usuario = Usuario.Criar("sub-solo", "solo@example.com", "Solo", null);
        var familia = Domain.Identidade.Familia.Criar("Família Solo");
        familia.AdicionarMembro(usuario.Id, PapelFamilia.Administrador);
        usuario.DefinirFamiliaAtiva(familia.Id);
        db.Usuarios.Add(usuario);
        db.Familias.Add(familia);
        db.ApiKeys.Add(ApiKey.Criar("Integração", "hash-solo", "cf_solo", familia.Id));
        db.PushSubscriptions.Add(PushSubscription.Registrar(familia.Id, usuario.Id, "https://push.example.com/x", "p256dh", "auth"));
        db.ConfiguracoesNotificacao.Add(ConfiguracaoNotificacao.CriarPadrao(familia.Id, usuario.Id));
        db.AiConversas.Add(AiConversa.Criar(familia.Id, usuario.Id, CanalAi.Web));
        await db.SaveChangesAsync(CancellationToken.None);

        await CriarServico(db, usuario.Id.ToString()).SolicitarEsquecimentoAsync(CancellationToken.None);

        (await db.MembrosFamilia.AsNoTracking().AnyAsync(m => m.UsuarioId == usuario.Id)).Should().BeFalse();
        // Etapa 2 (LGPD): a família que ficou sem membros é expurgada, não só desativada.
        (await db.Familias.AsNoTracking().AnyAsync(f => f.Id == familia.Id)).Should().BeFalse();
        (await db.ApiKeys.AsNoTracking().AnyAsync(k => k.FamiliaId == familia.Id)).Should().BeFalse();
        (await db.PushSubscriptions.IgnoreQueryFilters().AsNoTracking().AnyAsync(p => p.UsuarioId == usuario.Id)).Should().BeFalse();
        (await db.ConfiguracoesNotificacao.IgnoreQueryFilters().AsNoTracking().AnyAsync(c => c.UsuarioId == usuario.Id)).Should().BeFalse();
        (await db.AiConversas.IgnoreQueryFilters().AsNoTracking().AnyAsync(c => c.UsuarioId == usuario.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task SolicitarEsquecimentoAsync_FamiliaCompartilhada_RemoveSoAParticipacao()
    {
        await _factory.ResetDatabaseAsync();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var admin = Usuario.Criar("sub-admin", "admin@example.com", "Admin", null);
        var membro = Usuario.Criar("sub-membro", "membro@example.com", "Membro", null);
        var familia = Domain.Identidade.Familia.Criar("Família Compartilhada");
        familia.AdicionarMembro(admin.Id, PapelFamilia.Administrador);
        familia.AdicionarMembro(membro.Id, PapelFamilia.Membro);
        db.Usuarios.AddRange(admin, membro);
        db.Familias.Add(familia);
        db.ApiKeys.Add(ApiKey.Criar("Integração", "hash-comp", "cf_comp", familia.Id));
        await db.SaveChangesAsync(CancellationToken.None);

        await CriarServico(db, membro.Id.ToString()).SolicitarEsquecimentoAsync(CancellationToken.None);

        var membros = await db.MembrosFamilia.AsNoTracking().Where(m => m.FamiliaId == familia.Id).ToListAsync();
        membros.Should().ContainSingle(m => m.UsuarioId == admin.Id);
        (await db.Familias.AsNoTracking().SingleAsync(f => f.Id == familia.Id)).Ativa.Should().BeTrue();
        (await db.ApiKeys.AsNoTracking().SingleAsync(k => k.FamiliaId == familia.Id)).Ativo.Should().BeTrue();
    }

    [Fact]
    public async Task SolicitarEsquecimentoAsync_UnicoAdministradorComOutrosMembros_BloqueiaSemAlterarNada()
    {
        await _factory.ResetDatabaseAsync();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var admin = Usuario.Criar("sub-admin-unico", "admin-unico@example.com", "Admin", null);
        var membro = Usuario.Criar("sub-membro-2", "membro2@example.com", "Membro", null);
        var familia = Domain.Identidade.Familia.Criar("Família Sem Outro Admin");
        familia.AdicionarMembro(admin.Id, PapelFamilia.Administrador);
        familia.AdicionarMembro(membro.Id, PapelFamilia.Membro);
        db.Usuarios.AddRange(admin, membro);
        db.Familias.Add(familia);
        await db.SaveChangesAsync(CancellationToken.None);

        var act = async () => await CriarServico(db, admin.Id.ToString()).SolicitarEsquecimentoAsync(CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*administra*");
        (await db.Usuarios.AsNoTracking().SingleAsync(u => u.Id == admin.Id)).Ativo.Should().BeTrue();
        (await db.MembrosFamilia.AsNoTracking().CountAsync(m => m.FamiliaId == familia.Id)).Should().Be(2);
    }

    // ─── Helper de seed mínimo ────────────────────────────────────────────────

    private static async Task<Guid> CriarFamiliaMinimAsync(IAppDbContext db)
    {
        // Familia sem membros — precisamos apenas do ID para associar WhatsApp
        var familia = Domain.Identidade.Familia.Criar("Família Teste");
        db.Familias.Add(familia);
        await db.SaveChangesAsync(CancellationToken.None);
        return familia.Id;
    }
}
