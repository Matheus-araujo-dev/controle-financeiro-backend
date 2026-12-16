using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Financeiro.Reembolsos;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.Reembolsos;
using ControleFinanceiro.Domain.Financeiro;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class CriarReembolsoTool(IReembolsoAppService reembolsoService) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "criar_reembolso";
    public string Description => "Cria reembolso a partir de uma conta a pagar existente. Gera contas a receber para os pagadores responsáveis. Quando parcelarIgual=true, distribui o reembolso nas mesmas datas das parcelas originais. Se a conta é ocorrência de despesa recorrente, pergunte ao usuário 'só esta ocorrência' ou 'toda a recorrência' (padrão: toda a recorrência — o reembolso vira recorrente e cada ocorrência, já gerada ou futura, ganha o seu; aplicarNaRecorrencia=false reembolsa só esta). Para reembolso a partir de conta a receber, use criar_reembolso_conta_receber.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "contaOrigemId":     { "type": "string",  "description": "ID (GUID) de qualquer parcela do grupo de contas a pagar de origem" },
            "parcelarIgual":     { "type": "boolean", "description": "Se true, gera uma conta a receber por parcela de origem (a partir da escolhida), vencendo na data da parcela ou, em compra no cartão, no vencimento da fatura dela. Se false, usa dataVencimento informado." },
            "valorTotal":        { "type": "number",  "description": "Valor total do reembolso em reais (pode diferir do valor original). Com parcelarIgual=true é o total da série, dividido igualmente entre as parcelas (valor da parcela × quantidade)." },
            "pagadoresIds":      { "type": "array", "items": { "type": "string" }, "description": "IDs (GUIDs) dos responsáveis que pagarão o reembolso" },
            "formaPagamentoId":  { "type": "string",  "description": "ID (GUID) da forma de pagamento" },
            "dataVencimento":    { "type": "string",  "description": "Data de vencimento yyyy-MM-dd (usado apenas quando parcelarIgual=false)" },
            "descricao":         { "type": "string",  "description": "Descrição do reembolso" },
            "observacao":        { "type": "string",  "description": "Observação opcional" },
            "recebedorId":       { "type": "string",  "description": "Membro que recebe o reembolso (ID ou nome). Padrão: o pagador/responsável da conta de origem. Não pode ser um dos pagadoresIds" },
            "aplicarNaRecorrencia": { "type": "boolean", "description": "Origem recorrente: true (padrão) = reembolso recorrente para toda a recorrência; false = só esta ocorrência" },
            "rateios":           { "type": "array", "items": { "type": "object", "properties": { "contaGerencialId": { "type": "string" }, "valor": { "type": "number" } } }, "description": "Rateio por conta gerencial de receita" }
          },
          "required": ["contaOrigemId", "valorTotal", "pagadoresIds", "formaPagamentoId", "descricao", "rateios"]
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

        var pagadoresNode = input?["pagadoresIds"]?.AsArray();
        if (pagadoresNode is null || pagadoresNode.Count == 0)
            return JsonSerializer.Serialize(new { erro = "Informe ao menos um pagador em pagadoresIds." });

        var pagadoresIds = new List<Guid>();
        foreach (var p in pagadoresNode)
        {
            if (Guid.TryParse(p?.GetValue<string>(), out var pid))
                pagadoresIds.Add(pid);
            else
                return JsonSerializer.Serialize(new { erro = $"ID de pagador inválido: {p}" });
        }

        if (!Guid.TryParse(input?["formaPagamentoId"]?.GetValue<string>(), out var formaPagamentoId))
            return JsonSerializer.Serialize(new { erro = "formaPagamentoId é obrigatório e deve ser um GUID válido." });

        var descricao = input?["descricao"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(descricao))
            return JsonSerializer.Serialize(new { erro = "descricao é obrigatória." });

        var observacao = input?["observacao"]?.GetValue<string>();

        Guid? recebedorId = null;
        var recebedorIdTexto = input?["recebedorId"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(recebedorIdTexto))
        {
            if (!Guid.TryParse(recebedorIdTexto, out var informado))
                return JsonSerializer.Serialize(new { erro = "recebedorId deve ser um GUID válido (ou o nome do membro)." });
            recebedorId = informado;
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

        bool? aplicarNaRecorrencia = input?["aplicarNaRecorrencia"] is JsonValue aplicarNode && aplicarNode.TryGetValue<bool>(out var aplicar)
            ? aplicar
            : null;

        var request = new CriarReembolsoContaPagarRequest(
            contaOrigemId,
            parcelarIgual,
            valorTotal,
            pagadoresIds,
            formaPagamentoId,
            dataVencimento,
            descricao,
            observacao,
            rateios,
            recebedorId,
            aplicarNaRecorrencia);

        try
        {
            var resultado = await reembolsoService.CriarReembolsoContaPagarAsync(request, cancellationToken);

            return JsonSerializer.Serialize(new
            {
                sucesso = true,
                grupoReembolsoId = resultado.GrupoReembolsoId,
                recorrente = resultado.Recorrente,
                totalContasGeradas = resultado.ContasReceber.Count,
                contasReceber = resultado.ContasReceber.Select(c => new
                {
                    id = c.Id,
                    pagador = c.PagadorNome,
                    parcela = $"{c.NumeroParcela}/{c.QuantidadeParcelas}",
                    valor = c.ValorLiquido,
                    vencimento = c.DataVencimento.ToString("yyyy-MM-dd"),
                    descricao = c.Descricao,
                    recebedor = c.RecebedorNome,
                    status = c.StatusContaId == StatusConta.FuturoId ? "Futuro" : "Pendente"
                }),
                dados = new { previaConfirmacao = MontarPrevia(resultado.ContasReceber.Select(c => (c.RecebedorNome, c.NumeroParcela, c.QuantidadeParcelas, c.DataVencimento, c.StatusContaId)), resultado.Recorrente) },
                mensagem = $"Reembolso criado com sucesso: {resultado.ContasReceber.Count} conta(s) a receber gerada(s), valor total R$ {valorTotal:N2}."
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

    internal static string MontarPrevia(IEnumerable<(string? Responsavel, int Parcela, int Total, DateOnly Vencimento, Guid? Status)> contas, bool recorrente = false)
    {
        var lista = contas.ToList();
        var responsavel = lista.Select(c => c.Responsavel).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
        var futuras = lista.Count(c => c.Status == StatusConta.FuturoId);
        var texto = $"Recebedor (quem recebe): {responsavel ?? "(não informado — a origem não tem responsável)"}; {lista.Count} conta(s) a receber";
        if (futuras > 0)
            texto += $"; {lista.Count - futuras} Pendente e {futuras} Futuro (viram Pendente quando o mês do vencimento chegar)";
        if (recorrente && lista.Count > 0)
        {
            var datas = lista.Select(c => c.Vencimento).OrderBy(d => d).ToList();
            texto += $"; reembolso RECORRENTE (toda a recorrência da despesa): {lista.Count} reembolso(s) de " +
                     $"{datas[0]:MM/yyyy} a {datas[^1]:MM/yyyy}, {lista.Count - futuras} Pendente e {futuras} Futuro; " +
                     "as próximas ocorrências da despesa ganham o reembolso automaticamente. Para só esta ocorrência, envie aplicarNaRecorrencia=false";
        }
        return texto + ".";
    }
}
