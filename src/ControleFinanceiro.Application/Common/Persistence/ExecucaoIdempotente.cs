using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Common.Persistence;

/// <summary>
/// Executa uma criação de forma atômica e, quando o cliente envia uma chave de idempotência
/// (<c>Idempotency-Key</c>), grava a chave na mesma transação. Repetir a chave — duplo clique ou
/// reenvio depois de timeout, inclusive em paralelo — devolve o recurso criado da primeira vez
/// (INT-08): a segunda requisição concorrente esbarra no índice único da chave, a transação dela é
/// desfeita e o recurso da primeira é devolvido.
/// </summary>
public sealed class ExecucaoIdempotente(IAppDbContext dbContext, IAtomicOperation atomico)
{
    private const string FalhaDeSerializacao = "40001";
    private const int MaximoTentativas = 5;

    public async Task<T> ExecutarAsync<T>(
        string operacao,
        string? chave,
        Func<Task<(Guid RecursoId, T Resultado)>> criar,
        Func<Guid, Task<T>> obterExistente,
        CancellationToken cancellationToken,
        object? corpo = null)
    {
        if (string.IsNullOrWhiteSpace(chave))
        {
            return (await atomico.ExecutarAsync(criar, cancellationToken)).Resultado;
        }

        chave = chave.Trim();
        if (chave.Length > ChaveIdempotencia.TamanhoMaximoChave)
        {
            throw ValidationExceptionFactory.Create(
                "Idempotency-Key", $"A chave de idempotência deve ter no máximo {ChaveIdempotencia.TamanhoMaximoChave} caracteres.");
        }

        var hashCorpo = HashDoCorpo(corpo);
        for (var tentativa = 1; ; tentativa++)
        {
            var existente = await BuscarAsync(operacao, chave, cancellationToken);
            if (existente is not null)
            {
                ExigirMesmoCorpo(existente, hashCorpo);
                return await obterExistente(existente.RecursoId);
            }

            try
            {
                var resultado = await atomico.ExecutarAsync(async () =>
                {
                    var criado = await criar();
                    dbContext.ChavesIdempotencia.Add(ChaveIdempotencia.Criar(operacao, chave, criado.RecursoId, hashCorpo));
                    await dbContext.SaveChangesAsync(cancellationToken);
                    return criado;
                }, cancellationToken);
                return resultado.Resultado;
            }
            catch (Exception ex) when (
                (ConflitoDeGravacaoConcorrente.Eh(ex) || EhFalhaDeSerializacao(ex)) && tentativa < MaximoTentativas)
            {
                // Outra requisição com a mesma chave disputou a gravação (a transação desta foi desfeita e
                // o change tracker limpo por IAtomicOperation). No Postgres, a falha de serialização (40001)
                // pode chegar antes de a vencedora confirmar — ou abortar as duas —, então a chave ainda
                // pode não estar visível: espera um pouco e repete. Na próxima volta, se a vencedora já
                // gravou, o recurso dela é devolvido; senão, esta tenta criar de novo.
                await Task.Delay(TimeSpan.FromMilliseconds(20 * tentativa + Random.Shared.Next(0, 30)), cancellationToken);
            }
        }
    }

    private Task<ChaveIdempotencia?> BuscarAsync(string operacao, string chave, CancellationToken cancellationToken) =>
        dbContext.ChavesIdempotencia.AsNoTracking()
            .Where(x => x.Operacao == operacao && x.Chave == chave)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// R2-BE-13: a mesma chave com outro corpo é erro do cliente (chave reaproveitada), não repetição
    /// — devolver o recurso antigo esconderia que o novo pedido não foi atendido.
    /// </summary>
    private static void ExigirMesmoCorpo(ChaveIdempotencia registro, string? hashCorpo)
    {
        if (!registro.CorpoConfere(hashCorpo))
        {
            throw new InvalidOperationException(
                "Esta chave de idempotência já foi usada com outro conteúdo. Envie uma chave nova para um pedido diferente.");
        }
    }

    /// <summary>SHA-256 do corpo em JSON; a serialização do mesmo objeto é estável.</summary>
    internal static string? HashDoCorpo(object? corpo) =>
        corpo is null
            ? null
            : Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(corpo, corpo.GetType())));

    private static bool EhFalhaDeSerializacao(Exception exception)
    {
        for (var atual = exception; atual is not null; atual = atual.InnerException)
        {
            if (atual.GetType().GetProperty("SqlState")?.GetValue(atual)?.ToString() == FalhaDeSerializacao)
            {
                return true;
            }
        }

        return false;
    }
}
