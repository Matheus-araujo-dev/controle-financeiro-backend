using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.Identidade;

public sealed class ApiKey : AuditableEntity
{
    private ApiKey()
    {
    }

    public string Nome { get; private set; } = string.Empty;

    public string KeyHash { get; private set; } = string.Empty;

    public string KeyPrefix { get; private set; } = string.Empty;

    public Guid FamiliaId { get; private set; }

    /// <summary>
    /// Membro da família dono da chave: a chave age como essa pessoa, com o papel atual dela
    /// na família (o escopo continua sendo o teto). Nulo nas chaves antigas, que seguem
    /// operando com o papel gravado em <see cref="Papel"/>.
    /// </summary>
    public Guid? UsuarioId { get; private set; }

    public string Papel { get; private set; } = "Agente";

    public string Escopo { get; private set; } = EscopoApiKey.Escrita;

    public bool Ativo { get; private set; }

    public DateTime? ExpiraEmUtc { get; private set; }

    public DateTime? UltimoUsoEmUtc { get; private set; }

    public static ApiKey Criar(string nome, string keyHash, string keyPrefix, Guid familiaId, string papel = "Agente", DateTime? expiraEmUtc = null, string escopo = EscopoApiKey.Escrita, Guid? usuarioId = null)
    {
        if (string.IsNullOrWhiteSpace(nome))
            throw new ArgumentException("Nome é obrigatório.", nameof(nome));

        if (string.IsNullOrWhiteSpace(keyHash))
            throw new ArgumentException("KeyHash é obrigatório.", nameof(keyHash));

        if (string.IsNullOrWhiteSpace(keyPrefix))
            throw new ArgumentException("KeyPrefix é obrigatório.", nameof(keyPrefix));

        if (familiaId == Guid.Empty)
            throw new ArgumentException("FamiliaId é obrigatório.", nameof(familiaId));

        if (usuarioId == Guid.Empty)
            throw new ArgumentException("UsuarioId inválido.", nameof(usuarioId));

        var escopoNormalizado = EscopoApiKey.Normalizar(escopo)
            ?? throw new ArgumentException("Escopo inválido. Use Leitura, Escrita ou Worker.", nameof(escopo));

        return new ApiKey
        {
            Escopo = escopoNormalizado,
            Nome = nome.Trim(),
            KeyHash = keyHash,
            KeyPrefix = keyPrefix,
            FamiliaId = familiaId,
            UsuarioId = usuarioId,
            Papel = string.IsNullOrWhiteSpace(papel) ? "Agente" : papel.Trim(),
            Ativo = true,
            ExpiraEmUtc = expiraEmUtc
        };
    }

    public bool EstaValida(DateTime utcNow) =>
        Ativo && (ExpiraEmUtc is null || ExpiraEmUtc > utcNow);

    public void RegistrarUso(DateTime utcNow) =>
        UltimoUsoEmUtc = utcNow;

    public void Revogar() => Ativo = false;
}