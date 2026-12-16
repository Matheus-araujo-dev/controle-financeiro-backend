using System.Globalization;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Financeiro.Faturas;
using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Contracts.Conciliacao;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Prévia do reembolso de um item da revisão de fatura pelo MESMO cálculo da tela
/// (<see cref="ConciliacaoFaturaAppService.PreviaReembolsoAsync"/>, <c>POST .../itens/{itemId}/previa-reembolso</c>):
/// uma linha por pagador e parcela, com valor e vencimento. Somente leitura.
/// </summary>
public sealed class PreviaReembolsoItemFaturaTool(ConciliacaoFaturaAppService conciliacao, FaturaCartaoAppService faturas, IReferenciaResolver referencias) : IFinanceTool
{
    public string Name => "previa_reembolso_item_fatura";
    public string Description => "Mostra, sem gravar, como fica o reembolso de um item da revisão de fatura antes de vincular ou criar com reembolso: uma linha por pagador e parcela (valor e vencimento), igual à prévia da tela. Valor padrão = valor do item; vencimento padrão = vencimento da fatura; parcelarIgual repete as parcelas da compra (exige contaPagarId para compra parcelada já lançada).";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "faturaId": { "type": "string", "description": "ID da fatura (GUID)" },
            "conciliacaoId": { "type": "string", "description": "ID da revisão/conciliação (GUID)" },
            "itemId": { "type": "string", "description": "ID do item pendente (GUID)" },
            "pagadoresNomes": { "type": "array", "items": { "type": "string" }, "description": "Quem deve reembolsar (nomes)." },
            "valorTotal": { "type": "number", "description": "Valor total do reembolso. Padrão: valor do item." },
            "parcelarIgual": { "type": "boolean", "description": "Parcelar igual à compra. Padrão false." },
            "dataVencimento": { "type": "string", "description": "DD/MM/YYYY ou AAAA-MM-DD. Padrão: vencimento da fatura." },
            "contaPagarId": { "type": "string", "description": "Lançamento já existente do item (vincular), para parcelar igual a ele." }
          },
          "required": ["faturaId", "conciliacaoId", "itemId", "pagadoresNomes"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson);
        if (!Guid.TryParse(input?["faturaId"]?.GetValue<string>(), out var faturaId))
            return RespostaFerramenta.NaoEncontrado("faturaId", "faturaId inválido.");
        if (!Guid.TryParse(input?["conciliacaoId"]?.GetValue<string>(), out var conciliacaoId))
            return RespostaFerramenta.NaoEncontrado("conciliacaoId", "conciliacaoId inválido.");
        if (!Guid.TryParse(input?["itemId"]?.GetValue<string>(), out var itemId))
            return RespostaFerramenta.NaoEncontrado("itemId", "itemId inválido.");

        var sessao = await conciliacao.ObterAsync(faturaId, conciliacaoId, cancellationToken);
        var item = sessao?.Itens.FirstOrDefault(i => i.Id == itemId);
        var vencimentoFatura = (await faturas.ObterPorIdAsync(faturaId, cancellationToken))?.DataVencimento;
        if (item is null || vencimentoFatura is null)
            return RespostaFerramenta.NaoEncontrado("itemId", "Item ou revisão não encontrados nesta fatura.");

        var pagadores = new List<Guid>();
        foreach (var nome in input?["pagadoresNomes"]?.AsArray().Select(n => n?.GetValue<string>()) ?? [])
        {
            if (string.IsNullOrWhiteSpace(nome)) continue;
            var resolvido = await referencias.ResolverAsync(TipoReferencia.Pessoa, nome, cancellationToken);
            if (resolvido.Status != StatusResolucao.Resolvida || resolvido.Item is null)
                return ErroFerramenta.Criar(CodigoErroFerramenta.ReferenciaNaoEncontrada,
                    resolvido.Status == StatusResolucao.Ambigua ? $"Pagador '{nome}' é ambíguo." : $"Pagador '{nome}' não encontrado.",
                    campo: "pagadoresNomes",
                    opcoes: resolvido.Candidatos.Select(c => new OpcaoSugerida(c.Nome, c.Nome)).ToList());
            pagadores.Add(resolvido.Item.Id);
        }

        var textoData = input?["dataVencimento"]?.GetValue<string>();
        DateOnly vencimento = vencimentoFatura.Value;
        if (!string.IsNullOrWhiteSpace(textoData)
            && !DateOnly.TryParseExact(textoData.Trim(), ["dd/MM/yyyy", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out vencimento))
            return ErroFerramenta.Criar(CodigoErroFerramenta.EntradaInvalida, "dataVencimento inválida. Use DD/MM/YYYY.", campo: "dataVencimento");

        Guid? contaPagarId = Guid.TryParse(input?["contaPagarId"]?.GetValue<string>(), out var conta) ? conta : null;
        var request = new PreviaReembolsoFaturaRequest(
            contaPagarId,
            input?["parcelarIgual"]?.GetValue<bool>() ?? false,
            input?["valorTotal"]?.GetValue<decimal>() ?? item.Valor,
            pagadores,
            vencimento);

        try
        {
            var previa = await conciliacao.PreviaReembolsoAsync(faturaId, conciliacaoId, itemId, request, cancellationToken);
            if (previa is null)
                return RespostaFerramenta.NaoEncontrado("itemId", "Item ou revisão não encontrados nesta fatura.");
            return AgenteJson.Serializar(new
            {
                sucesso = true,
                total = previa.Sum(p => p.Valor),
                linhas = previa.Select(p => new
                {
                    pagadorId = p.PagadorId,
                    pagador = p.PagadorNome,
                    parcela = $"{p.NumeroParcela}/{p.QuantidadeParcelas}",
                    valor = p.Valor,
                    vencimento = p.DataVencimento.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)
                })
            });
        }
        catch (ApplicationValidationException ex)
        {
            return ErroFerramenta.Criar(CodigoErroFerramenta.Validacao, string.Join(" ", ex.Errors.SelectMany(e => e.Value)));
        }
    }
}
