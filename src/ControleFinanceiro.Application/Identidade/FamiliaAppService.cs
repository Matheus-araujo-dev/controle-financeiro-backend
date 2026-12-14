using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Contracts.Familias;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Application.Identidade;

public sealed class FamiliaAppService(
    IAppDbContext dbContext,
    ICurrentUser currentUser,
    ITokenService tokenService,
    IClock clock,
    IOptions<IdentidadeOptions> identidadeOptions,
    Cadastros.ContasGerenciais.ContasGerenciaisPadraoSeedService contasPadraoSeedService,
    SessaoEmissor sessaoEmissor,
    IAtomicOperation atomico)
{
    private const int MaxParticipacoesPorUsuario = 3;

    /// <summary>Teto de convites ainda válidos por família (R2-BE-20).</summary>
    public const int MaxConvitesPendentesPorFamilia = 20;

    public async Task<IReadOnlyList<ParticipacaoFamiliaResponse>> ListarMinhasFamiliasAsync(CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(currentUser.UserId, out var usuarioId))
        {
            return [];
        }

        var familiaAtivaId = currentUser.WorkspaceId ?? currentUser.FamiliaId;

        return await (
            from m in dbContext.MembrosFamilia.AsNoTracking()
            join f in dbContext.Familias.AsNoTracking() on m.FamiliaId equals f.Id
            where m.UsuarioId == usuarioId
            orderby m.CreatedAtUtc
            select new ParticipacaoFamiliaResponse(
                f.Id,
                f.Nome,
                m.Papel.ToString(),
                familiaAtivaId.HasValue && f.Id == familiaAtivaId.Value))
            .ToListAsync(cancellationToken);
    }

    public async Task<FamiliaDetalheResponse?> ObterMinhaFamiliaAsync(CancellationToken cancellationToken)
    {
        var familiaId = currentUser.WorkspaceId ?? currentUser.FamiliaId;
        if (familiaId is null)
        {
            return null;
        }

        var familia = await dbContext.Familias
            .AsNoTracking()
            .SingleOrDefaultAsync(f => f.Id == familiaId.Value, cancellationToken);

        if (familia is null)
        {
            return null;
        }

        var membros = await dbContext.MembrosFamilia
            .AsNoTracking()
            .Where(m => m.FamiliaId == familiaId.Value)
            .Include(m => m.Usuario)
            .OrderBy(m => m.CreatedAtUtc)
            .Select(m => new MembroFamiliaResponse(
                m.Id,
                m.UsuarioId,
                m.Usuario!.Nome,
                m.Usuario!.Email,
                m.Usuario!.AvatarUrl,
                m.Papel.ToString()))
            .ToListAsync(cancellationToken);

        var utcNow = clock.UtcNow;
        var convitesPendentes = await dbContext.ConvitesFamilia
            .AsNoTracking()
            .Where(c => c.FamiliaId == familiaId.Value
                && c.Status == StatusConviteFamilia.Pendente
                && c.ExpiraEmUtc > utcNow)
            .OrderBy(c => c.CreatedAtUtc)
            .Select(c => new ConviteFamiliaResponse(
                c.Id,
                c.EmailConvidado,
                c.Papel.ToString(),
                c.Status.ToString(),
                c.ExpiraEmUtc))
            .ToListAsync(cancellationToken);

        return new FamiliaDetalheResponse(
            familia.Id,
            familia.Nome,
            currentUser.Papel ?? PapelFamilia.Membro.ToString(),
            membros,
            convitesPendentes);
    }

    public async Task<AuthTokenResponse> CriarWorkspaceAsync(string? nome, CancellationToken cancellationToken)
    {
        // R2-BE-20: família, plano de contas padrão, nova sessão e revogação da sessão atual na
        // mesma transação, com a revogação por último. Uma falha no meio não desloga o usuário nem
        // deixa a família sem o seed.
        return await atomico.ExecutarAsync(async () =>
        {
            var usuario = await ExigirUsuarioAsync(cancellationToken);
            await ExigirLimiteParticipacoesDisponivelAsync(usuario.Id, cancellationToken);

            var nomeWorkspace = string.IsNullOrWhiteSpace(nome)
                ? $"Espaco de {usuario.Nome}"
                : nome.Trim();

            var familia = Familia.Criar(nomeWorkspace);
            dbContext.Familias.Add(familia);
            dbContext.MembrosFamilia.Add(MembroFamilia.Criar(familia.Id, usuario.Id, PapelFamilia.Administrador));
            usuario.DefinirFamiliaAtiva(familia.Id);

            await dbContext.SaveChangesAsync(cancellationToken);

            dbContext.DefinirWorkspaceCorrente(familia.Id);
            await contasPadraoSeedService.SeedAsync(familia.Id, cancellationToken);

            var sessao = await sessaoEmissor.EmitirAsync(usuario, familia, PapelFamilia.Administrador, cancellationToken);
            await RevogarSessaoCorrenteAsync(usuario.Id, cancellationToken);
            return sessao;
        }, cancellationToken);
    }

    public async Task<int> SeedContasGerenciaisPadraoAsync(CancellationToken cancellationToken)
    {
        var familiaId = ExigirFamiliaAdministrada();
        dbContext.DefinirWorkspaceCorrente(familiaId);
        return await contasPadraoSeedService.SeedAsync(familiaId, cancellationToken);
    }

    public async Task<FamiliaDetalheResponse?> RenomearAsync(string nome, CancellationToken cancellationToken)
    {
        var familiaId = ExigirFamiliaAdministrada();

        var familia = await dbContext.Familias
            .SingleOrDefaultAsync(f => f.Id == familiaId, cancellationToken);

        if (familia is null)
        {
            return null;
        }

        familia.Renomear(nome);
        await dbContext.SaveChangesAsync(cancellationToken);

        return await ObterMinhaFamiliaAsync(cancellationToken);
    }

    public async Task<ConviteCriadoResponse> CriarConviteAsync(
        CriarConviteFamiliaRequest request,
        CancellationToken cancellationToken)
    {
        var familiaId = ExigirFamiliaAdministrada();
        var papel = ConverterPapel(request.Papel);
        var emailNormalizado = request.Email.Trim().ToLowerInvariant();

        var jaEhMembro = await dbContext.MembrosFamilia
            .AnyAsync(m => m.FamiliaId == familiaId && m.Usuario!.Email == emailNormalizado, cancellationToken);

        if (jaEhMembro)
        {
            throw new ApplicationValidationException(
                "Este e-mail já pertence a um membro da família.",
                new Dictionary<string, string[]> { ["email"] = ["E-mail já é membro da família."] });
        }

        // R2-BE-20: o limite de participações do convidado é conferido no aceite. Conferir aqui
        // devolvia uma mensagem diferente quando o e-mail já tinha conta, o que permitia a um
        // administrador de qualquer família descobrir quem está cadastrado.
        var agora = clock.UtcNow;
        var pendentes = await dbContext.ConvitesFamilia
            .CountAsync(c => c.FamiliaId == familiaId && c.Status == StatusConviteFamilia.Pendente && c.ExpiraEmUtc > agora,
                cancellationToken);
        if (pendentes >= MaxConvitesPendentesPorFamilia)
        {
            throw new ApplicationValidationException(
                $"A família já tem {MaxConvitesPendentesPorFamilia} convites pendentes. Revogue um convite antes de criar outro.",
                new Dictionary<string, string[]> { ["email"] = ["Limite de convites pendentes atingido."] });
        }

        var token = tokenService.GenerateOpaqueToken();
        var convite = ConviteFamilia.Criar(
            familiaId,
            emailNormalizado,
            papel,
            tokenService.HashToken(token),
            clock.UtcNow.AddHours(identidadeOptions.Value.ConviteExpiracaoHoras));

        dbContext.ConvitesFamilia.Add(convite);
        await dbContext.SaveChangesAsync(cancellationToken);

        return new ConviteCriadoResponse(
            convite.Id,
            convite.EmailConvidado,
            convite.Papel.ToString(),
            convite.ExpiraEmUtc,
            token);
    }

    public async Task<bool> RevogarConviteAsync(Guid conviteId, CancellationToken cancellationToken)
    {
        var familiaId = ExigirFamiliaAdministrada();

        var convite = await dbContext.ConvitesFamilia
            .SingleOrDefaultAsync(c => c.Id == conviteId && c.FamiliaId == familiaId, cancellationToken);

        if (convite is null)
        {
            return false;
        }

        convite.Revogar();
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// UX-W-29: o token do convite é guardado só como hash, então não há como devolver o link de um
    /// convite pendente. Só o administrador gera um token novo; o anterior deixa de valer, a validade
    /// recomeça e o token sai apenas nesta resposta. A troca fica na auditoria (sem o hash).
    /// </summary>
    public async Task<ConviteCriadoResponse?> RegenerarLinkConviteAsync(Guid conviteId, CancellationToken cancellationToken)
    {
        var familiaId = ExigirFamiliaAdministrada();

        var convite = await dbContext.ConvitesFamilia
            .SingleOrDefaultAsync(c => c.Id == conviteId && c.FamiliaId == familiaId, cancellationToken);
        if (convite is null)
        {
            return null;
        }

        var token = tokenService.GenerateOpaqueToken();
        try
        {
            convite.RegenerarToken(
                tokenService.HashToken(token),
                clock.UtcNow.AddHours(identidadeOptions.Value.ConviteExpiracaoHoras));
        }
        catch (InvalidOperationException exception)
        {
            throw new ApplicationValidationException(
                exception.Message,
                new Dictionary<string, string[]> { ["convite"] = [exception.Message] });
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return new ConviteCriadoResponse(
            convite.Id,
            convite.EmailConvidado,
            convite.Papel.ToString(),
            convite.ExpiraEmUtc,
            token);
    }

    public async Task<ConviteDetalhePublicoResponse?> ObterConvitePorTokenAsync(
        string token,
        CancellationToken cancellationToken)
    {
        var convite = await BuscarConvitePorTokenAsync(token, cancellationToken);
        if (convite is null)
        {
            return null;
        }

        var familia = await dbContext.Familias
            .AsNoTracking()
            .SingleAsync(f => f.Id == convite.FamiliaId, cancellationToken);

        return new ConviteDetalhePublicoResponse(
            familia.Nome,
            convite.EmailConvidado,
            convite.Papel.ToString(),
            convite.EstaValido(clock.UtcNow));
    }

    public async Task<FamiliaDetalheResponse?> AceitarConviteAsync(string token, CancellationToken cancellationToken)
    {
        var usuario = await ExigirUsuarioAsync(cancellationToken);

        var convite = await BuscarConvitePorTokenAsync(token, cancellationToken, tracking: true);
        if (convite is null || !convite.EstaValido(clock.UtcNow))
        {
            return null;
        }

        // O link é do convidado: outra conta que tenha o token não entra no lugar dele (SEG-22).
        if (!EhDestinatario(convite, usuario))
        {
            throw new ApplicationValidationException(
                "Este convite foi enviado para outro e-mail.",
                new Dictionary<string, string[]> { ["token"] = ["Entre com a conta Google do e-mail convidado."] });
        }

        return await AceitarAsync(convite, usuario, cancellationToken);
    }

    /// <summary>
    /// Convites pendentes para o e-mail do usuário logado. O login não os aceita sozinho
    /// (SEG-22): a pessoa vê de quem é cada convite e aceita explicitamente.
    /// </summary>
    public async Task<IReadOnlyList<ConviteRecebidoResponse>> ListarConvitesRecebidosAsync(CancellationToken cancellationToken)
    {
        var usuario = await ExigirUsuarioAsync(cancellationToken);
        var email = NormalizarEmail(usuario.Email);
        var utcNow = clock.UtcNow;

        return await (
            from c in dbContext.ConvitesFamilia.AsNoTracking()
            join f in dbContext.Familias.AsNoTracking() on c.FamiliaId equals f.Id
            where c.EmailConvidado == email
                && c.Status == StatusConviteFamilia.Pendente
                && c.ExpiraEmUtc > utcNow
                && !dbContext.MembrosFamilia.Any(m => m.FamiliaId == c.FamiliaId && m.UsuarioId == usuario.Id)
            orderby c.CreatedAtUtc
            select new ConviteRecebidoResponse(c.Id, f.Id, f.Nome, c.Papel.ToString(), c.ExpiraEmUtc))
            .ToListAsync(cancellationToken);
    }

    public async Task<FamiliaDetalheResponse?> AceitarConviteRecebidoAsync(Guid conviteId, CancellationToken cancellationToken)
    {
        var usuario = await ExigirUsuarioAsync(cancellationToken);

        var convite = await dbContext.ConvitesFamilia
            .SingleOrDefaultAsync(c => c.Id == conviteId, cancellationToken);

        if (convite is null || !convite.EstaValido(clock.UtcNow) || !EhDestinatario(convite, usuario))
        {
            return null;
        }

        return await AceitarAsync(convite, usuario, cancellationToken);
    }

    private static string NormalizarEmail(string email) => email.Trim().ToLowerInvariant();

    private static bool EhDestinatario(ConviteFamilia convite, Usuario usuario) =>
        string.Equals(NormalizarEmail(convite.EmailConvidado), NormalizarEmail(usuario.Email), StringComparison.Ordinal);

    private async Task<FamiliaDetalheResponse> AceitarAsync(ConviteFamilia convite, Usuario usuario, CancellationToken cancellationToken)
    {
        var jaEhMembro = await dbContext.MembrosFamilia
            .AnyAsync(m => m.FamiliaId == convite.FamiliaId && m.UsuarioId == usuario.Id, cancellationToken);

        if (jaEhMembro)
        {
            throw new ApplicationValidationException(
                "Você já é membro desta família.",
                new Dictionary<string, string[]> { ["token"] = ["Usuário já é membro da família."] });
        }

        await ExigirLimiteParticipacoesDisponivelAsync(usuario.Id, cancellationToken);

        convite.Aceitar(usuario.Id, clock.UtcNow);
        dbContext.MembrosFamilia.Add(MembroFamilia.Criar(convite.FamiliaId, usuario.Id, convite.Papel));
        usuario.DefinirFamiliaAtiva(convite.FamiliaId);
        await dbContext.SaveChangesAsync(cancellationToken);

        var familia = await dbContext.Familias
            .AsNoTracking()
            .SingleAsync(f => f.Id == convite.FamiliaId, cancellationToken);

        return new FamiliaDetalheResponse(
            familia.Id,
            familia.Nome,
            convite.Papel.ToString(),
            [],
            []);
    }

    public async Task<AuthTokenResponse?> SelecionarFamiliaAtivaAsync(Guid familiaId, CancellationToken cancellationToken)
    {
        var usuario = await ExigirUsuarioAsync(cancellationToken);

        var membro = await dbContext.MembrosFamilia
            .AsNoTracking()
            .SingleOrDefaultAsync(m => m.FamiliaId == familiaId && m.UsuarioId == usuario.Id, cancellationToken);

        if (membro is null)
        {
            return null;
        }

        // A sessão nova substitui a do cookie: a anterior não pode ficar valendo 30 dias (SEG-25).
        await RevogarSessaoCorrenteAsync(usuario.Id, cancellationToken);

        usuario.DefinirFamiliaAtiva(familiaId);
        var familia = await dbContext.Familias
            .AsNoTracking()
            .SingleAsync(f => f.Id == familiaId, cancellationToken);

        return await sessaoEmissor.EmitirAsync(usuario, familia, membro.Papel, cancellationToken);
    }

    public async Task<bool> AlterarPapelMembroAsync(
        Guid membroId,
        string papel,
        CancellationToken cancellationToken)
    {
        var familiaId = ExigirFamiliaAdministrada();
        var novoPapel = ConverterPapel(papel);

        var familia = await CarregarFamiliaComMembrosAsync(familiaId, cancellationToken);
        if (familia is null || familia.Membros.All(m => m.Id != membroId))
        {
            return false;
        }

        ExecutarRegraDeMembros(() => familia.AlterarPapelMembro(membroId, novoPapel));
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> RemoverMembroAsync(Guid membroId, CancellationToken cancellationToken)
    {
        var familiaId = ExigirFamiliaAdministrada();

        var familia = await CarregarFamiliaComMembrosAsync(familiaId, cancellationToken);
        if (familia is null || familia.Membros.All(m => m.Id != membroId))
        {
            return false;
        }

        var membro = ExecutarRegraDeMembros(() => familia.RemoverMembro(membroId));
        dbContext.MembrosFamilia.Remove(membro);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Quem saiu não renova a sessão: o refresh devolveria acesso (a outra família dele,
        // se houver, volta no próximo login). O access token já é recusado na próxima
        // requisição, porque a participação é conferida a cada chamada (SEG-21).
        var utcNow = clock.UtcNow;
        await dbContext.RefreshTokens
            .Where(t => t.UsuarioId == membro.UsuarioId && t.RevogadoEmUtc == null && t.ExpiraEmUtc > utcNow)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevogadoEmUtc, utcNow), cancellationToken);
        return true;
    }

    private async Task RevogarSessaoCorrenteAsync(Guid usuarioId, CancellationToken cancellationToken)
    {
        if (currentUser.SessaoId is not { } sessaoId)
        {
            return;
        }

        var utcNow = clock.UtcNow;
        await dbContext.RefreshTokens
            .Where(t => t.Id == sessaoId && t.UsuarioId == usuarioId && t.RevogadoEmUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevogadoEmUtc, utcNow), cancellationToken);
    }

    private Task<Familia?> CarregarFamiliaComMembrosAsync(Guid familiaId, CancellationToken cancellationToken) =>
        dbContext.Familias
            .Include(f => f.Membros)
            .SingleOrDefaultAsync(f => f.Id == familiaId, cancellationToken);

    /// <summary>A regra do último administrador mora no agregado (ARQ-13); aqui vira erro de validação.</summary>
    private static MembroFamilia ExecutarRegraDeMembros(Func<MembroFamilia> acao)
    {
        try
        {
            return acao();
        }
        catch (InvalidOperationException exception)
        {
            throw new ApplicationValidationException(
                exception.Message,
                new Dictionary<string, string[]> { ["papel"] = ["A família ficaria sem administrador."] });
        }
    }

    private async Task<ConviteFamilia?> BuscarConvitePorTokenAsync(
        string token,
        CancellationToken cancellationToken,
        bool tracking = false)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var tokenHash = tokenService.HashToken(token);
        var query = tracking
            ? dbContext.ConvitesFamilia
            : dbContext.ConvitesFamilia.AsNoTracking();

        return await query.SingleOrDefaultAsync(c => c.TokenHash == tokenHash, cancellationToken);
    }

    private Guid ExigirFamiliaAdministrada()
    {
        var familiaId = currentUser.FamiliaId
            ?? throw new AuthenticationFailedException("Usuário sem família associada.");

        if (!string.Equals(currentUser.Papel, PapelFamilia.Administrador.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            throw new ForbiddenException("Apenas administradores do workspace podem executar esta ação.");
        }

        return familiaId;
    }

    private async Task<Usuario> ExigirUsuarioAsync(CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(currentUser.UserId, out var usuarioId))
        {
            throw new AuthenticationFailedException("Usuário autenticado não está registrado na plataforma.");
        }

        return await dbContext.Usuarios
            .SingleOrDefaultAsync(u => u.Id == usuarioId && u.Ativo, cancellationToken)
            ?? throw new AuthenticationFailedException("Usuário autenticado não está registrado na plataforma.");
    }

    private async Task ExigirLimiteParticipacoesDisponivelAsync(Guid usuarioId, CancellationToken cancellationToken)
    {
        var totalParticipacoes = await dbContext.MembrosFamilia
            .CountAsync(m => m.UsuarioId == usuarioId, cancellationToken);

        if (totalParticipacoes >= MaxParticipacoesPorUsuario)
        {
            throw new ApplicationValidationException(
                $"O usuário pode participar de no máximo {MaxParticipacoesPorUsuario} workspaces.",
                new Dictionary<string, string[]>
                {
                    ["workspace"] = [$"Limite máximo de {MaxParticipacoesPorUsuario} participações atingido."]
                });
        }
    }


    private static PapelFamilia ConverterPapel(string papel)
    {
        // "7" também é aceito por TryParse: só nomes/valores do enum valem (SEG-23).
        if (!Enum.TryParse<PapelFamilia>(papel, ignoreCase: true, out var resultado) || !Enum.IsDefined(resultado))
        {
            throw new ApplicationValidationException(
                "Papel inválido.",
                new Dictionary<string, string[]> { ["papel"] = ["Use Administrador, Membro ou Visualizador."] });
        }

        return resultado;
    }
}



