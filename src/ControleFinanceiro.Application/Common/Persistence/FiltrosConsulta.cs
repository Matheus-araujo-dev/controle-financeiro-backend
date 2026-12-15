namespace ControleFinanceiro.Application.Common.Persistence;

/// <summary>Nomes dos filtros globais de consulta (podem ser ignorados um a um com IgnoreQueryFilters([...])).</summary>
public static class FiltrosConsulta
{
    /// <summary>Isolamento por família (workspace).</summary>
    public const string Tenant = "Tenant";

    /// <summary>Esconde o que está na lixeira (excluído e ainda restaurável).</summary>
    public const string Lixeira = "Lixeira";

    /// <summary>Para enxergar também o que está na lixeira, mantendo o isolamento por família.</summary>
    public static readonly string[] SomenteLixeira = [Lixeira];
}
