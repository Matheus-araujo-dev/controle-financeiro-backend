using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.Anexos;

public sealed class Anexo : TenantEntity
{
    private readonly List<AnexoVinculo> _vinculos = [];

    private Anexo() { }

    public string NomeArquivoOriginal { get; private set; } = string.Empty;
    public string CaminhoArquivo { get; private set; } = string.Empty;
    public string MimeType { get; private set; } = string.Empty;
    public long TamanhoBytes { get; private set; }
    public string HashSha256 { get; private set; } = string.Empty;
    public OrigemAnexo Origem { get; private set; }
    public Guid? ConversaAiId { get; private set; }
    public Guid? ImportacaoWhatsappId { get; private set; }
    public IReadOnlyCollection<AnexoVinculo> Vinculos => _vinculos;

    public const int TamanhoMaximoNome = 255;

    /// <summary>Nome longo demais é encurtado preservando a extensão (R2-BE-46), em vez de falhar na gravação.</summary>
    private static string LimitarNome(string nome)
    {
        if (nome.Length <= TamanhoMaximoNome) return nome;

        var extensao = Path.GetExtension(nome);
        if (extensao.Length is 0 or > 20) return nome[..TamanhoMaximoNome];
        return nome[..(TamanhoMaximoNome - extensao.Length)] + extensao;
    }

    public static Anexo Criar(
        string nomeArquivoOriginal,
        string caminhoArquivo,
        string mimeType,
        long tamanhoBytes,
        string hashSha256,
        OrigemAnexo origem,
        Guid? conversaAiId,
        Guid? importacaoWhatsappId,
        Guid? id = null)
    {
        if (string.IsNullOrWhiteSpace(nomeArquivoOriginal)) throw new ArgumentException("Nome do arquivo é obrigatório.", nameof(nomeArquivoOriginal));
        if (string.IsNullOrWhiteSpace(caminhoArquivo)) throw new ArgumentException("Caminho do arquivo é obrigatório.", nameof(caminhoArquivo));
        if (string.IsNullOrWhiteSpace(mimeType)) throw new ArgumentException("Tipo do arquivo é obrigatório.", nameof(mimeType));
        if (tamanhoBytes <= 0) throw new ArgumentOutOfRangeException(nameof(tamanhoBytes), "Arquivo vazio não é permitido.");
        if (hashSha256.Length != 64) throw new ArgumentException("Hash SHA-256 inválido.", nameof(hashSha256));

        return new Anexo
        {
            // O arquivo é gravado numa pasta com o Id do anexo antes de o registro existir (ARQ-07).
            Id = id is { } definido && definido != Guid.Empty ? definido : Guid.NewGuid(),
            NomeArquivoOriginal = LimitarNome(nomeArquivoOriginal.Trim()),
            CaminhoArquivo = caminhoArquivo.Trim(),
            MimeType = mimeType.Trim().ToLowerInvariant(),
            TamanhoBytes = tamanhoBytes,
            HashSha256 = hashSha256.Trim().ToLowerInvariant(),
            Origem = origem,
            ConversaAiId = conversaAiId,
            ImportacaoWhatsappId = importacaoWhatsappId
        };
    }

    public void Vincular(TipoEntidadeAnexo tipoEntidade, Guid entidadeId)
    {
        if (entidadeId == Guid.Empty) throw new ArgumentException("Entidade vinculada é obrigatória.", nameof(entidadeId));
        if (_vinculos.Any(x => x.TipoEntidade == tipoEntidade && x.EntidadeId == entidadeId)) return;

        _vinculos.Add(AnexoVinculo.Criar(Id, tipoEntidade, entidadeId));
    }
}