using System.Globalization;
using System.Text;
using ControleFinanceiro.Application.FinanceAI.Tools;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

public enum TipoCampo
{
    Texto = 1,
    Numero = 2,
    Inteiro = 3,
    Booleano = 4,
    Data = 5,
    Referencia = 6,
    /// <summary>Lista de objetos (ex.: rateios, divisão entre pagadores, meios de pagamento divididos); os subcampos vão em <see cref="CampoOperacao.Itens"/>.</summary>
    Lista = 7
}

/// <summary>Contrato de um campo da operação (registro de schemas consultável pela LLM).</summary>
/// <param name="Itens">Subcampos de cada item, quando <paramref name="Tipo"/> é <see cref="TipoCampo.Lista"/>.</param>
public sealed record CampoOperacao(
    string Nome,
    TipoCampo Tipo,
    string Descricao,
    bool Obrigatorio = false,
    IReadOnlyList<string>? Valores = null,
    IReadOnlyList<CampoOperacao>? Itens = null);

public enum OrigemValor
{
    /// <summary>Dado informado pelo usuário/LLM.</summary>
    Informado = 1,
    /// <summary>Padrão do cadastro (ex.: categoria padrão do fornecedor).</summary>
    Cadastro = 2,
    /// <summary>Inferido dos lançamentos anteriores.</summary>
    Historico = 3,
    /// <summary>Única opção existente.</summary>
    UnicaOpcao = 4,
    /// <summary>Valor padrão da regra (ex.: data de hoje, 1 parcela).</summary>
    Padrao = 5,
    /// <summary>Identificado a partir da descrição (ex.: "Netflix" → fornecedor Netflix).</summary>
    Descricao = 6
}

public sealed record ValorPlano(string Campo, string Rotulo, string Exibicao, string Impressao, OrigemValor Origem);

/// <summary>
/// Resultado do planejamento: o que já está resolvido, o que falta perguntar
/// e o comando pronto para execução. Nada é gravado durante o planejamento.
/// </summary>
public sealed class PlanoOperacao
{
    private readonly List<ValorPlano> _valores = [];
    private readonly List<PendenciaCampo> _pendencias = [];
    private readonly List<string> _avisos = [];

    public IReadOnlyList<ValorPlano> Valores => _valores;
    public IReadOnlyList<PendenciaCampo> Pendencias => _pendencias;
    public IReadOnlyList<string> Avisos => _avisos;
    public bool Pronto => _pendencias.Count == 0;

    /// <summary>Comando concreto montado pela operação (só usado se Pronto).</summary>
    public object? Comando { get; set; }

    /// <param name="impressao">Valor canônico (IDs, números invariantes) usado no código de confirmação.</param>
    public void Definir(string campo, string rotulo, string exibicao, object? impressao, OrigemValor origem)
    {
        _valores.RemoveAll(v => v.Campo == campo);
        _valores.Add(new ValorPlano(campo, rotulo, exibicao, Canonizar(impressao), origem));
    }

    public void Pendente(string campo, string mensagem, IReadOnlyList<OpcaoSugerida>? opcoes = null)
    {
        if (_pendencias.Any(p => p.Campo == campo))
            return;
        _pendencias.Add(new PendenciaCampo(campo, mensagem, opcoes is { Count: > 0 } ? opcoes : null));
    }

    public void AdicionarPendencias(IEnumerable<PendenciaCampo> pendencias)
    {
        foreach (var p in pendencias)
            Pendente(p.Campo, p.Mensagem, p.Opcoes);
    }

    public void Avisar(string aviso)
    {
        if (!_avisos.Contains(aviso))
            _avisos.Add(aviso);
    }

    public bool PossuiPendencia(string campo) => _pendencias.Any(p => p.Campo == campo);

    public string ImpressaoDigital() =>
        string.Join("|", _valores.OrderBy(v => v.Campo, StringComparer.Ordinal).Select(v => $"{v.Campo}={v.Impressao}"));

    public string Resumo()
    {
        var sb = new StringBuilder();
        foreach (var v in _valores)
        {
            sb.Append("• ").Append(v.Rotulo).Append(": ").Append(v.Exibicao);
            var origem = DescreverOrigem(v.Origem);
            if (origem is not null)
                sb.Append(" (").Append(origem).Append(')');
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    public static string? DescreverOrigem(OrigemValor origem) => origem switch
    {
        OrigemValor.Cadastro => "padrão do cadastro",
        OrigemValor.Historico => "sugerido pelo histórico",
        OrigemValor.UnicaOpcao => "única opção cadastrada",
        OrigemValor.Padrao => "padrão",
        OrigemValor.Descricao => "identificado pela descrição",
        _ => null
    };

    private static string Canonizar(object? valor) => valor switch
    {
        null => string.Empty,
        decimal d => d.ToString("0.00", CultureInfo.InvariantCulture),
        DateOnly data => data.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        bool b => b ? "1" : "0",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => valor.ToString() ?? string.Empty
    };
}

/// <summary>
/// Operação de escrita guiada: a LLM envia o que souber; a operação resolve
/// nomes, aplica padrões inteligentes, aponta o que falta e só grava depois
/// da confirmação. As regras de negócio continuam nos serviços de aplicação.
/// </summary>
public interface IOperacaoAgente
{
    /// <summary>Nome da ferramenta exposta (chat, WhatsApp e MCP).</summary>
    string Nome { get; }

    string Titulo { get; }

    string Descricao { get; }

    IReadOnlyList<CampoOperacao> Campos { get; }

    Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken);

    Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken);
}
