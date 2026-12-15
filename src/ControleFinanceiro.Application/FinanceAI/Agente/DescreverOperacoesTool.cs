using ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;
using ControleFinanceiro.Application.FinanceAI.Tools;

namespace ControleFinanceiro.Application.FinanceAI.Agente;

/// <summary>
/// Registro de schemas: descreve TODAS as operações guiadas registradas
/// (campos, tipos, obrigatoriedade e valores aceitos) para agentes externos
/// planejarem a conversa. A lista vem do registro de operações (DI): operação
/// guiada nova entra aqui automaticamente, sem lista paralela para esquecer.
/// Sem filtro devolve o índice compacto de todas (cabe no teto de saída do
/// executor, PERF-03); com filtro, o detalhe completo da operação.
/// </summary>
public sealed class DescreverOperacoesTool(IEnumerable<IOperacaoAgente> operacoes) : IFinanceTool
{
    public string Name => "descrever_operacoes";

    public string Description =>
        "Lista todas as operações de escrita guiadas (lançar, alterar, cancelar, liquidar, estornar, transferir, fatura, duplicar, cancelar reembolso e qualquer outra registrada) com seus campos, tipos e o que é obrigatório. " +
        "Sem filtro é o índice de todas; informe 'operacao' para as descrições e valores aceitos de uma. Use para saber o que perguntar ao usuário antes de chamar uma operação.";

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

        object DescreverCampo(CampoOperacao c) => new
        {
            nome = c.Nome,
            tipo = c.Tipo.ToString().ToLowerInvariant(),
            obrigatorio = c.Obrigatorio,
            descricao = detalhado ? c.Descricao : null,
            valores = detalhado ? c.Valores : null,
            itens = c.Itens?.Select(DescreverCampo)
        };

        return Task.FromResult(AgenteJson.Serializar(new
        {
            protocolo = "1) chame a operação só com o que o usuário informou; 2) se status=incompleto, pergunte o que está em 'faltando'; " +
                "3) se status=aguardando_confirmacao, mostre o resumo e peça confirmação; 4) com o 'sim', repita a chamada com os mesmos dados e o código em 'confirmacao'." +
                (detalhado ? string.Empty : " Índice compacto: chame com 'operacao' para descrições e valores aceitos."),
            total = selecionadas.Count,
            operacoes = selecionadas
                .OrderBy(o => o.Nome, StringComparer.Ordinal)
                .Select(o => new
                {
                    nome = o.Nome,
                    titulo = o.Titulo,
                    descricao = detalhado ? o.Descricao : null,
                    campos = o.Campos.Select(DescreverCampo)
                        .Append(new
                        {
                            nome = Operacoes.OperacaoTool.CampoConfirmacao,
                            tipo = "texto",
                            obrigatorio = false,
                            descricao = detalhado
                                ? "Código devolvido em 'aguardando_confirmacao'; envie somente após o 'sim' explícito do usuário, com os mesmos dados."
                                : null,
                            valores = (IReadOnlyList<string>?)null,
                            itens = (IEnumerable<object>?)null
                        })
                })
        }));
    }
}
