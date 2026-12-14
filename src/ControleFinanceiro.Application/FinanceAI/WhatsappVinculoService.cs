using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Domain.FinanceAI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Application.FinanceAI;

public interface IWhatsappVinculoService
{
    /// <summary>
    /// Registra o número do usuário e envia a ele um código pelo bot. O vínculo
    /// só fica ativo quando o código volta pelo próprio número.
    /// </summary>
    Task<WhatsappUsuario> SolicitarAsync(
        Guid familiaId, Guid usuarioId, string telefone, string? emailDaConta, CancellationToken cancellationToken);

    /// <summary>
    /// Trata a mensagem recebida como resposta a um código pendente para o
    /// remetente. Devolve o texto a responder, ou null quando a mensagem não é
    /// uma confirmação (segue o fluxo normal).
    /// </summary>
    Task<string?> TentarConfirmarAsync(string telefoneRemetente, string? texto, CancellationToken cancellationToken);
}

/// <summary>
/// Vínculo de telefone por prova de posse: informar um número na tela não
/// ativa nada; quem ativa é a resposta com o código, vinda do próprio número.
/// </summary>
public sealed partial class WhatsappVinculoService(
    IAppDbContext db,
    IWhatsappOutboundService outbound,
    ILogger<WhatsappVinculoService> logger) : IWhatsappVinculoService
{
    /// <summary>Códigos que outras contas podem mandar ao mesmo número dentro do intervalo entre códigos.</summary>
    public const int MaximoCodigosPorNumeroNoIntervalo = 2;

    public const string MensagemAguardeNovoCodigo = "Aguarde um minuto antes de pedir um novo código.";
    public const string RespostaConfirmado = "Pronto! Este número está vinculado à sua conta do Controle Financeiro. Pode mandar suas mensagens por aqui.";
    public const string RespostaCodigoInvalido = "Código incorreto ou expirado. Peça um novo código na tela de WhatsApp do aplicativo.";

    public async Task<WhatsappUsuario> SolicitarAsync(
        Guid familiaId, Guid usuarioId, string telefone, string? emailDaConta, CancellationToken cancellationToken)
    {
        var numero = WhatsappUsuario.NormalizarTelefone(telefone);
        var agora = DateTimeOffset.UtcNow;

        var wup = await db.WhatsappUsuarios
            .FirstOrDefaultAsync(w => w.UsuarioId == usuarioId, cancellationToken);

        // Salvar de novo o número já confirmado não derruba o vínculo.
        if (wup is { Ativo: true } && wup.Telefone == numero)
            return wup;

        if (wup is not null && !wup.PodeEnviarNovoCodigo(agora))
            throw ValidationExceptionFactory.Create("telefone", MensagemAguardeNovoCodigo);

        // R2-BE-39: teto também por número de destino — várias contas não fazem a ponte mandar
        // mensagens em série para o mesmo telefone. Roda sem filtro de família.
        var enviosAoNumero = await db.WhatsappUsuarios.IgnoreQueryFilters().AsNoTracking()
            .Where(w => w.Telefone == numero && w.UsuarioId != usuarioId)
            .ToListAsync(cancellationToken);
        if (enviosAoNumero.Count(w => !w.PodeEnviarNovoCodigo(agora)) >= MaximoCodigosPorNumeroNoIntervalo)
            throw ValidationExceptionFactory.Create("telefone", MensagemAguardeNovoCodigo);

        var codigo = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

        if (wup is null)
        {
            wup = WhatsappUsuario.Criar(familiaId, usuarioId, numero);
            db.WhatsappUsuarios.Add(wup);
        }

        wup.IniciarVerificacao(numero, codigo, agora);
        await db.SaveChangesAsync(cancellationToken);

        var conta = MascararEmail(emailDaConta);
        await outbound.EnviarAsync(
            numero,
            $"Controle Financeiro: o código para vincular este WhatsApp{(conta is null ? "" : $" à conta {conta}")} é {codigo}. " +
            $"Responda esta conversa só com o código para confirmar (vale {WhatsappUsuario.ValidadeCodigo.TotalMinutes:0} minutos). " +
            "Se não foi você que pediu, ignore esta mensagem.",
            cancellationToken);

        return wup;
    }

    public async Task<string?> TentarConfirmarAsync(
        string telefoneRemetente, string? texto, CancellationToken cancellationToken)
    {
        var correspondencia = CodigoRegex().Match(texto ?? string.Empty);
        if (!correspondencia.Success)
            return null;

        var telefone = WhatsappUsuario.NormalizarTelefone(telefoneRemetente);
        var codigo = correspondencia.Groups["codigo"].Value;
        var agora = DateTimeOffset.UtcNow;

        // Webhook autenticado, antes de existir workspace: só as linhas deste remetente.
        var pendentes = await db.WhatsappUsuarios
            .IgnoreQueryFilters()
            .Where(w => w.Telefone == telefone && !w.Ativo && w.CodigoVerificacaoHash != null)
            .ToListAsync(cancellationToken);

        if (pendentes.Count == 0)
            return null;

        var confirmado = pendentes.FirstOrDefault(p => p.CodigoConfere(codigo, agora));
        if (confirmado is null)
        {
            foreach (var pendente in pendentes)
                pendente.ConfirmarCodigo(codigo, agora);
            await db.SaveChangesAsync(cancellationToken);
            return RespostaCodigoInvalido;
        }

        // Quem provou a posse do número fica com ele: um vínculo ativo de outra conta
        // (cadastro antigo, sem verificação) sai antes, por causa do índice único.
        var outrosAtivos = await db.WhatsappUsuarios
            .IgnoreQueryFilters()
            .Where(w => w.Telefone == telefone && w.Ativo && w.Id != confirmado.Id)
            .ToListAsync(cancellationToken);
        if (outrosAtivos.Count > 0)
        {
            foreach (var outro in outrosAtivos)
                outro.Desativar();
            await db.SaveChangesAsync(cancellationToken);
            logger.LogWarning(
                "Vínculo de WhatsApp de {Quantidade} outra(s) conta(s) desativado: o número foi confirmado pelo usuário {UsuarioId}.",
                outrosAtivos.Count, confirmado.UsuarioId);
        }

        confirmado.ConfirmarCodigo(codigo, agora);
        await db.SaveChangesAsync(cancellationToken);
        return RespostaConfirmado;
    }

    /// <summary>"maria.silva@gmail.com" → "m***@gmail.com": identifica a conta para o dono do número sem expor o endereço.</summary>
    internal static string? MascararEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
            return null;

        var arroba = email.IndexOf('@');
        return arroba <= 0 ? null : $"{email[0]}***{email[arroba..]}";
    }

    // A mensagem inteira precisa ser o código (com "confirmar"/"código" opcionais):
    // um valor de seis dígitos no meio de uma frase continua indo para o assistente.
    [GeneratedRegex(@"^\s*(?:confirmar|c[oó]digo)?\s*:?\s*(?<codigo>\d{6})\s*\.?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CodigoRegex();
}
