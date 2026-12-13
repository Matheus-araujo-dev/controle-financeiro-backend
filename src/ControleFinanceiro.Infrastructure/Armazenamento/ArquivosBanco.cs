using System.Security.Cryptography;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Infrastructure.Armazenamento;

/// <summary>
/// Acesso à tabela <c>arquivos_armazenados</c> (ARQ-02). Gravação e leitura usam SQL direto para
/// não passar pelo change tracker do contexto do request (gravar um arquivo não pode salvar
/// alterações pendentes de quem chamou) e para ler o conteúdo em blocos, sem carregar o arquivo
/// inteiro. Os metadados são consultados pelo <see cref="DbSet{TEntity}"/>, com o filtro de
/// família (tenant) do <see cref="AppDbContext"/>.
/// </summary>
public sealed class ArquivosBanco(AppDbContext db, IClock clock, int tamanhoBloco = ArquivosBanco.TamanhoBlocoPadrao)
{
    public const string Tabela = "arquivos_armazenados";
    public const int TamanhoBlocoPadrao = 1024 * 1024;

    /// <summary>Teto de qualquer arquivo guardado; os limites de cada fluxo (10 MB nos anexos e importações) são menores.</summary>
    public const int TamanhoMaximoBytes = 25 * 1024 * 1024;

    private const int TamanhoMaximoNome = 255;
    private const string PrefixoChave = "banco:";

    /// <summary>Chave opaca gravada no registro de negócio (<c>Anexo.CaminhoArquivo</c>, <c>ImportacaoWhatsapp.CaminhoArquivo</c>).</summary>
    public static string Chave(Guid id) => PrefixoChave + id.ToString("N");

    /// <summary>Caminhos antigos (<c>App_Data/...</c>, do disco do container) não são chaves do banco.</summary>
    public static bool TentarLerChave(string? caminhoArquivo, out Guid id)
    {
        id = Guid.Empty;
        return caminhoArquivo is not null
            && caminhoArquivo.StartsWith(PrefixoChave, StringComparison.Ordinal)
            && Guid.TryParseExact(caminhoArquivo[PrefixoChave.Length..], "N", out id);
    }

    public async Task<ArquivoGravado> GravarAsync(
        Guid familiaId,
        string categoria,
        Guid id,
        string nomeArquivo,
        string contentType,
        byte[] conteudo,
        CancellationToken cancellationToken)
    {
        if (familiaId == Guid.Empty) throw new ArgumentException("Família é obrigatória para guardar o arquivo.", nameof(familiaId));
        if (id == Guid.Empty) throw new ArgumentException("Identificador do arquivo é obrigatório.", nameof(id));
        if (conteudo.Length == 0) throw new ArgumentException("Arquivo vazio não é permitido.", nameof(conteudo));
        if (conteudo.Length > TamanhoMaximoBytes) throw new ArgumentException("Arquivo excede o limite de armazenamento.", nameof(conteudo));

        var nome = nomeArquivo.Length > TamanhoMaximoNome ? nomeArquivo[^TamanhoMaximoNome..] : nomeArquivo;
        var tipo = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType.Trim();
        if (tipo.Length > 150) tipo = "application/octet-stream";
        var sha256 = Convert.ToHexString(SHA256.HashData(conteudo)).ToLowerInvariant();
        long tamanho = conteudo.Length;
        var criadoEm = clock.UtcNow;

        await db.Database.ExecuteSqlAsync(
            $$"""
            INSERT INTO arquivos_armazenados ("Id", "FamiliaId", "Categoria", "NomeArquivo", "ContentType", "TamanhoBytes", "Conteudo", "Sha256", "CreatedAtUtc")
            VALUES ({{id}}, {{familiaId}}, {{categoria}}, {{nome}}, {{tipo}}, {{tamanho}}, {{conteudo}}, {{sha256}}, {{criadoEm}})
            """,
            cancellationToken);

        return new ArquivoGravado(id, nome, tamanho, sha256);
    }

    /// <summary>
    /// Abre o conteúdo de um arquivo da família corrente. Sem workspace definido não encontra nada
    /// (filtro global de tenant). Devolve nulo se o arquivo não existir.
    /// </summary>
    public async Task<Stream?> AbrirLeituraAsync(Guid id, string categoria, CancellationToken cancellationToken)
    {
        var tamanho = await db.Set<ArquivoArmazenado>()
            .AsNoTracking()
            .Where(a => a.Id == id && a.Categoria == categoria)
            .Select(a => (long?)a.TamanhoBytes)
            .SingleOrDefaultAsync(cancellationToken);

        return tamanho is { } total ? new ConteudoArquivoBancoStream(this, id, total, tamanhoBloco) : null;
    }

    /// <summary>
    /// Link anônimo do agente (WhatsApp/MCP): o acesso depende do par exato id aleatório + nome,
    /// sem filtro de família, e só para arquivos gerados pelo agente.
    /// </summary>
    public async Task<byte[]?> LerArquivoAgenteAsync(Guid id, string nomeArquivo, CancellationToken cancellationToken)
    {
        var tamanho = await db.Set<ArquivoArmazenado>()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(a => a.Id == id && a.Categoria == CategoriaArquivo.Agente && a.NomeArquivo == nomeArquivo)
            .Select(a => (long?)a.TamanhoBytes)
            .SingleOrDefaultAsync(cancellationToken);
        if (tamanho is not { } total) return null;

        await using var stream = new ConteudoArquivoBancoStream(this, id, total, tamanhoBloco);
        using var memoria = new MemoryStream((int)total);
        await stream.CopyToAsync(memoria, cancellationToken);
        return memoria.ToArray();
    }

    /// <summary>
    /// Apaga um arquivo pela chave gravada no registro de negócio. Com workspace definido só apaga
    /// arquivo dessa família; sem workspace (rotina de retenção) apaga pela chave, que só vem do banco.
    /// </summary>
    public Task<int> RemoverAsync(Guid id, string categoria, CancellationToken cancellationToken)
    {
        var workspace = db.WorkspaceCorrente;
        return db.Set<ArquivoArmazenado>()
            .IgnoreQueryFilters()
            .Where(a => a.Id == id && a.Categoria == categoria && (workspace == null || a.FamiliaId == workspace))
            .ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>Apaga os arquivos de uma categoria criados antes de <paramref name="limiteUtc"/>, de todas as famílias.</summary>
    public Task<int> RemoverAnterioresAsync(string categoria, DateTime limiteUtc, CancellationToken cancellationToken) =>
        db.Set<ArquivoArmazenado>()
            .IgnoreQueryFilters()
            .Where(a => a.Categoria == categoria && a.CreatedAtUtc < limiteUtc)
            .ExecuteDeleteAsync(cancellationToken);

    internal byte[] LerBloco(Guid id, long inicio, int quantidade) =>
        ConsultaBloco(id, inicio, quantidade).AsEnumerable().FirstOrDefault() ?? [];

    internal async Task<byte[]> LerBlocoAsync(Guid id, long inicio, int quantidade, CancellationToken cancellationToken) =>
        (await ConsultaBloco(id, inicio, quantidade).ToListAsync(cancellationToken)).FirstOrDefault() ?? [];

    // substr(bytea, int, int) no PostgreSQL e substr(blob, int, int) no SQLite: só o bloco pedido
    // sai do banco. A coluna usa STORAGE EXTERNAL no PostgreSQL, o que torna o recorte barato.
    private IQueryable<byte[]> ConsultaBloco(Guid id, long inicio, int quantidade)
    {
        var posicao = checked((int)inicio + 1);
        return db.Database.SqlQuery<byte[]>(
            $$"""SELECT substr("Conteudo", {{posicao}}, {{quantidade}}) AS "Value" FROM arquivos_armazenados WHERE "Id" = {{id}}""");
    }
}

public sealed record ArquivoGravado(Guid Id, string NomeArquivo, long TamanhoBytes, string HashSha256);
