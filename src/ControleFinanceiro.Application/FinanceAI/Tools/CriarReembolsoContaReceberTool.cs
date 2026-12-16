using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Financeiro.Reembolsos;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.Reembolsos;
using ControleFinanceiro.Domain.Financeiro;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Sentido inverso de <see cref="CriarReembolsoTool"/>: a partir de uma conta a receber existente
/// (inclusive já recebida), gera contas a pagar de reembolso/repasse para os recebedores
/// responsáveis — o mesmo "Gerar Reembolso" da tela no formulário de conta a receber, chamando o
/// mesmo serviço da API. A confirmação em duas etapas é a genérica das escritas.
/// </summary>
public sealed class CriarReembolsoContaReceberTool(IReembolsoAppService reembolsoService) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "criar_reembolso_conta_receber";
    public string Description => "Cria reembolso a partir de uma conta a receber existente (inclusive já recebida). Gera contas a pagar para os recebedores responsáveis. Quando parcelarIgual=true, distribui o reembolso nas mesmas datas das parcelas originais. Para reembolso a partir de conta a pagar, use criar_reembolso.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "contaOrigemId":     { "type": "string",  "description": "ID (GUID) de qualquer parcela do grupo de contas a receber de origem" },
            "parcelarIgual":     { "type": "boolean", "description": "Se true, distribui nas mesmas datas das parcelas originais. Se false, usa dataVencimento informado." },
            "valorTotal":        { "type": "number",  "description": "Valor total do reembolso em reais (pode diferir do valor original)" },
            "recebedoresIds":    { "type": "array", "items": { "type": "string" }, "description": "IDs (GUIDs) dos responsáveis que receberão o reembolso" },
            "formaPagamentoId":  { "type": "string",  "description": "ID (GUID) da forma de pagamento" },
            "dataVencimento":    { "type": "string",  "description": "Data de vencimento yyyy-MM-dd (usado apenas quando parcelarIgual=false)" },
            "descricao":         { "type": "string",  "description": "Descrição do reembolso" },
            "observacao":        { "type": "string",  "description": "Observação opcional" },
            "pagadorId":         { "type": "string",  "description": "Membro que paga o repasse (ID ou nome). Padrão: o recebedor/responsável da conta de origem" },
            "rateios":           { "type": "array", "items": { "type": "object", "properties": { "contaGerencialId": { "type": "string" }, "valor": { "type": "number" } } }, "description": "Rateio por conta gerencial de despesa" }
          },
          "required": ["contaOrigemId", "valorTotal", "recebedoresIds", "formaPagamentoId", "descricao", "rateios"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson);

        if (!Guid.TryParse(input?["contaOrigemId"]?.GetValue<string>(), out var contaOrigemId))
            return JsonSerializer.Serialize(new { erro = "contaOrigemId é obrigatório e deve ser um GUID válido." });

        var valorTotal = input?["valorTotal"]?.GetValue<decimal>() ?? 0;
        if (valorTotal <= 0)
            return JsonSerializer.Serialize(new { erro = "valorTotal deve ser maior que zero." });

        var parcelarIgual = input?["parcelarIgual"]?.GetValue<bool>() ?? false;

        var recebedoresNode = input?["recebedoresIds"]?.AsArray();
        if (recebedoresNode is null || recebedoresNode.Count == 0)
            return JsonSerializer.Serialize(new { erro = "Informe ao menos um recebedor em recebedoresIds." });

        var recebedoresIds = new List<Guid>();
        foreach (var r in recebedoresNode)
        {
            if (Guid.TryParse(r?.GetValue<string>(), out var rid))
                recebedoresIds.Add(rid);
            else
                return JsonSerializer.Serialize(new { erro = $"ID de recebedor inválido: {r}" });
        }

        if (!Guid.TryParse(input?["formaPagamentoId"]?.GetValue<string>(), out var formaPagamentoId))
            return JsonSerializer.Serialize(new { erro = "formaPagamentoId é obrigatório e deve ser um GUID válido." });

        var descricao = input?["descricao"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(descricao))
            return JsonSerializer.Serialize(new { erro = "descricao é obrigatória." });

        var observacao = input?["observacao"]?.GetValue<string>();

        Guid? pagadorId = null;
        var pagadorIdTexto = input?["pagadorId"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(pagadorIdTexto))
        {
            if (!Guid.TryParse(pagadorIdTexto, out var informado))
                return JsonSerializer.Serialize(new { erro = "pagadorId deve ser um GUID válido (ou o nome do membro)." });
            pagadorId = informado;
        }

        var dataVencStr = input?["dataVencimento"]?.GetValue<string>();
        DateOnly dataVencimento = default;
        if (!parcelarIgual)
        {
            if (string.IsNullOrWhiteSpace(dataVencStr) || !DateOnly.TryParse(dataVencStr, out dataVencimento))
                return JsonSerializer.Serialize(new { erro = "dataVencimento é obrigatório quando parcelarIgual=false (formato yyyy-MM-dd)." });
        }

        var rateiosNode = input?["rateios"]?.AsArray();
        if (rateiosNode is null || rateiosNode.Count == 0)
            return JsonSerializer.Serialize(new { erro = "Informe ao menos um rateio." });

        var rateios = new List<RateioRequest>();
        foreach (var r in rateiosNode)
        {
            if (!Guid.TryParse(r?["contaGerencialId"]?.GetValue<string>(), out var cgId))
                return JsonSerializer.Serialize(new { erro = "contaGerencialId inválido em rateio." });
            var valor = r?["valor"]?.GetValue<decimal>() ?? 0;
            if (valor <= 0)
                return JsonSerializer.Serialize(new { erro = "Valor do rateio deve ser maior que zero." });
            rateios.Add(new RateioRequest(cgId, valor));
        }

        var request = new CriarReembolsoContaReceberRequest(
            contaOrigemId,
            parcelarIgual,
            valorTotal,
            recebedoresIds,
            formaPagamentoId,
            dataVencimento,
            descricao,
            observacao,
            rateios,
            pagadorId);

        try
        {
            var resultado = await reembolsoService.CriarReembolsoContaReceberAsync(request, cancellationToken);

            return JsonSerializer.Serialize(new
            {
                sucesso = true,
                grupoReembolsoId = resultado.GrupoReembolsoId,
                totalContasGeradas = resultado.ContasPagar.Count,
                contasPagar = resultado.ContasPagar.Select(c => new
                {
                    id = c.Id,
                    recebedor = c.RecebedorNome,
                    parcela = $"{c.NumeroParcela}/{c.QuantidadeParcelas}",
                    valor = c.ValorLiquido,
                    vencimento = c.DataVencimento.ToString("yyyy-MM-dd"),
                    descricao = c.Descricao,
                    pagador = c.PagadorNome,
                    status = c.StatusContaId == StatusConta.FuturoId ? "Futuro" : "Pendente"
                }),
                dados = new { previaConfirmacao = MontarPrevia(resultado.ContasPagar.Select(c => (c.PagadorNome, c.NumeroParcela, c.QuantidadeParcelas, c.DataVencimento, c.StatusContaId))) },
                mensagem = $"Reembolso criado com sucesso: {resultado.ContasPagar.Count} conta(s) a pagar gerada(s), valor total R$ {valorTotal:N2}."
            });
        }
        catch (ApplicationValidationException ex)
        {
            var erros = ex.Errors.SelectMany(e => e.Value).ToList();
            return JsonSerializer.Serialize(new { erro = string.Join(" ", erros) });
        }
        catch (InvalidOperationException ex)
        {
            return JsonSerializer.Serialize(new { erro = ex.Message });
        }
    }

    private static string MontarPrevia(IEnumerable<(string? Responsavel, int Parcela, int Total, DateOnly Vencimento, Guid? Status)> contas)
    {
        var lista = contas.ToList();
        var responsavel = lista.Select(c => c.Responsavel).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
        var futuras = lista.Count(c => c.Status == StatusConta.FuturoId);
        var texto = $"Pagador (quem paga): {responsavel ?? "(não informado — a origem não tem responsável)"}; {lista.Count} conta(s) a pagar";
        if (futuras > 0)
            texto += $"; {lista.Count - futuras} Pendente e {futuras} Futuro (viram Pendente quando o mês do vencimento chegar)";
        return texto + ".";
    }
}
