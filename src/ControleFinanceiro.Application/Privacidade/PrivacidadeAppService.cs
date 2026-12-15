using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ControleFinanceiro.Application.Anexos;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Identidade;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Application.Privacidade;

/// <summary>
/// Direitos do titular (Art. 18 da LGPD): exportação dos dados (portabilidade) e exclusão com
/// expurgo real. O detalhe do que é apagado, anonimizado e mantido está em
/// <c>docs/PRIVACIDADE_E_LGPD.md</c>.
/// <list type="bullet">
/// <item>Exportação pessoal: os dados do próprio usuário, em JSON.</item>
/// <item>Exportação da família: só o administrador; um ZIP com um JSON por tabela e os anexos.</item>
/// <item>Exclusão da conta: anonimiza o usuário, encerra as sessões, remove as participações e os
/// dados pessoais; a família que fica sem membros é expurgada.</item>
/// <item>Exclusão da família: só o administrador; expurga a família corrente.</item>
/// </list>
/// As exclusões pedem confirmação digitada e, com login pelo Google, um id_token recente.
/// </summary>
public sealed class PrivacidadeAppService(
    IAppDbContext dbContext,
    ICurrentUser currentUser,
    IClock clock,
    IGoogleTokenValidator googleTokenValidator,
    IDadosFamilia dadosFamilia,
    IAuditoriaPrivacidade auditoria,
    IAnexoFileStorage arquivosAnexos,
    IAtomicOperation atomico,
    ILogger<PrivacidadeAppService> logger)
{
    /// <summary>Idade máxima do id_token aceito como reautenticação.</summary>
    public static readonly TimeSpan JanelaReautenticacao = TimeSpan.FromMinutes(10);

    /// <summary>Validade padrão de um id_token do Google; serve para estimar quando ele foi emitido.</summary>
    private static readonly TimeSpan ValidadeIdTokenGoogle = TimeSpan.FromHours(1);

    /// <summary>Teto do conteúdo de anexos dentro do ZIP da família; o que passar fica só listado.</summary>
    public const long LimiteBytesAnexosNaExportacao = 200L * 1024 * 1024;

    public const string EventoExportacaoPessoal = "ExportacaoDadosPessoais";
    public const string EventoExportacaoFamilia = "ExportacaoDadosFamilia";
    public const string EventoExclusaoConta = "ExclusaoConta";
    public const string EventoExclusaoFamilia = "ExclusaoFamilia";

    private static readonly JsonSerializerOptions JsonExportacao = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    // ─── Exportação ───────────────────────────────────────────────────────────

    /// <summary>Dados pessoais do usuário autenticado, em JSON (UTF-8).</summary>
    public async Task<byte[]> ExportarMeusDadosAsync(CancellationToken cancellationToken)
    {
        var usuarioId = ExigirUsuarioPessoa();
        var usuario = await dbContext.Usuarios.AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == usuarioId, cancellationToken)
            ?? throw new KeyNotFoundException("Usuário não encontrado.");

        // Dados do usuário em todas as famílias dele: por isso sem o filtro de tenant, sempre
        // filtrando pelo próprio usuário.
        var familias = await (
            from m in dbContext.MembrosFamilia.AsNoTracking()
            join f in dbContext.Familias.AsNoTracking() on m.FamiliaId equals f.Id
            where m.UsuarioId == usuarioId
            orderby m.CreatedAtUtc
            select new { FamiliaId = f.Id, f.Nome, Papel = m.Papel.ToString(), DesdeUtc = m.CreatedAtUtc })
            .ToListAsync(cancellationToken);

        var sessoes = await dbContext.RefreshTokens.AsNoTracking()
            .Where(t => t.UsuarioId == usuarioId)
            .OrderBy(t => t.CreatedAtUtc)
            .Select(t => new { t.Id, CriadaEmUtc = t.CreatedAtUtc, t.ExpiraEmUtc, t.RevogadoEmUtc })
            .ToListAsync(cancellationToken);

        var whatsapp = await dbContext.WhatsappUsuarios.IgnoreQueryFilters().AsNoTracking()
            .Where(w => w.UsuarioId == usuarioId)
            .Select(w => new { w.FamiliaId, w.Telefone, w.Ativo, w.VerificadoEm })
            .ToListAsync(cancellationToken);

        var alertasWhatsapp = await dbContext.WhatsappConfigAlertas.IgnoreQueryFilters().AsNoTracking()
            .Where(w => w.UsuarioId == usuarioId)
            .Select(w => new
            {
                w.FamiliaId,
                w.ReceberVencimento,
                w.DiasAntecedenciaVencimento,
                w.ReceberLimiteCategoria,
                w.ReceberLimiteResponsavel,
            })
            .ToListAsync(cancellationToken);

        var notificacoes = await dbContext.ConfiguracoesNotificacao.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.UsuarioId == usuarioId)
            .Select(c => new
            {
                c.FamiliaId,
                c.EmailAtivo,
                c.EmailDestinatario,
                c.EmailVencimento,
                c.EmailDiasAntecedencia,
                c.EmailLimiteCategoria,
                c.PushAtivo,
                c.PushVencimento,
                c.PushDiasAntecedencia,
                c.PushLimiteCategoria,
                c.HorariosEnvio,
                c.FusoHorario,
            })
            .ToListAsync(cancellationToken);

        var preferenciasAlerta = await dbContext.PreferenciasAlerta.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.UsuarioId == usuarioId)
            .Select(p => new { p.FamiliaId, p.Tipo, p.Ativo, p.Push, p.Email, p.Tela, p.AntecedenciasDias })
            .ToListAsync(cancellationToken);

        var inscricoesPush = await dbContext.PushSubscriptions.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.UsuarioId == usuarioId)
            .Select(p => new { p.FamiliaId, p.Endpoint, p.Ativo, CriadaEmUtc = p.CreatedAtUtc })
            .ToListAsync(cancellationToken);

        var conversas = await dbContext.AiConversas.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.UsuarioId == usuarioId)
            .OrderBy(c => c.CreatedAtUtc)
            .Select(c => new { c.Id, c.FamiliaId, Canal = c.Canal.ToString(), c.ContatoExterno, CriadaEmUtc = c.CreatedAtUtc })
            .ToListAsync(cancellationToken);
        var conversaIds = conversas.Select(c => c.Id).ToArray();
        var mensagens = await dbContext.AiMensagens.AsNoTracking()
            .Where(m => conversaIds.Contains(m.ConversaId))
            .OrderBy(m => m.CreatedAtUtc)
            .Select(m => new { m.ConversaId, m.Papel, m.Conteudo, CriadaEmUtc = m.CreatedAtUtc })
            .ToListAsync(cancellationToken);

        var convites = await (
            from c in dbContext.ConvitesFamilia.AsNoTracking()
            join f in dbContext.Familias.AsNoTracking() on c.FamiliaId equals f.Id
            where c.EmailConvidado == usuario.Email || c.UsuarioAceiteId == usuarioId
            orderby c.CreatedAtUtc
            select new
            {
                Familia = f.Nome,
                c.EmailConvidado,
                Papel = c.Papel.ToString(),
                Status = c.Status.ToString(),
                c.ExpiraEmUtc,
                c.AceitoEmUtc,
            })
            .ToListAsync(cancellationToken);

        var alertasEnviados = await dbContext.AlertasDigitaisEnviados.AsNoTracking()
            .Where(a => a.UsuarioId == usuarioId)
            .OrderBy(a => a.DataEnvio)
            .Select(a => new { a.Canal, a.TipoAlerta, a.ChaveReferencia, a.DataEnvio })
            .ToListAsync(cancellationToken);

        var documento = new
        {
            Versao = 1,
            GeradoEmUtc = clock.UtcNow,
            Usuario = new
            {
                usuario.Id,
                usuario.Email,
                usuario.Nome,
                usuario.AvatarUrl,
                usuario.Ativo,
                CriadoEmUtc = usuario.CreatedAtUtc,
            },
            Familias = familias,
            Sessoes = sessoes,
            Whatsapp = whatsapp,
            AlertasWhatsapp = alertasWhatsapp,
            Notificacoes = notificacoes,
            PreferenciasAlerta = preferenciasAlerta,
            InscricoesPush = inscricoesPush,
            ConversasAssistente = conversas.Select(c => new
            {
                c.Id,
                c.FamiliaId,
                c.Canal,
                c.ContatoExterno,
                c.CriadaEmUtc,
                Mensagens = mensagens.Where(m => m.ConversaId == c.Id)
                    .Select(m => new { m.Papel, m.Conteudo, m.CriadaEmUtc }),
            }),
            Convites = convites,
            AlertasEnviados = alertasEnviados,
            Observacao = "Os dados financeiros pertencem à família e são exportados pelo administrador dela.",
        };

        await auditoria.RegistrarEventoAsync(
            EventoExportacaoPessoal, usuarioId, usuario.Email, familiaId: null, cancellationToken);
        logger.LogInformation("LGPD: exportação dos dados pessoais do usuário {UsuarioId}.", usuarioId);

        return JsonSerializer.SerializeToUtf8Bytes(documento, JsonExportacao);
    }

    /// <summary>
    /// Grava em <paramref name="destino"/> um ZIP com os dados da família corrente: um JSON por
    /// tabela em <c>dados/</c>, os anexos em <c>anexos/</c> e um <c>manifesto.json</c>. Só o
    /// administrador da família.
    /// </summary>
    public async Task<string> ExportarFamiliaAsync(Stream destino, CancellationToken cancellationToken)
    {
        var usuarioId = ExigirUsuarioPessoa();
        var familiaId = ExigirFamiliaAdministrada();
        var familia = await dbContext.Familias.AsNoTracking()
            .SingleOrDefaultAsync(f => f.Id == familiaId && f.Ativa, cancellationToken)
            ?? throw new KeyNotFoundException("Família não encontrada.");

        var tabelas = await dadosFamilia.LerParaExportacaoAsync(familiaId, cancellationToken);
        var membros = await (
            from m in dbContext.MembrosFamilia.AsNoTracking()
            join u in dbContext.Usuarios.AsNoTracking() on m.UsuarioId equals u.Id
            where m.FamiliaId == familiaId
            orderby m.CreatedAtUtc
            select new { m.UsuarioId, u.Nome, u.Email, Papel = m.Papel.ToString(), DesdeUtc = m.CreatedAtUtc })
            .ToListAsync(cancellationToken);
        var anexos = await dbContext.Anexos.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.FamiliaId == familiaId)
            .OrderBy(a => a.CreatedAtUtc)
            .Select(a => new { a.Id, a.NomeArquivoOriginal, a.CaminhoArquivo, a.MimeType, a.TamanhoBytes })
            .ToListAsync(cancellationToken);

        using (var zip = new ZipArchive(destino, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var tabela in tabelas)
            {
                await EscreverJsonAsync(zip, $"dados/{tabela.Nome}.json", tabela.Linhas, cancellationToken);
            }

            await EscreverJsonAsync(zip, "dados/membros.json", membros, cancellationToken);

            var arquivos = new List<object>();
            long bytesIncluidos = 0;
            foreach (var anexo in anexos)
            {
                var incluido = false;
                if (bytesIncluidos + anexo.TamanhoBytes <= LimiteBytesAnexosNaExportacao)
                {
                    incluido = await CopiarAnexoAsync(
                        zip, $"anexos/{anexo.Id:N}-{NomeSeguro(anexo.NomeArquivoOriginal)}", anexo.CaminhoArquivo, cancellationToken);
                    if (incluido) bytesIncluidos += anexo.TamanhoBytes;
                }

                arquivos.Add(new { anexo.Id, Nome = anexo.NomeArquivoOriginal, anexo.MimeType, anexo.TamanhoBytes, Incluido = incluido });
            }

            await EscreverJsonAsync(zip, "manifesto.json", new
            {
                Versao = 1,
                GeradoEmUtc = clock.UtcNow,
                Familia = new { familia.Id, familia.Nome },
                SolicitadoPorUsuarioId = usuarioId,
                Tabelas = tabelas.ToDictionary(t => t.Nome, t => t.Linhas.Count),
                Anexos = arquivos,
                Observacao =
                    "Sem credenciais (chaves de API, tokens de convite, chave do provedor de IA) e sem os dados " +
                    "pessoais de cada membro (conversas com o assistente, notificações, WhatsApp), que saem na " +
                    "exportação pessoal de cada um. Anexos além do limite ficam listados com incluido=false.",
            }, cancellationToken);
        }

        await auditoria.RegistrarEventoAsync(
            EventoExportacaoFamilia, familiaId, currentUser.UserEmail ?? usuarioId.ToString(), familiaId, cancellationToken);
        logger.LogInformation(
            "LGPD: exportação dos dados da família {FamiliaId} pelo usuário {UsuarioId}.", familiaId, usuarioId);

        return $"familia-{familiaId:N}-{clock.UtcNow:yyyyMMdd-HHmmss}.zip";
    }

    private static async Task EscreverJsonAsync<T>(ZipArchive zip, string nome, T conteudo, CancellationToken cancellationToken)
    {
        var entrada = zip.CreateEntry(nome, CompressionLevel.Optimal);
        await using var stream = entrada.Open();
        await JsonSerializer.SerializeAsync(stream, conteudo, JsonExportacao, cancellationToken);
    }

    private async Task<bool> CopiarAnexoAsync(ZipArchive zip, string nome, string caminho, CancellationToken cancellationToken)
    {
        Stream origem;
        try
        {
            origem = await arquivosAnexos.OpenReadAsync(caminho, cancellationToken);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or InvalidOperationException)
        {
            logger.LogWarning(ex, "LGPD: anexo sem conteúdo na exportação ({Nome}).", nome);
            return false;
        }

        await using (origem)
        {
            var entrada = zip.CreateEntry(nome, CompressionLevel.Fastest);
            await using var destino = entrada.Open();
            await origem.CopyToAsync(destino, cancellationToken);
        }

        return true;
    }

    private static string NomeSeguro(string nome)
    {
        var limpo = new string(nome.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray());
        return limpo.Length > 100 ? limpo[^100..] : limpo;
    }

    // ─── Exclusão ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Exclui a conta do usuário autenticado. <paramref name="exigirReautenticacao"/> liga a
    /// exigência do id_token recente (login pelo Google).
    /// </summary>
    public async Task<ExclusaoDadosResponse> SolicitarEsquecimentoAsync(
        ExcluirContaRequest request, bool exigirReautenticacao, CancellationToken cancellationToken)
    {
        var usuarioIdStr = currentUser.UserId
            ?? throw new UnauthorizedAccessException("Usuário não autenticado.");

        if (currentUser.AutenticadoPorApiKey || !Guid.TryParse(usuarioIdStr, out var usuarioId))
            throw new UnauthorizedAccessException("UserId inválido.");

        var usuarioAtual = await dbContext.Usuarios.AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == usuarioId, cancellationToken)
            ?? throw new InvalidOperationException("Usuário não encontrado.");

        if (!string.Equals(request.Confirmacao?.Trim(), usuarioAtual.Email, StringComparison.OrdinalIgnoreCase))
        {
            throw ValidationExceptionFactory.Create(
                "Confirmacao", "Digite o e-mail da sua conta para confirmar a exclusão.");
        }

        if (exigirReautenticacao)
        {
            await ExigirReautenticacaoAsync(usuarioAtual, request.IdToken, cancellationToken);
        }

        var emailOriginal = usuarioAtual.Email;
        var emailAnonimizado = $"usuario-removido-{usuarioId:N}@anonimizado.local";

        var familiasSemMembros = await atomico.ExecutarAsync(async () =>
        {
            var usuario = await dbContext.Usuarios.SingleAsync(u => u.Id == usuarioId, cancellationToken);
            var participacoes = await dbContext.MembrosFamilia
                .Where(m => m.UsuarioId == usuarioId)
                .ToListAsync(cancellationToken);

            var semMembros = await ValidarSaidaDasFamiliasAsync(participacoes, cancellationToken);

            usuario.AnonimizarDados(emailAnonimizado);

            var utcNow = clock.UtcNow;
            var tokens = await dbContext.RefreshTokens
                .Where(t => t.UsuarioId == usuarioId && t.RevogadoEmUtc == null)
                .ToListAsync(cancellationToken);
            foreach (var token in tokens)
            {
                token.Revogar(utcNow);
            }

            dbContext.MembrosFamilia.RemoveRange(participacoes);
            await EncerrarFamiliasAsync(semMembros, cancellationToken);
            var removidos = await RemoverDadosPessoaisAsync(usuarioId, emailOriginal, cancellationToken);

            await dbContext.SaveChangesAsync(cancellationToken);

            // Depois da gravação: a própria remoção acima gera linhas de auditoria com o conteúdo
            // apagado (telefone, e-mail), que também precisam sair.
            await auditoria.RemoverConteudoAsync([usuarioId, .. removidos], cancellationToken);
            await auditoria.AnonimizarAutorAsync([emailOriginal, usuarioId.ToString()], emailAnonimizado, cancellationToken);
            await auditoria.RegistrarEventoAsync(EventoExclusaoConta, usuarioId, emailAnonimizado, familiaId: null, cancellationToken);
            return semMembros;
        }, cancellationToken);

        logger.LogInformation(
            "LGPD: conta {UsuarioId} excluída; {Familias} família(s) ficaram sem membros.", usuarioId, familiasSemMembros.Count);

        var (expurgadas, pendentes) = await ExpurgarFamiliasAsync(familiasSemMembros, cancellationToken);
        return new ExclusaoDadosResponse(true, expurgadas, pendentes);
    }

    /// <summary>
    /// Exclui a família (workspace) corrente com todos os dados. Só o administrador. Os demais
    /// membros perdem o acesso; as contas de usuário continuam existindo.
    /// </summary>
    public async Task<ExclusaoDadosResponse> ExcluirFamiliaAsync(
        ExcluirFamiliaRequest request, bool exigirReautenticacao, CancellationToken cancellationToken)
    {
        var usuarioId = ExigirUsuarioPessoa();
        var familiaId = ExigirFamiliaAdministrada();

        var usuario = await dbContext.Usuarios.AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == usuarioId && u.Ativo, cancellationToken)
            ?? throw new UnauthorizedAccessException("Usuário não autenticado.");
        var familia = await dbContext.Familias.AsNoTracking()
            .SingleOrDefaultAsync(f => f.Id == familiaId && f.Ativa, cancellationToken)
            ?? throw new KeyNotFoundException("Família não encontrada.");

        if (!string.Equals(request.Confirmacao?.Trim(), familia.Nome, StringComparison.Ordinal))
        {
            throw ValidationExceptionFactory.Create(
                "Confirmacao", "Digite o nome exato da família para confirmar a exclusão.");
        }

        if (exigirReautenticacao)
        {
            await ExigirReautenticacaoAsync(usuario, request.IdToken, cancellationToken);
        }

        await atomico.ExecutarAsync(async () =>
        {
            await EncerrarFamiliasAsync([familiaId], cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);
            await auditoria.RegistrarEventoAsync(EventoExclusaoFamilia, familiaId, usuario.Email, familiaId, cancellationToken);
            return true;
        }, cancellationToken);

        logger.LogInformation("LGPD: família {FamiliaId} excluída pelo usuário {UsuarioId}.", familiaId, usuarioId);

        var (expurgadas, pendentes) = await ExpurgarFamiliasAsync([familiaId], cancellationToken);
        return new ExclusaoDadosResponse(false, expurgadas, pendentes);
    }

    /// <summary>
    /// Expurga as famílias desativadas que ainda têm dados (rede de segurança da limpeza diária:
    /// cobre uma falha no expurgo imediato). Só entra a família com data de desativação, isto é,
    /// excluída pelo fluxo com confirmação; a desativada antes de o expurgo existir fica como está,
    /// sem acesso e com os dados guardados, até uma decisão manual.
    /// </summary>
    public async Task<int> ExpurgarFamiliasDesativadasAsync(CancellationToken cancellationToken)
    {
        var pendentes = await dbContext.Familias.AsNoTracking()
            .Where(f => !f.Ativa && f.DesativadaEmUtc != null)
            .Select(f => f.Id)
            .ToListAsync(cancellationToken);
        var (expurgadas, _) = await ExpurgarFamiliasAsync(pendentes, cancellationToken);
        return expurgadas;
    }

    private async Task<(int Expurgadas, int Pendentes)> ExpurgarFamiliasAsync(
        IReadOnlyCollection<Guid> familiasIds, CancellationToken cancellationToken)
    {
        var expurgadas = 0;
        var pendentes = 0;
        foreach (var familiaId in familiasIds)
        {
            try
            {
                // Em produção o conteúdo fica em arquivos_armazenados e sai no próprio expurgo; com o
                // armazenamento em disco (desenvolvimento), os arquivos são apagados em seguida.
                var caminhosAnexos = await dbContext.Anexos.IgnoreQueryFilters().AsNoTracking()
                    .Where(a => a.FamiliaId == familiaId)
                    .Select(a => a.CaminhoArquivo)
                    .ToListAsync(cancellationToken);

                var resultado = await dadosFamilia.ExpurgarAsync(familiaId, cancellationToken);
                await AnexoLimpeza.ApagarArquivosAsync(arquivosAnexos, caminhosAnexos, logger);
                expurgadas++;
                logger.LogInformation(
                    "LGPD: família {FamiliaId} expurgada ({Linhas} linhas removidas, {Auditoria} linhas de auditoria anonimizadas).",
                    familiaId, resultado.LinhasRemovidas, resultado.LinhasDeAuditoriaAnonimizadas);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // A família já está desativada (sem acesso); a limpeza diária repete o expurgo.
                pendentes++;
                dbContext.LimparChangeTracker();
                logger.LogError(ex, "LGPD: falha ao expurgar a família {FamiliaId}; a limpeza diária tentará de novo.", familiaId);
            }
        }

        return (expurgadas, pendentes);
    }

    /// <summary>
    /// Reautenticação: um id_token do Google da mesma conta, emitido há no máximo
    /// <see cref="JanelaReautenticacao"/>. Um access token roubado não basta para excluir a conta.
    /// </summary>
    private async Task ExigirReautenticacaoAsync(Usuario usuario, string? idToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(idToken))
        {
            throw ValidationExceptionFactory.Create(
                "IdToken", "Entre de novo com o Google para confirmar a exclusão.");
        }

        var google = await googleTokenValidator.ValidateAsync(idToken, cancellationToken);
        if (!string.Equals(google.Subject, usuario.GoogleSubject, StringComparison.Ordinal))
        {
            throw new ForbiddenException("A conta Google informada não é a desta sessão.");
        }

        if (google.ExpiraEmUtc is { } expira
            && expira - ValidadeIdTokenGoogle < clock.UtcNow - JanelaReautenticacao)
        {
            throw ValidationExceptionFactory.Create(
                "IdToken", "A confirmação pelo Google expirou. Entre de novo com o Google e repita a exclusão.");
        }
    }

    /// <summary>
    /// Confere, antes de qualquer alteração, se o usuário pode sair de cada família e devolve as
    /// que ficarão sem membros.
    /// </summary>
    private async Task<List<Guid>> ValidarSaidaDasFamiliasAsync(
        IReadOnlyCollection<MembroFamilia> participacoes,
        CancellationToken cancellationToken)
    {
        var familiasSemMembros = new List<Guid>();
        var familiaIds = participacoes.Select(p => p.FamiliaId).ToArray();
        var outrosMembros = await dbContext.MembrosFamilia.AsNoTracking()
            .Where(m => familiaIds.Contains(m.FamiliaId))
            .Select(m => new { m.Id, m.FamiliaId, m.Papel })
            .ToListAsync(cancellationToken);

        foreach (var participacao in participacoes)
        {
            var outros = outrosMembros
                .Where(m => m.FamiliaId == participacao.FamiliaId && m.Id != participacao.Id)
                .Select(m => m.Papel)
                .ToList();

            if (outros.Count == 0)
            {
                familiasSemMembros.Add(participacao.FamiliaId);
                continue;
            }

            if (participacao.Papel == PapelFamilia.Administrador && !outros.Contains(PapelFamilia.Administrador))
            {
                var nome = await dbContext.Familias
                    .Where(f => f.Id == participacao.FamiliaId)
                    .Select(f => f.Nome)
                    .SingleAsync(cancellationToken);

                throw new InvalidOperationException(
                    $"Você é o único administrador da família \"{nome}\". Torne outro membro administrador antes de excluir sua conta.");
            }
        }

        return familiasSemMembros;
    }

    /// <summary>
    /// Tira a família do ar na hora: desativa, remove as participações que restarem e revoga as API
    /// keys. O expurgo dos dados vem em seguida, fora desta transação.
    /// </summary>
    private async Task EncerrarFamiliasAsync(IReadOnlyCollection<Guid> familiasIds, CancellationToken cancellationToken)
    {
        if (familiasIds.Count == 0)
        {
            return;
        }

        var utcNow = clock.UtcNow;
        var familias = await dbContext.Familias
            .Where(f => familiasIds.Contains(f.Id))
            .ToListAsync(cancellationToken);
        foreach (var familia in familias)
        {
            familia.Desativar(utcNow);
        }

        var membros = await dbContext.MembrosFamilia
            .Where(m => familiasIds.Contains(m.FamiliaId))
            .ToListAsync(cancellationToken);
        dbContext.MembrosFamilia.RemoveRange(membros);

        // Sem vínculo de WhatsApp, o webhook deixa de reconhecer os telefones da família.
        dbContext.WhatsappUsuarios.RemoveRange(await dbContext.WhatsappUsuarios.IgnoreQueryFilters()
            .Where(w => familiasIds.Contains(w.FamiliaId)).ToListAsync(cancellationToken));

        var apiKeys = await dbContext.ApiKeys
            .Where(k => familiasIds.Contains(k.FamiliaId) && k.Ativo)
            .ToListAsync(cancellationToken);
        foreach (var apiKey in apiKeys)
        {
            apiKey.Revogar();
        }
    }

    /// <summary>
    /// Dados ligados ao usuário em todas as famílias (por isso sem o filtro de tenant). Devolve os
    /// ids removidos, para limpar o conteúdo deles na trilha de auditoria.
    /// </summary>
    private async Task<List<Guid>> RemoverDadosPessoaisAsync(Guid usuarioId, string email, CancellationToken cancellationToken)
    {
        var removidos = new List<Guid>();

        var whatsapp = await dbContext.WhatsappUsuarios.IgnoreQueryFilters()
            .Where(w => w.UsuarioId == usuarioId).ToListAsync(cancellationToken);
        dbContext.WhatsappUsuarios.RemoveRange(whatsapp);
        removidos.AddRange(whatsapp.Select(w => w.Id));

        var telefones = whatsapp.Select(w => w.Telefone).Distinct().ToArray();
        if (telefones.Length > 0)
        {
            dbContext.AlertasWhatsappEnviados.RemoveRange(await dbContext.AlertasWhatsappEnviados
                .Where(a => telefones.Contains(a.Telefone)).ToListAsync(cancellationToken));
        }

        var configAlertas = await dbContext.WhatsappConfigAlertas.IgnoreQueryFilters()
            .Where(w => w.UsuarioId == usuarioId).ToListAsync(cancellationToken);
        dbContext.WhatsappConfigAlertas.RemoveRange(configAlertas);
        removidos.AddRange(configAlertas.Select(w => w.Id));

        var push = await dbContext.PushSubscriptions.IgnoreQueryFilters()
            .Where(p => p.UsuarioId == usuarioId).ToListAsync(cancellationToken);
        dbContext.PushSubscriptions.RemoveRange(push);
        removidos.AddRange(push.Select(p => p.Id));

        var notificacoes = await dbContext.ConfiguracoesNotificacao.IgnoreQueryFilters()
            .Where(c => c.UsuarioId == usuarioId).ToListAsync(cancellationToken);
        dbContext.ConfiguracoesNotificacao.RemoveRange(notificacoes);
        removidos.AddRange(notificacoes.Select(c => c.Id));

        var preferenciasAlerta = await dbContext.PreferenciasAlerta.IgnoreQueryFilters()
            .Where(p => p.UsuarioId == usuarioId).ToListAsync(cancellationToken);
        dbContext.PreferenciasAlerta.RemoveRange(preferenciasAlerta);
        removidos.AddRange(preferenciasAlerta.Select(p => p.Id));

        // Mensagens e chamadas de ferramenta saem em cascata no banco.
        var conversas = await dbContext.AiConversas.IgnoreQueryFilters()
            .Where(c => c.UsuarioId == usuarioId).ToListAsync(cancellationToken);
        dbContext.AiConversas.RemoveRange(conversas);
        removidos.AddRange(conversas.Select(c => c.Id));

        dbContext.ConfirmacoesAgente.RemoveRange(await dbContext.ConfirmacoesAgente.IgnoreQueryFilters()
            .Where(c => c.UsuarioId == usuarioId).ToListAsync(cancellationToken));

        dbContext.AlertasDigitaisEnviados.RemoveRange(await dbContext.AlertasDigitaisEnviados
            .Where(a => a.UsuarioId == usuarioId).ToListAsync(cancellationToken));

        // Convites guardam o e-mail: saem os enviados para ele e os que ele aceitou.
        var convites = await dbContext.ConvitesFamilia
            .Where(c => c.EmailConvidado == email || c.UsuarioAceiteId == usuarioId).ToListAsync(cancellationToken);
        dbContext.ConvitesFamilia.RemoveRange(convites);
        removidos.AddRange(convites.Select(c => c.Id));

        return removidos;
    }

    private Guid ExigirUsuarioPessoa()
    {
        if (currentUser.AutenticadoPorApiKey || !Guid.TryParse(currentUser.UserId, out var usuarioId))
        {
            throw new ForbiddenException("Esta operação exige o login de um usuário.");
        }

        return usuarioId;
    }

    private Guid ExigirFamiliaAdministrada()
    {
        var familiaId = currentUser.WorkspaceId ?? currentUser.FamiliaId
            ?? throw new AuthenticationFailedException("Usuário sem família associada.");

        if (!string.Equals(currentUser.Papel, PapelFamilia.Administrador.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            throw new ForbiddenException("Apenas administradores do workspace podem executar esta ação.");
        }

        return familiaId;
    }
}
