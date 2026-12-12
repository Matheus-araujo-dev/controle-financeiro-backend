namespace ControleFinanceiro.Application.Common.Persistence;

/// <summary>
/// Detecta a perda de uma corrida entre gravações simultâneas dos mesmos registros:
/// violação de índice único (PostgreSQL 23505, SQLite 19) ou deadlock (PostgreSQL 40P01).
/// Com várias linhas no mesmo lote, duas transações podem travar uma à outra no índice
/// único antes de qualquer uma receber a violação; o PostgreSQL aborta uma delas com 40P01.
/// Percorre as exceções internas porque a estratégia de execução embrulha falhas transitórias.
/// </summary>
public static class ConflitoDeGravacaoConcorrente
{
    private const string Deadlock = "40P01";

    public static bool Eh(Exception exception)
    {
        for (var atual = exception; atual is not null; atual = atual.InnerException)
        {
            if (atual is Microsoft.EntityFrameworkCore.DbUpdateException dbUpdate && ViolacaoDeUnicidade.Eh(dbUpdate))
            {
                return true;
            }

            if (atual.GetType().GetProperty("SqlState")?.GetValue(atual)?.ToString() == Deadlock)
            {
                return true;
            }
        }

        return false;
    }
}
