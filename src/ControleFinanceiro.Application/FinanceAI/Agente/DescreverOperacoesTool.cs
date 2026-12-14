using ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;
using ControleFinanceiro.Application.FinanceAI.Tools;

namespace ControleFinanceiro.Application.FinanceAI.Agente;

/// <summary>
/// Registro de schemas: descreve TODAS as operações guiadas registradas
/// (campos, tipos, obrigatoriedade e valores aceitos) para agentes externos
/// planejarem a conversa. A lista vem do registro de operações (DI): operação
/// guiada nova entra aqui automaticamente, sem lista paralela para esquecer.
/// </summary>
public sealed class DescreverOperacoesTool(IEnumerable<IOperacaoAgente> operacoes) : IFinanceTool
{
    public string Name => "descrever_operacoes";

    public string Description =>
        "Lista todas as operações de escrita guiadas (lançar, alterar, cancelar, liquidar, transferir, fatura, duplicar, cancelar reembolso e qualquer outra registrada) com seus campos, tipos e o que é obrigatório. " +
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

        return Task.FromResult(AgenteJson.Serializar(new
        {
            protocolo = "1) chame a operação só com o que o usuário informou; 2) se status=incompleto, pergunte o que está em 'faltando'; " +
                "3) se status=aguardando_confirmacao, mostre o resumo e peça confirmação; 4) com o 'sim', repita a chamada com os mesmos dados e o código em 'confirmacao'.",
            total = selecionadas.Count,
            operacoes = selecionadas
                .OrderBy(o => o.Nome, StringComparer.Ordinal)
                .Select(o => new
                {
                    nome = o.Nome,
                    titulo = o.Titulo,
                    descricao = o.Descricao,
                    campos = o.Campos
                        .Select(c => new
                        {
                            nome = c.Nome,
                            tipo = c.Tipo.ToString().ToLowerInvariant(),
                            obrigatorio = c.Obrigatorio,
                            descricao = c.Descricao,
                            valores = c.Valores
                        })
                        .Append(new
                        {
                            nome = Operacoes.OperacaoTool.CampoConfirmacao,
                            tipo = "texto",
                            obrigatorio = false,
                            descricao = "Código devolvido em 'aguardando_confirmacao'; envie somente após o 'sim' explícito do usuário, com os mesmos dados.",
                            valores = (IReadOnlyList<string>?)null
                        })
                })
        }));
    }
}
