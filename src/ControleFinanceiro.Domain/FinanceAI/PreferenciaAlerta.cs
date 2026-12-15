using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.FinanceAI;

/// <summary>Valor (sem identidade) da preferência de um tipo de alerta.</summary>
public sealed record PreferenciaAlertaValor(
    string Tipo,
    bool Ativo,
    bool Push,
    bool Email,
    bool Tela,
    IReadOnlyList<int> AntecedenciasDias);

/// <summary>Preferência do usuário para um tipo de alerta (<see cref="TipoAlerta"/>).</summary>
public sealed class PreferenciaAlerta : TenantEntity
{
    private PreferenciaAlerta() { }

    public Guid UsuarioId { get; private set; }
    public string Tipo { get; private set; } = string.Empty;
    public bool Ativo { get; private set; }
    public bool Push { get; private set; }
    public bool Email { get; private set; }
    public bool Tela { get; private set; }

    /// <summary>Antecedências em dias, separadas por vírgula (ex.: "0,1").</summary>
    public string AntecedenciasDias { get; private set; } = string.Empty;

    public IReadOnlyList<int> Antecedencias => ParseAntecedencias(AntecedenciasDias);

    public static PreferenciaAlerta Criar(Guid familiaId, Guid usuarioId, PreferenciaAlertaValor valor)
    {
        var pref = new PreferenciaAlerta { Id = Guid.NewGuid(), UsuarioId = usuarioId };
        pref.AtribuirFamilia(familiaId);
        pref.Atualizar(valor);
        return pref;
    }

    public void Atualizar(PreferenciaAlertaValor valor)
    {
        var definicao = TipoAlerta.Obter(valor.Tipo)
            ?? throw new ArgumentException($"Tipo de alerta desconhecido: {valor.Tipo}.", nameof(valor));
        Tipo = definicao.Codigo;
        Ativo = valor.Ativo;
        Push = valor.Push;
        Email = valor.Email;
        Tela = valor.Tela;
        AntecedenciasDias = definicao.UsaAntecedencia ? FormatarAntecedencias(valor.AntecedenciasDias) : string.Empty;
    }

    public PreferenciaAlertaValor ParaValor() => new(Tipo, Ativo, Push, Email, Tela, Antecedencias);

    /// <summary>Normaliza: sem repetidos, em ordem e dentro de 0..<see cref="TipoAlerta.AntecedenciaMaxima"/>.</summary>
    public static string FormatarAntecedencias(IEnumerable<int>? dias)
    {
        var lista = (dias ?? []).ToList();
        if (lista.Any(d => d < 0 || d > TipoAlerta.AntecedenciaMaxima))
            throw new ArgumentException($"Antecedência deve ficar entre 0 e {TipoAlerta.AntecedenciaMaxima} dias.", nameof(dias));
        var distintos = lista.Distinct().Order().ToList();
        if (distintos.Count > TipoAlerta.MaximoAntecedencias)
            throw new ArgumentException($"Informe no máximo {TipoAlerta.MaximoAntecedencias} antecedências.", nameof(dias));
        return string.Join(',', distintos);
    }

    public static IReadOnlyList<int> ParseAntecedencias(string? texto) =>
        string.IsNullOrWhiteSpace(texto)
            ? []
            : texto.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => int.TryParse(s, out var d) ? d : -1)
                .Where(d => d >= 0)
                .Distinct()
                .Order()
                .ToList();
}
