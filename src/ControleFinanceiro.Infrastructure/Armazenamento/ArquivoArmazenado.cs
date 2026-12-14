using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Infrastructure.Armazenamento;

/// <summary>
/// Conteúdo de um arquivo guardado no PostgreSQL (ARQ-02): o disco do container é apagado a cada
/// deploy. É detalhe de infraestrutura atrás de <c>IAnexoFileStorage</c>, <c>IFileStorage</c> e
/// <c>IAgentFileService</c>; não entra na auditoria (não é <c>AuditableEntity</c>) e o conteúdo
/// nunca é carregado por consulta LINQ: a leitura é em blocos por <see cref="ArquivosBanco"/>.
/// </summary>
public sealed class ArquivoArmazenado : ITenantEntity
{
    private ArquivoArmazenado() { }

    public Guid Id { get; private set; }
    public Guid FamiliaId { get; private set; }
    public string Categoria { get; private set; } = string.Empty;
    public string NomeArquivo { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public long TamanhoBytes { get; private set; }
    public byte[] Conteudo { get; private set; } = [];
    public string Sha256 { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }

    public void AtribuirFamilia(Guid familiaId)
    {
        if (familiaId == Guid.Empty) throw new ArgumentException("Família é obrigatória.", nameof(familiaId));
        if (FamiliaId != Guid.Empty && FamiliaId != familiaId)
            throw new InvalidOperationException("O arquivo já pertence a outra família.");
        FamiliaId = familiaId;
    }
}

/// <summary>Origem do arquivo: separa as rotinas de limpeza e impede que um link sirva arquivo de outra área.</summary>
public static class CategoriaArquivo
{
    public const string Anexo = "anexo";
    public const string ImportacaoWhatsapp = "importacao-whatsapp";
    public const string Agente = "agente";
    public const string ImportacaoFatura = "importacao-fatura";
}
