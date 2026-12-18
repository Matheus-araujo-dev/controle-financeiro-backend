namespace ControleFinanceiro.Application.FinanceAI.Agente;

/// <summary>Códigos estáveis de erro devolvidos à LLM; ela decide a próxima ação a partir deles.</summary>
public static class CodigoErroFerramenta
{
    public const string EntradaInvalida = "ENTRADA_INVALIDA";
    public const string ReferenciaNaoEncontrada = "REFERENCIA_NAO_ENCONTRADA";
    public const string ReferenciaAmbigua = "REFERENCIA_AMBIGUA";
    public const string Validacao = "VALIDACAO";
    public const string RegraNegocio = "REGRA_NEGOCIO";
    public const string FaturaIndisponivel = "FATURA_INDISPONIVEL";
    public const string ContaDuplicada = "CONTA_DUPLICADA";
    public const string Permissao = "PERMISSAO";
    public const string FerramentaDesconhecida = "FERRAMENTA_DESCONHECIDA";
    public const string ErroInterno = "ERRO_INTERNO";
}

public sealed record OpcaoSugerida(string Valor, string Rotulo, string? Detalhe = null);

public sealed record PendenciaCampo(
    string Campo,
    string Mensagem,
    IReadOnlyList<OpcaoSugerida>? Opcoes = null);

/// <summary>
/// Erro estruturado: além da mensagem, diz qual campo corrigir, quais valores
/// são válidos e qual o próximo passo — a LLM não precisa adivinhar.
/// "erro" continua sendo a mensagem em texto para compatibilidade.
/// </summary>
public static class ErroFerramenta
{
    public static string Criar(
        string codigo,
        string mensagem,
        string? campo = null,
        IReadOnlyList<OpcaoSugerida>? opcoes = null,
        string? proximoPasso = null,
        IReadOnlyList<PendenciaCampo>? pendencias = null) =>
        AgenteJson.Serializar(new
        {
            sucesso = false,
            erro = mensagem,
            codigo,
            campo,
            opcoes = opcoes is { Count: > 0 } ? opcoes : null,
            pendencias = pendencias is { Count: > 0 } ? pendencias : null,
            proximoPasso
        });
}
