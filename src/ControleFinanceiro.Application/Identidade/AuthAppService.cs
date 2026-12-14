using System.Security.Cryptography;
using System.Text;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Application.Identidade;

public sealed class AuthAppService(
    IAppDbContext dbContext,
    IGoogleTokenValidator googleTokenValidator,
    ITokenService tokenService,
    IClock clock,
    IOptions<IdentidadeOptions> identidadeOptions,
    Cadastros.ContasGerenciais.ContasGerenciaisPadraoSeedService contasPadraoSeedService,
    SessaoEmissor sessaoEmissor,
    IRegistroUsoUnico registroUsoUnico,
    IAtomicOperation atomico)
{
    /// <summary>
    /// Janela em que reapresentar um refresh token já rotacionado é tratado como corrida
    /// benigna (duas abas renovando juntas) e não como reuso de token roubado.
    /// </summary>
    internal static readonly TimeSpan JanelaCorridaRefresh = TimeSpan.FromSeconds(30);

    public Task<AuthTokenResponse> LoginComGoogleAsync(string idToken, CancellationToken cancellationToken) =>
        LoginComGoogleAsync(idToken, nonce: null, cancellationToken);

    /// <summary>
    /// Login pelo id_token do Google. <paramref name="nonce"/> é o valor que o frontend
    /// gerou e guardou ao montar a URL de autorização: quando enviado, precisa ser o
    /// mesmo da claim <c>nonce</c> do token. Todo token com nonce só entra uma vez
    /// (um id_token capturado não abre outra sessão). Clientes antigos, sem nonce, seguem
    /// funcionando.
    /// </summary>
    public async Task<AuthTokenResponse> LoginComGoogleAsync(string idToken, string? nonce, CancellationToken cancellationToken)
    {
        var googleUser = await googleTokenValidator.ValidateAsync(idToken, cancellationToken);
        ValidarNonce(googleUser, nonce);

        if (!googleUser.EmailVerificado)
        {
            throw new AuthenticationFailedException("O e-mail da conta Google não está verificado.");
        }

        try
        {
            return await EntrarAsync(googleUser, cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Primeiro login simultâneo do mesmo usuário (duas abas): o outro request criou o
            // usuário antes (índice único em GoogleSubject). Relê e segue com o existente (SEG-36).
            dbContext.LimparChangeTracker();
            return await EntrarAsync(googleUser, cancellationToken);
        }
    }

    private void ValidarNonce(GoogleUserInfo googleUser, string? nonceEsperado)
    {
        if (!string.IsNullOrEmpty(nonceEsperado)
            && !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(nonceEsperado),
                Encoding.UTF8.GetBytes(googleUser.Nonce ?? string.Empty)))
        {
            throw new AuthenticationFailedException("A resposta do Google não corresponde a este login. Inicie o login novamente.");
        }

        if (string.IsNullOrEmpty(googleUser.Nonce))
        {
            return;
        }

        var expiraEm = googleUser.ExpiraEmUtc is { } exp && exp > clock.UtcNow ? exp : clock.UtcNow.AddHours(1);
        if (!registroUsoUnico.TentarRegistrar("google-nonce", $"{googleUser.Subject}|{googleUser.Nonce}", expiraEm))
        {
            throw new AuthenticationFailedException("Este login do Google já foi utilizado. Inicie o login novamente.");
        }
    }

    /// <summary>
    /// R2-BE-44: usuário, família, sessão e plano de contas padrão do primeiro login são gravados
    /// juntos — uma falha no seed não deixa a família criada sem plano de contas.
    /// </summary>
    private Task<AuthTokenResponse> EntrarAsync(GoogleUserInfo googleUser, CancellationToken cancellationToken) =>
        atomico.ExecutarAsync(() => EntrarNaTransacaoAsync(googleUser, cancellationToken), cancellationToken);

    /// <summary>
    /// R2-BE-40: o e-mail é único entre usuários. Se o Google confirma o endereço para uma conta
    /// (subject) e ele ainda está em outro cadastro, o cadastro antigo perde o e-mail — não é
    /// fundido: quem entra agora não herda famílias nem convites da conta anterior.
    /// </summary>
    private async Task LiberarEmailDeOutraContaAsync(GoogleUserInfo googleUser, CancellationToken cancellationToken)
    {
        var email = googleUser.Email.Trim().ToLowerInvariant();
        var outros = await dbContext.Usuarios
            .Where(u => u.Email == email && u.GoogleSubject != googleUser.Subject)
            .ToListAsync(cancellationToken);
        if (outros.Count == 0)
        {
            return;
        }

        foreach (var outro in outros)
        {
            outro.LiberarEmail();
        }

        // Grava antes do novo dono: o índice único não aceita os dois ao mesmo tempo.
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<AuthTokenResponse> EntrarNaTransacaoAsync(GoogleUserInfo googleUser, CancellationToken cancellationToken)
    {
        var usuario = await dbContext.Usuarios
            .SingleOrDefaultAsync(u => u.GoogleSubject == googleUser.Subject, cancellationToken);

        await LiberarEmailDeOutraContaAsync(googleUser, cancellationToken);

        if (usuario is null)
        {
            usuario = Usuario.Criar(googleUser.Subject, googleUser.Email, googleUser.Nome, googleUser.AvatarUrl);
            dbContext.Usuarios.Add(usuario);
        }
        else
        {
            if (!usuario.Ativo)
            {
                throw new AuthenticationFailedException("Usuário desativado.");
            }

            usuario.AtualizarPerfil(googleUser.Email, googleUser.Nome, googleUser.AvatarUrl);
        }

        var (membro, familia, familiaRecemCriada) = await GarantirMembroFamiliaAsync(usuario, cancellationToken);
        usuario.DefinirFamiliaAtiva(membro.FamiliaId);

        var tokenResponse = await sessaoEmissor.EmitirAsync(usuario, familia, membro.Papel, cancellationToken);

        if (familiaRecemCriada)
        {
            dbContext.DefinirWorkspaceCorrente(familia.Id);
            await contasPadraoSeedService.SeedAsync(familia.Id, cancellationToken);
        }

        return tokenResponse;
    }

    public async Task<AuthTokenResponse> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var utcNow = clock.UtcNow;
        var tokenHash = tokenService.HashToken(refreshToken);

        var tokenAtual = await dbContext.RefreshTokens
            .SingleOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

        if (tokenAtual is null || !tokenAtual.EstaAtivo(utcNow))
        {
            if (tokenAtual is not null && ReusoDeTokenRotacionado(tokenAtual, utcNow))
            {
                // Um token já trocado voltou a ser apresentado: alguém tem uma cópia. Toda a
                // família de sessões do usuário cai, inclusive a do atacante (SEG-25).
                await RevogarSessoesDoUsuarioAsync(tokenAtual.UsuarioId, utcNow, cancellationToken);
            }

            throw new AuthenticationFailedException("Sessão expirada. Faça login novamente.");
        }

        var usuario = await dbContext.Usuarios
            .SingleOrDefaultAsync(u => u.Id == tokenAtual.UsuarioId && u.Ativo, cancellationToken)
            ?? throw new AuthenticationFailedException("Usuário desativado.");

        var membro = await ObterMembroAtivoAsync(usuario, cancellationToken)
            ?? throw new AuthenticationFailedException("Usuário sem família associada.");

        var familia = await dbContext.Familias
            .SingleAsync(f => f.Id == membro.FamiliaId, cancellationToken);

        var response = await sessaoEmissor.EmitirAsync(usuario, familia, membro.Papel, cancellationToken, persistir: false);
        tokenAtual.Revogar(utcNow, tokenService.HashToken(response.RefreshToken));
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            dbContext.LimparChangeTracker();
            throw new AuthenticationFailedException("Sessão expirada. Faça login novamente.");
        }

        return response;
    }

    private static bool ReusoDeTokenRotacionado(RefreshToken token, DateTime utcNow) =>
        token.SubstituidoPorTokenHash is not null
        && token.RevogadoEmUtc is { } revogadoEm
        && utcNow - revogadoEm > JanelaCorridaRefresh
        && token.ExpiraEmUtc > utcNow;

    private async Task RevogarSessoesDoUsuarioAsync(Guid usuarioId, DateTime utcNow, CancellationToken cancellationToken)
    {
        await dbContext.RefreshTokens
            .Where(t => t.UsuarioId == usuarioId && t.RevogadoEmUtc == null && t.ExpiraEmUtc > utcNow)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevogadoEmUtc, utcNow), cancellationToken);
    }

    public async Task LogoutAsync(string? refreshToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return;
        }

        var tokenHash = tokenService.HashToken(refreshToken);
        var token = await dbContext.RefreshTokens
            .SingleOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

        if (token is not null && token.EstaAtivo(clock.UtcNow))
        {
            token.Revogar(clock.UtcNow);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task<(MembroFamilia Membro, Familia Familia, bool FamiliaRecemCriada)> GarantirMembroFamiliaAsync(
        Usuario usuario,
        CancellationToken cancellationToken)
    {
        var membroExistente = await ObterMembroAtivoAsync(usuario, cancellationToken);
        if (membroExistente is not null)
        {
            var familiaExistente = await dbContext.Familias
                .SingleAsync(f => f.Id == membroExistente.FamiliaId, cancellationToken);
            return (membroExistente, familiaExistente, false);
        }

        // Convite pendente para o e-mail NÃO é aceito no login (SEG-22): quem conhece o e-mail de
        // alguém ainda não cadastrado poderia colocá-lo dentro do próprio workspace. A pessoa
        // ganha o workspace dela e aceita o convite explicitamente (link ou convites recebidos).
        if (await EhDonoDaFamiliaPadraoAsync(usuario, cancellationToken) is { } familiaPadrao)
        {
            return (familiaPadrao.AdicionarMembro(usuario.Id, PapelFamilia.Administrador), familiaPadrao, false);
        }

        var novaFamilia = Familia.Criar($"Espaco de {usuario.Nome}");
        dbContext.Familias.Add(novaFamilia);
        return (novaFamilia.AdicionarMembro(usuario.Id, PapelFamilia.Administrador), novaFamilia, true);
    }

    /// <summary>
    /// A família padrão (histórico pré-multi-tenant) só é entregue, enquanto estiver sem
    /// membros, ao e-mail configurado como dono (SEG-26). Sem e-mail configurado, nunca.
    /// </summary>
    private async Task<Familia?> EhDonoDaFamiliaPadraoAsync(Usuario usuario, CancellationToken cancellationToken)
    {
        var opcoes = identidadeOptions.Value;
        if (opcoes.FamiliaPadraoId is not { } familiaPadraoId
            || string.IsNullOrWhiteSpace(opcoes.FamiliaPadraoEmailDono)
            || !string.Equals(opcoes.FamiliaPadraoEmailDono.Trim(), usuario.Email.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var familiaPadrao = await dbContext.Familias
            .Include(f => f.Membros)
            .SingleOrDefaultAsync(f => f.Id == familiaPadraoId, cancellationToken);

        return familiaPadrao is not null && familiaPadrao.Ativa && familiaPadrao.Membros.Count == 0 ? familiaPadrao : null;
    }

    private async Task<MembroFamilia?> ObterMembroAtivoAsync(Usuario usuario, CancellationToken cancellationToken)
    {
        if (usuario.FamiliaAtivaId.HasValue)
        {
            var membroAtivo = await dbContext.MembrosFamilia
                .SingleOrDefaultAsync(
                    m => m.UsuarioId == usuario.Id
                        && m.FamiliaId == usuario.FamiliaAtivaId.Value
                        && dbContext.Familias.Any(f => f.Id == m.FamiliaId && f.Ativa),
                    cancellationToken);

            if (membroAtivo is not null)
            {
                return membroAtivo;
            }
        }

        // Família desativada (excluída) não entra em login nem em renovação de sessão.
        return await dbContext.MembrosFamilia
            .Where(m => m.UsuarioId == usuario.Id && dbContext.Familias.Any(f => f.Id == m.FamiliaId && f.Ativa))
            .OrderBy(m => m.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
    }

}
