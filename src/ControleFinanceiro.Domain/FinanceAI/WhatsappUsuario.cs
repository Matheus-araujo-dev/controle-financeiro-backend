using System.Security.Cryptography;
using System.Text;
using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.FinanceAI;

public enum ResultadoConfirmacaoWhatsapp
{
    Confirmado,
    CodigoIncorreto,
    CodigoExpirado,
    TentativasEsgotadas,
    SemVerificacaoPendente
}

public sealed class WhatsappUsuario : TenantEntity
{
    public static readonly TimeSpan ValidadeCodigo = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan IntervaloEntreCodigos = TimeSpan.FromMinutes(1);
    public const int MaximoTentativasCodigo = 5;

    private WhatsappUsuario() { }

    public Guid UsuarioId { get; private set; }

    /// <summary>Número normalizado sem +, apenas dígitos: "5531999998888"</summary>
    public string Telefone { get; private set; } = string.Empty;

    /// <summary>
    /// true só depois que o dono do número devolveu, pelo próprio WhatsApp, o
    /// código enviado a ele. Mensagens recebidas e alertas usam apenas vínculos ativos.
    /// </summary>
    public bool Ativo { get; private set; }

    public DateTimeOffset? VerificadoEm { get; private set; }

    /// <summary>SHA-256 do código enviado ao número; nulo quando não há verificação pendente.</summary>
    public string? CodigoVerificacaoHash { get; private set; }

    public DateTimeOffset? CodigoExpiraEm { get; private set; }

    public DateTimeOffset? CodigoEnviadoEm { get; private set; }

    public int TentativasCodigo { get; private set; }

    public static WhatsappUsuario Criar(Guid familiaId, Guid usuarioId, string telefone)
    {
        var wup = new WhatsappUsuario
        {
            Id = Guid.NewGuid(),
            UsuarioId = usuarioId,
            Telefone = NormalizarTelefone(telefone),
            Ativo = false
        };
        wup.AtribuirFamilia(familiaId);
        return wup;
    }

    /// <summary>
    /// Registra o número informado e o código que foi enviado a ele. O vínculo
    /// fica inativo até <see cref="ConfirmarCodigo"/>: informar um número não
    /// prova que ele é de quem informou.
    /// </summary>
    public void IniciarVerificacao(string telefone, string codigo, DateTimeOffset agora)
    {
        Telefone = NormalizarTelefone(telefone);
        Ativo = false;
        VerificadoEm = null;
        CodigoVerificacaoHash = HashCodigo(codigo);
        CodigoExpiraEm = agora.Add(ValidadeCodigo);
        CodigoEnviadoEm = agora;
        TentativasCodigo = 0;
    }

    public bool VerificacaoPendente => !Ativo && CodigoVerificacaoHash is not null;

    /// <summary>Evita que o cadastro seja usado para disparar mensagens em série.</summary>
    public bool PodeEnviarNovoCodigo(DateTimeOffset agora) =>
        CodigoEnviadoEm is null || agora - CodigoEnviadoEm.Value >= IntervaloEntreCodigos;

    /// <summary>true quando o código é o pendente e ainda pode ser usado. Não altera o estado.</summary>
    public bool CodigoConfere(string codigo, DateTimeOffset agora) =>
        VerificacaoPendente
        && TentativasCodigo < MaximoTentativasCodigo
        && CodigoExpiraEm is { } expira && agora <= expira
        && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(CodigoVerificacaoHash!),
            Encoding.ASCII.GetBytes(HashCodigo(codigo)));

    public ResultadoConfirmacaoWhatsapp ConfirmarCodigo(string codigo, DateTimeOffset agora)
    {
        if (!VerificacaoPendente)
            return ResultadoConfirmacaoWhatsapp.SemVerificacaoPendente;

        if (CodigoExpiraEm is not { } expira || agora > expira)
            return ResultadoConfirmacaoWhatsapp.CodigoExpirado;

        if (TentativasCodigo >= MaximoTentativasCodigo)
            return ResultadoConfirmacaoWhatsapp.TentativasEsgotadas;

        if (!CodigoConfere(codigo, agora))
        {
            TentativasCodigo++;
            return ResultadoConfirmacaoWhatsapp.CodigoIncorreto;
        }

        Verificar(agora);
        return ResultadoConfirmacaoWhatsapp.Confirmado;
    }

    public void Verificar(DateTimeOffset momento)
    {
        Ativo = true;
        VerificadoEm = momento;
        LimparCodigo();
    }

    public void Desativar()
    {
        Ativo = false;
        LimparCodigo();
    }

    public static string NormalizarTelefone(string telefone) =>
        new string(telefone.Where(char.IsDigit).ToArray());

    private void LimparCodigo()
    {
        CodigoVerificacaoHash = null;
        CodigoExpiraEm = null;
        TentativasCodigo = 0;
    }

    private static string HashCodigo(string codigo) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(codigo.Trim())));
}
