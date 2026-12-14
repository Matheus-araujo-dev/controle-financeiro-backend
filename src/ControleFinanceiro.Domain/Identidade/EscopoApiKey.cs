namespace ControleFinanceiro.Domain.Identidade;

/// <summary>
/// O que uma API key pode fazer (R2-BE-34 e R2-BE-38). O escopo limita a chave além do papel:
/// uma chave só de leitura não grava nem pelo MCP nem pela API, e só a chave de worker opera a
/// fila do provedor de IA externo.
/// </summary>
public static class EscopoApiKey
{
    /// <summary>
    /// Chaves criadas antes de o escopo existir: continuam como eram (leitura, escrita e, se a
    /// configuração permitir, a fila do worker) até expirarem — toda chave tem validade de no
    /// máximo 1 ano. Não pode ser escolhido em chave nova.
    /// </summary>
    public const string Legado = "Legado";

    /// <summary>Consulta apenas: GET na API e ferramentas de leitura no MCP.</summary>
    public const string Leitura = "Leitura";

    /// <summary>Consulta e escrita (API e MCP). Não opera a fila do worker.</summary>
    public const string Escrita = "Escrita";

    /// <summary>Só a fila do worker do provedor de IA. Não lê nem grava dados financeiros.</summary>
    public const string Worker = "Worker";

    public const int TamanhoMaximo = 20;

    /// <summary>Escopos aceitos na criação de uma chave.</summary>
    public static readonly IReadOnlyList<string> Criaveis = [Leitura, Escrita, Worker];

    public static string? Normalizar(string? escopo) =>
        Criaveis.FirstOrDefault(e => string.Equals(e, escopo?.Trim(), StringComparison.OrdinalIgnoreCase));

    public static bool PermiteEscrita(string? escopo) =>
        Igual(escopo, Escrita) || Igual(escopo, Legado);

    public static bool PermiteLeitura(string? escopo) => !Igual(escopo, Worker);

    public static bool EhWorker(string? escopo) => Igual(escopo, Worker);

    public static bool EhLegado(string? escopo) => Igual(escopo, Legado);

    private static bool Igual(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
