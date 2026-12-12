using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Common.Persistence;

/// <summary>Detecta violação de índice único sem depender do provedor (PostgreSQL 23505, SQLite 19).</summary>
public static class ViolacaoDeUnicidade
{
    public static bool Eh(DbUpdateException exception)
    {
        var inner = exception.InnerException;
        if (inner is null)
        {
            return false;
        }

        var tipo = inner.GetType();
        if (tipo.GetProperty("SqlState")?.GetValue(inner)?.ToString() == "23505")
        {
            return true;
        }

        return tipo.Name == "SqliteException" && tipo.GetProperty("SqliteErrorCode")?.GetValue(inner) is 19;
    }
}
