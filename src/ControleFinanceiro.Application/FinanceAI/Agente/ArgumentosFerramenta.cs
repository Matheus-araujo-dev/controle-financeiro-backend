using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

namespace ControleFinanceiro.Application.FinanceAI.Agente;

/// <summary>
/// Leitor de argumentos compartilhado pelas ferramentas (CC-01): aceita os formatos que a LLM
/// costuma enviar ("6", "45,90", "15/12/2026", "sim") e, quando o valor não serve, lança erro de
/// validação com o campo e uma mensagem em português — o executor o devolve como VALIDACAO, nunca
/// como exceção do .NET classificada como regra de negócio.
/// </summary>
public sealed class ArgumentosFerramenta
{
    private readonly JsonObject _json;
    private readonly DadosOperacao _dados;

    private ArgumentosFerramenta(JsonObject json, DateOnly hoje)
    {
        _json = json;
        _dados = new DadosOperacao(json, hoje);
    }

    public static ArgumentosFerramenta De(string? inputJson, DateOnly hoje)
    {
        JsonNode? no;
        try
        {
            no = string.IsNullOrWhiteSpace(inputJson) ? new JsonObject() : JsonNode.Parse(inputJson);
        }
        catch (JsonException)
        {
            throw ValidationExceptionFactory.Create("argumentos", "Os argumentos não são um JSON válido.");
        }

        return new ArgumentosFerramenta(no as JsonObject ?? new JsonObject(), hoje);
    }

    public bool Informado(string campo) => _dados.Informado(campo);

    /// <summary>O campo veio na chamada (mesmo null/vazio): ver <see cref="DadosOperacao.Presente"/>.</summary>
    public bool Presente(string campo) => _dados.Presente(campo);

    /// <summary>O campo veio explicitamente null (limpar), diferente de omitido ou de tipo errado.</summary>
    public bool Nulo(string campo) => _json.TryGetPropertyValue(campo, out var valor) && valor is null;

    /// <summary>
    /// Atualização parcial de campo anulável, igual à tela: campo omitido mantém
    /// <paramref name="atual"/>; campo presente com null ou "" limpa (null);
    /// campo presente com valor usa o valor lido por <paramref name="ler"/>.
    /// </summary>
    public T? OuAtual<T>(string campo, T? atual, Func<T?> ler) =>
        Presente(campo) ? ler() : atual;

    public string? Texto(string campo) => _dados.Texto(campo);

    public string TextoObrigatorio(string campo, string mensagem) =>
        Texto(campo) ?? throw ValidationExceptionFactory.Create(campo, mensagem);

    public Guid? Id(string campo)
    {
        var texto = Texto(campo);
        if (texto is null)
            return null;

        return Guid.TryParse(texto, out var id)
            ? id
            : throw ValidationExceptionFactory.Create(campo, $"'{texto}' não é um ID válido.");
    }

    public Guid IdObrigatorio(string campo) =>
        Id(campo) ?? throw ValidationExceptionFactory.Create(campo, $"{campo} é obrigatório.");

    public int? Inteiro(string campo, int? minimo = null, int? maximo = null)
    {
        var valor = Conferir(_dados.Inteiro(campo));
        if (valor is null)
            return null;

        if ((minimo.HasValue && valor < minimo) || (maximo.HasValue && valor > maximo))
            throw ValidationExceptionFactory.Create(campo, FaixaMensagem(campo, minimo, maximo));

        return valor;
    }

    public decimal? Decimal(string campo, decimal? minimo = null)
    {
        var valor = Conferir(_dados.Decimal(campo));
        if (valor is not null && minimo.HasValue && valor < minimo)
            throw ValidationExceptionFactory.Create(campo, $"{campo} deve ser maior ou igual a {minimo}.");

        return valor;
    }

    public bool? Booleano(string campo) => Conferir(_dados.Booleano(campo));

    public DateOnly? Data(string campo) => Conferir(_dados.Data(campo));

    /// <summary>Mês/ano de consulta: padrão do mês atual, faixa validada (1-12, 2000-2100).</summary>
    public (int Mes, int Ano) MesAno(DateOnly hoje) =>
        (Inteiro("mes", 1, 12) ?? hoje.Month, Inteiro("ano", 2000, 2100) ?? hoje.Year);

    public JsonArray? Lista(string campo) => _json[campo] as JsonArray;

    /// <summary>Valor de enum pelo nome, sem diferenciar maiúsculas nem acentos ("Jurídica" = "juridica").</summary>
    public T? Opcao<T>(string campo) where T : struct, Enum
    {
        var texto = Texto(campo);
        if (texto is null)
            return null;

        var normalizado = Referencias.CorrespondenciaTexto.Normalizar(texto).Replace(" ", string.Empty, StringComparison.Ordinal);
        foreach (var valor in Enum.GetValues<T>())
        {
            if (string.Equals(Referencias.CorrespondenciaTexto.Normalizar(valor.ToString()), normalizado, StringComparison.Ordinal))
                return valor;
        }

        var opcoes = string.Join(", ", Enum.GetNames<T>().Select(n => n.ToLowerInvariant()));
        throw ValidationExceptionFactory.Create(campo, $"'{texto}' não é válido para {campo}. Use: {opcoes}.");
    }

    private T? Conferir<T>(T? valor) where T : struct
    {
        if (_dados.ErrosFormato.Count > 0)
        {
            var erro = _dados.ErrosFormato[0];
            throw ValidationExceptionFactory.Create(erro.Campo, erro.Mensagem);
        }

        return valor;
    }

    private static string FaixaMensagem(string campo, int? minimo, int? maximo) => (minimo, maximo) switch
    {
        ({ } min, { } max) => $"{campo} deve ficar entre {min} e {max}.",
        ({ } min, null) => $"{campo} deve ser maior ou igual a {min}.",
        (null, { } max) => $"{campo} deve ser menor ou igual a {max}.",
        _ => $"{campo} inválido."
    };
}
