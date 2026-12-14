using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Anexos;
using ControleFinanceiro.Domain.Anexos;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Application.Anexos;

public sealed class AnexoAppService(
    IAppDbContext dbContext,
    IAnexoFileStorage fileStorage,
    ICurrentUser currentUser,
    ILogger<AnexoAppService> logger)
{
    private const int MaxFileBytes = 10 * 1024 * 1024;
    private static readonly IReadOnlyDictionary<string, string[]> AllowedExtensions =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["application/pdf"] = [".pdf"],
            ["image/jpeg"] = [".jpg", ".jpeg"],
            ["image/png"] = [".png"],
            ["image/webp"] = [".webp"],
            ["text/plain"] = [".txt"]
        };

    public async Task<IReadOnlyCollection<AnexoResponse>?> ListarAsync(
        string tipoEntidade,
        Guid entidadeId,
        CancellationToken cancellationToken)
    {
        var tipo = ParseTipoEntidade(tipoEntidade);
        if (!await EntidadeExisteAsync(tipo, entidadeId, cancellationToken)) return null;

        return await (
                from vinculo in dbContext.AnexoVinculos.AsNoTracking()
                join anexo in dbContext.Anexos.AsNoTracking() on vinculo.AnexoId equals anexo.Id
                where vinculo.TipoEntidade == tipo && vinculo.EntidadeId == entidadeId
                orderby anexo.CreatedAtUtc descending
                select Map(anexo))
            .ToArrayAsync(cancellationToken);
    }

    public async Task<AnexoResponse?> AdicionarAsync(
        string tipoEntidade,
        Guid entidadeId,
        string nomeArquivo,
        string mimeType,
        long tamanhoInformado,
        Stream conteudo,
        CancellationToken cancellationToken)
    {
        var tipo = ParseTipoEntidade(tipoEntidade);
        if (!await EntidadeExisteAsync(tipo, entidadeId, cancellationToken)) return null;

        // Mesmo workspace que os demais serviços usam (ARQ-07).
        var familiaId = dbContext.WorkspaceCorrente ?? currentUser.WorkspaceId ?? currentUser.FamiliaId
            ?? throw new InvalidOperationException("Familia nao identificada para o anexo.");
        var buffer = await LerEValidarAsync(nomeArquivo, mimeType, tamanhoInformado, conteudo, cancellationToken);

        // O Id do anexo é a pasta do arquivo: registro e arquivo ficam ligados (ARQ-07).
        var anexoId = Guid.NewGuid();
        var storage = await fileStorage.SaveAsync(
            familiaId,
            anexoId,
            nomeArquivo,
            buffer,
            cancellationToken);

        try
        {
            var anexo = Anexo.Criar(
                nomeArquivo,
                storage.CaminhoArquivo,
                mimeType,
                storage.TamanhoBytes,
                storage.HashSha256,
                OrigemAnexo.Manual,
                null,
                null,
                anexoId);
            anexo.Vincular(tipo, entidadeId);
            dbContext.Anexos.Add(anexo);
            await dbContext.SaveChangesAsync(cancellationToken);

            return Map(anexo);
        }
        catch
        {
            // Sem registro no banco, o arquivo seria órfão.
            await fileStorage.DeleteAsync(storage.CaminhoArquivo, CancellationToken.None);
            throw;
        }
    }

    public async Task<AnexoConteudoResult?> ObterConteudoAsync(Guid anexoId, CancellationToken cancellationToken)
    {
        var anexo = await dbContext.Anexos.AsNoTracking().SingleOrDefaultAsync(x => x.Id == anexoId, cancellationToken);
        if (anexo is null) return null;

        try
        {
            var stream = await fileStorage.OpenReadAsync(anexo.CaminhoArquivo, cancellationToken);
            return new AnexoConteudoResult(stream, anexo.MimeType, anexo.NomeArquivoOriginal);
        }
        catch (FileNotFoundException)
        {
            // Registro sem conteúdo (ex.: arquivo do disco do container, perdido no deploy antes
            // do ARQ-02): o cliente recebe 404 com explicação, não 500.
            return new AnexoConteudoResult(null, anexo.MimeType, anexo.NomeArquivoOriginal);
        }
    }

    public async Task<bool> ExcluirAsync(
        string tipoEntidade,
        Guid entidadeId,
        Guid anexoId,
        CancellationToken cancellationToken)
    {
        var tipo = ParseTipoEntidade(tipoEntidade);
        var anexo = await dbContext.Anexos
            .Include(x => x.Vinculos)
            .SingleOrDefaultAsync(x => x.Id == anexoId, cancellationToken);
        if (anexo is null) return false;

        var vinculo = anexo.Vinculos.SingleOrDefault(x => x.TipoEntidade == tipo && x.EntidadeId == entidadeId);
        if (vinculo is null) return false;

        dbContext.AnexoVinculos.Remove(vinculo);
        var removerArquivo = anexo.Vinculos.Count == 1;
        if (removerArquivo) dbContext.Anexos.Remove(anexo);
        await dbContext.SaveChangesAsync(cancellationToken);

        if (removerArquivo) await AnexoLimpeza.ApagarArquivosAsync(fileStorage, [anexo.CaminhoArquivo], logger);
        return true;
    }

    private async Task<bool> EntidadeExisteAsync(TipoEntidadeAnexo tipo, Guid id, CancellationToken cancellationToken)
    {
        return tipo switch
        {
            TipoEntidadeAnexo.ContaPagar => await dbContext.ContasPagar.AnyAsync(x => x.Id == id, cancellationToken),
            TipoEntidadeAnexo.ContaReceber => await dbContext.ContasReceber.AnyAsync(x => x.Id == id, cancellationToken),
            TipoEntidadeAnexo.FaturaCartao => await dbContext.FaturasCartao.AnyAsync(x => x.Id == id, cancellationToken),
            TipoEntidadeAnexo.CompraPlanejada => await dbContext.ComprasPlanejadas.AnyAsync(x => x.Id == id, cancellationToken),
            _ => false
        };
    }

    private static async Task<MemoryStream> LerEValidarAsync(
        string nomeArquivo,
        string mimeType,
        long tamanhoInformado,
        Stream conteudo,
        CancellationToken cancellationToken)
    {
        var normalizedMime = mimeType.Trim().ToLowerInvariant();
        var extension = Path.GetExtension(nomeArquivo).ToLowerInvariant();
        if (!AllowedExtensions.TryGetValue(normalizedMime, out var extensions) || !extensions.Contains(extension))
            throw ValidationExceptionFactory.Create("Arquivo", "Tipo de arquivo nao permitido. Use PDF, JPG, PNG, WEBP ou TXT.");
        if (tamanhoInformado <= 0 || tamanhoInformado > MaxFileBytes)
            throw ValidationExceptionFactory.Create("Arquivo", "O arquivo deve ter conteudo e no maximo 10 MB.");

        // R2-BE-28: lê no máximo o limite + 1 byte; um stream maior que o tamanho informado é
        // recusado sem ser copiado inteiro para a memória.
        var buffer = new MemoryStream((int)tamanhoInformado);
        var bloco = new byte[81920];
        int lidos;
        while ((lidos = await conteudo.ReadAsync(bloco, cancellationToken)) > 0)
        {
            buffer.Write(bloco, 0, lidos);
            if (buffer.Length > MaxFileBytes) break;
        }

        if (buffer.Length == 0 || buffer.Length > MaxFileBytes)
            throw ValidationExceptionFactory.Create("Arquivo", "O arquivo deve ter conteudo e no maximo 10 MB.");

        if (!AssinaturaConfere(normalizedMime, buffer.GetBuffer().AsSpan(0, (int)buffer.Length)))
            throw ValidationExceptionFactory.Create("Arquivo", "O conteudo do arquivo nao corresponde ao tipo informado.");

        buffer.Position = 0;
        return buffer;
    }

    /// <summary>Confere os bytes iniciais (magic bytes): o tipo declarado pelo cliente não basta (ARQ-07).</summary>
    internal static bool AssinaturaConfere(string mimeType, ReadOnlySpan<byte> conteudo) => mimeType switch
    {
        "application/pdf" => conteudo.StartsWith("%PDF-"u8),
        "image/jpeg" => conteudo.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]),
        "image/png" => conteudo.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
        "image/webp" => conteudo.Length >= 12 && conteudo.StartsWith("RIFF"u8) && conteudo.Slice(8, 4).SequenceEqual("WEBP"u8),
        "text/plain" => !conteudo[..Math.Min(conteudo.Length, 8192)].Contains((byte)0),
        _ => false
    };

    private static TipoEntidadeAnexo ParseTipoEntidade(string value) => value.Trim().ToLowerInvariant() switch
    {
        "contas-pagar" => TipoEntidadeAnexo.ContaPagar,
        "contas-receber" => TipoEntidadeAnexo.ContaReceber,
        "faturas" => TipoEntidadeAnexo.FaturaCartao,
        "compras-planejadas" => TipoEntidadeAnexo.CompraPlanejada,
        _ => throw ValidationExceptionFactory.Create("TipoEntidade", "Tipo de entidade de anexo invalido.")
    };

    private static AnexoResponse Map(Anexo anexo) => new(
        anexo.Id,
        anexo.NomeArquivoOriginal,
        anexo.MimeType,
        anexo.TamanhoBytes,
        anexo.Origem.ToString(),
        anexo.CreatedAtUtc,
        $"/api/v1/anexos/{anexo.Id}/conteudo");
}

/// <summary>Conteúdo do anexo; <see cref="Conteudo"/> nulo quando o registro existe mas o arquivo não.</summary>
public sealed record AnexoConteudoResult(Stream? Conteudo, string MimeType, string NomeArquivo)
{
    public const string MensagemArquivoIndisponivel = "O arquivo deste anexo não está mais disponível. Envie-o novamente.";
}