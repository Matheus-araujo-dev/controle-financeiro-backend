namespace ControleFinanceiro.Application.Common;

/// <summary>
/// Prazos de retenção da limpeza diária (SEG-11 e SEG-38). Ligada por padrão; dias &lt;= 0 desligam
/// só aquele item.
/// </summary>
public sealed class RetencaoDadosOptions
{
    public const string SectionName = "RetencaoDados";

    public bool Habilitada { get; init; } = true;

    /// <summary>Linhas da tabela de auditoria mais antigas que isto são apagadas.</summary>
    public int AuditoriaDias { get; init; } = 365;

    /// <summary>Arquivos recebidos para importação (WhatsApp/upload) mais antigos que isto são apagados.</summary>
    public int ArquivosImportacaoDias { get; init; } = 90;

    /// <summary>
    /// Registros de envio de fatura já terminados (concluídos, com falha ou cancelados) mais antigos
    /// que isto são apagados. A fatura e a revisão abertas pelo envio ficam.
    /// </summary>
    public int ImportacoesFaturaTerminadasDias { get; init; } = 30;
}
