namespace ControleFinanceiro.Infrastructure.Armazenamento;

/// <summary>Onde ficam os arquivos (ARQ-02). Padrão: banco. "Local" grava em App_Data, só para desenvolvimento.</summary>
public sealed class ArmazenamentoOptions
{
    public const string SectionName = "Armazenamento";

    public string Provedor { get; set; } = "Banco";

    public bool UsaDiscoLocal => string.Equals(Provedor?.Trim(), "Local", StringComparison.OrdinalIgnoreCase);
}
