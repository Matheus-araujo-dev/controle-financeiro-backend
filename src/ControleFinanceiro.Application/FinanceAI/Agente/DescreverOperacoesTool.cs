using ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;
using ControleFinanceiro.Application.FinanceAI.Tools;

namespace ControleFinanceiro.Application.FinanceAI.Agente;

/// <summary>
/// Registro de schemas: descreve as operações guiadas (campos, tipos,
/// obrigatoriedade e valores aceitos) para agentes externos planejarem a conversa.
/// </summary>
public sealed class DescreverOperacoesTool(IEnumerable<IOperacaoAgente> operacoes) : IFinanceTool
{
    public string Name => "descrever_operacoes";

    public string Description =>
        "Lista as operações de escrita guiadas (lançar despesa, receita, baixa, transferência) com seus campos, tipos e o que é obrigatório. " +
        "Use para saber o que perguntar ao usuário antes de chamar uma operação.";

    public string InputSchema =>
        """{"type":"object","properties":{"operacao":{"type":"string","description":"Nome de uma operação específica (opcional)."}}}""";

    public Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var filtro = AgenteJson.TentarObjeto(inputJson)?["operacao"]?.ToString();
        var selecionadas = operacoes
            .Where(o => string.IsNullOrWhiteSpace(filtro) || string.Equals(o.Nome, filtro.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (selecionadas.Count == 0)
        {
            return Task.FromResult(ErroFerramenta.Criar(
                CodigoErroFerramenta.EntradaInvalida,
                $"Operação '{filtro}' não existe.",
                campo: "operacao",
                opcoes: operacoes.Select(o => new OpcaoSugerida(o.Nome, o.Titulo)).ToList()));
        }

        // Sem filtro, a lista de todas as operações precisa caber no limite de saída
        // do executor: vão só nome/tipo/obrigatoriedade dos campos. Com o filtro de
        // uma operação, vão as descrições completas (inclusive dos itens de lista).
        var detalhado = !string.IsNullOrWhiteSpace(filtro);

        return Task.FromResult(AgenteJson.Serializar(new
        {
            protocolo = "1) chame a operação só com o que o usuário informou; 2) se status=incompleto, pergunte o que está em 'faltando'; " +
                "3) se status=aguardando_confirmacao, mostre o resumo e peça confirmação; 4) com o 'sim', repita a chamada com os mesmos dados e o código em 'confirmacao'.",
            operacoes = selecionadas.Select(o => new
            {
                nome = o.Nome,
                titulo = o.Titulo,
                descricao = o.Descricao,
                campos = o.Campos.Select(c => new
                {
                    nome = c.Nome,
                    tipo = c.Tipo.ToString().ToLowerInvariant(),
                    obrigatorio = c.Obrigatorio,
                    descricao = detalhado ? c.Descricao : null,
                    valores = c.Valores,
                    itens = c.Itens?.Select(i => new
                    {
                        nome = i.Nome,
                        tipo = i.Tipo.ToString().ToLowerInvariant(),
                        obrigatorio = i.Obrigatorio,
                        descricao = detalhado ? i.Descricao : null
                    })
                })
            })
        }));
    }
}
