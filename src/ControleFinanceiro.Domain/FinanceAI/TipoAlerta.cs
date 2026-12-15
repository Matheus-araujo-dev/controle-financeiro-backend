namespace ControleFinanceiro.Domain.FinanceAI;

/// <summary>Metadados de um tipo de alerta configurável pelo usuário.</summary>
public sealed record DefinicaoTipoAlerta(
    string Codigo,
    string Nome,
    string Descricao,
    bool UsaAntecedencia,
    IReadOnlyList<int> AntecedenciasPadrao);

/// <summary>
/// Tipos de alerta configuráveis. Cada usuário escolhe, por tipo, se está ativo, os canais
/// (push, e-mail, tela inicial) e a antecedência em dias (<see cref="PreferenciaAlerta"/>).
/// </summary>
public static class TipoAlerta
{
    public const string ContaPagarVencendo = "ContaPagarVencendo";
    public const string ContaReceberVencendo = "ContaReceberVencendo";
    public const string FaturaFechando = "FaturaFechando";
    public const string FaturaVencendo = "FaturaVencendo";
    public const string RecorrenciaImportante = "RecorrenciaImportante";
    public const string ContasVencidas = "ContasVencidas";
    public const string LimiteCategoria = "LimiteCategoria";

    public const int AntecedenciaMaxima = 60;
    public const int MaximoAntecedencias = 10;

    public static IReadOnlyList<DefinicaoTipoAlerta> Todos { get; } =
    [
        new(ContaPagarVencendo, "Conta a pagar vencendo", "Contas a pagar em aberto que vencem hoje, amanhã ou em N dias.", true, [0, 1]),
        new(ContaReceberVencendo, "Conta a receber vencendo", "Contas a receber em aberto que vencem hoje, amanhã ou em N dias.", true, [0]),
        new(FaturaFechando, "Fatura de cartão fechando", "Faturas de cartão em aberto que fecham nos próximos dias.", true, [1]),
        new(FaturaVencendo, "Fatura de cartão vencendo", "Faturas de cartão não pagas que vencem nos próximos dias.", true, [0, 1]),
        new(RecorrenciaImportante, "Recorrências importantes", "Ocorrências das recorrências marcadas com \"avisar\" (ex.: DAS, honorários).", true, [0, 3]),
        new(ContasVencidas, "Contas vencidas não pagas", "Contas a pagar com vencimento passado que continuam em aberto.", false, []),
        new(LimiteCategoria, "Limite de categoria", "Categoria que atingiu 90% ou estourou a meta de orçamento do mês.", false, [])
    ];

    public static DefinicaoTipoAlerta? Obter(string? codigo) =>
        Todos.FirstOrDefault(t => string.Equals(t.Codigo, codigo, StringComparison.OrdinalIgnoreCase));
}
