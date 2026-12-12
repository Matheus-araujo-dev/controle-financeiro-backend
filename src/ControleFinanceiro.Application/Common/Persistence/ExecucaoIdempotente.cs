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

    public async Task<T> ExecutarAsync<T>(
        string operacao,
        string? chave,
        Func<Task<(Guid RecursoId, T Resultado)>> criar,
        Func<Guid, Task<T>> obterExistente,
        CancellationToken cancellationToken)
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

        var existente = await BuscarAsync(operacao, chave, cancellationToken);
        if (existente.HasValue)
        {
            return await obterExistente(existente.Value);
        }

        try
        {
            var resultado = await atomico.ExecutarAsync(async () =>
            {
                var criado = await criar();
                dbContext.ChavesIdempotencia.Add(ChaveIdempotencia.Criar(operacao, chave, criado.RecursoId));
                await dbContext.SaveChangesAsync(cancellationToken);
                return criado;
            }, cancellationToken);
            return resultado.Resultado;
        }
        catch (Exception ex) when (ConflitoDeGravacaoConcorrente.Eh(ex) || EhFalhaDeSerializacao(ex))
        {
            // Outra requisição com a mesma chave gravou primeiro (a transação desta foi desfeita e o
            // change tracker limpo por IAtomicOperation): devolve o que ela criou.
            var vencedora = await BuscarAsync(operacao, chave, cancellationToken);
            if (!vencedora.HasValue)
            {
                throw;
            }

            return await obterExistente(vencedora.Value);
        }
    }

    private Task<Guid?> BuscarAsync(string operacao, string chave, CancellationToken cancellationToken) =>
        dbContext.ChavesIdempotencia.AsNoTracking()
            .Where(x => x.Operacao == operacao && x.Chave == chave)
            .Select(x => (Guid?)x.RecursoId)
            .FirstOrDefaultAsync(cancellationToken);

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
