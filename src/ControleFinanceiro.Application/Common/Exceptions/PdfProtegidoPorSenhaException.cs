namespace ControleFinanceiro.Application.Common.Exceptions;

/// <summary>
/// O PDF enviado está criptografado e a senha faltou ou não abre o arquivo. A API responde 400 com
/// um código próprio (<see cref="Codigo"/>) para o cliente pedir a senha sem reenviar o formulário.
/// </summary>
public sealed class PdfProtegidoPorSenhaException(bool senhaInformada) : Exception(senhaInformada
    ? "A senha informada não abre este PDF. Confira a senha e tente de novo."
    : "Este PDF é protegido por senha. Informe a senha para continuar.")
{
    public const string CodigoSenhaObrigatoria = "PDF_SENHA_OBRIGATORIA";
    public const string CodigoSenhaInvalida = "PDF_SENHA_INVALIDA";

    public bool SenhaInformada { get; } = senhaInformada;

    public string Codigo => SenhaInformada ? CodigoSenhaInvalida : CodigoSenhaObrigatoria;
}
