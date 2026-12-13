namespace ControleFinanceiro.Infrastructure.Armazenamento;

/// <summary>Lê um stream para memória parando no limite: nunca aloca mais que o permitido.</summary>
internal static class LeitorLimitado
{
    public static async Task<byte[]> LerAsync(Stream conteudo, int limiteBytes, string mensagemLimite, CancellationToken cancellationToken)
    {
        using var memoria = new MemoryStream();
        var buffer = new byte[81920];
        while (true)
        {
            var lidos = await conteudo.ReadAsync(buffer, cancellationToken);
            if (lidos == 0) break;
            if (memoria.Length + lidos > limiteBytes) throw new ArgumentException(mensagemLimite, nameof(conteudo));
            memoria.Write(buffer, 0, lidos);
        }

        if (memoria.Length == 0) throw new ArgumentException("Arquivo vazio nao e permitido.", nameof(conteudo));
        return memoria.ToArray();
    }
}
