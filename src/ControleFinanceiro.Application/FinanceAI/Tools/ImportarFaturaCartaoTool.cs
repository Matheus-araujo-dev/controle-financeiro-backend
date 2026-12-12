using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class ImportarFaturaCartaoTool(IAppDbContext db) : IFinanceTool
{
    public string Name => "importar_fatura_cartao";
    public string Description => "Gera preview de importação de fatura de cartão de crédito. Recebe os lançamentos extraídos de uma fatura (PDF ou digitados) e identifica quais já foram importados e quais são novos. Use quando o usuário enviar uma fatura ou pedir para importar lançamentos de cartão.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "cartaoNome": { "type": "string", "description": "Nome do cartão (ex: 'Mercado Pago', 'Nubank'). Busca parcial, case-insensitive." },
            "dataVencimentoFatura": { "type": "string", "description": "Data de vencimento da fatura no formato DD/MM/YYYY" },
            "itens": {
              "type": "array",
              "description": "Lançamentos extraídos da fatura",
              "items": {
                "type": "object",
                "properties": {
                  "dataTransacao": { "type": "string", "description": "Data da transação DD/MM/YYYY" },
                  "descricao": { "type": "string", "description": "Descrição do lançamento" },
                  "valor": { "type": "number", "description": "Valor em reais (positivo)" },
                  "numeroParcela": { "type": "integer", "description": "Número da parcela atual (padrão 1)" },
                  "quantidadeParcelas": { "type": "integer", "description": "Total de parcelas (padrão 1)" }
                },
                "required": ["dataTransacao", "descricao", "valor"]
              }
            }
          },
          "required": ["cartaoNome", "dataVencimentoFatura", "itens"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson);
        var cartaoNome = input?["cartaoNome"]?.GetValue<string>();
        var vencimentoStr = input?["dataVencimentoFatura"]?.GetValue<string>();
        var itensNode = input?["itens"]?.AsArray();

        if (string.IsNullOrWhiteSpace(cartaoNome))
            return JsonSerializer.Serialize(new { erro = "cartaoNome é obrigatório." });

        if (ItensFaturaAgente.LerData(vencimentoStr) is not { } vencimento)
            return JsonSerializer.Serialize(new { erro = "dataVencimentoFatura inválida. Use DD/MM/YYYY." });

        if (itensNode is null || itensNode.Count == 0)
            return JsonSerializer.Serialize(new { erro = "Nenhum item informado." });

        var (cartao, cartoes) = await ItensFaturaAgente.EncontrarCartaoAsync(db, cartaoNome, cancellationToken);

        if (cartao is null)
        {
            var disponiveis = cartoes.Select(c => $"{c.Nome} ({c.Bandeira} ****{c.NumeroFinal})").ToList();
            return JsonSerializer.Serialize(new { erro = $"Cartão '{cartaoNome}' não encontrado.", cartoesDisponiveis = disponiveis });
        }

        // Itens sem data, descrição ou valor positivo ficam fora do preview.
        var keyedItems = ItensFaturaAgente.LerItens(itensNode, vencimento).Itens
            .Select(lido => (Item: lido.Item, Key: lido.Chave))
            .ToArray();

        if (keyedItems.Length == 0)
            return JsonSerializer.Serialize(new { erro = "Nenhum item válido após validação de datas e valores." });

        var chaves = keyedItems
            .Select(i => $"{cartao.Id}|{i.Key}")
            .ToHashSet();

        var jaImportadas = await db.ContasPagar
            .AsNoTracking()
            .Where(cp => cp.CartaoId == cartao.Id
                      && cp.ChaveSerieImportacaoCartao != null
                      && chaves.Contains(cp.ChaveSerieImportacaoCartao))
            .Select(cp => cp.ChaveSerieImportacaoCartao!)
            .ToListAsync(cancellationToken);

        var jaImportadasSet = jaImportadas.ToHashSet();

        var preview = keyedItems.Select(entry =>
        {
            var i = entry.Item;
            var chaveCompleta = $"{cartao.Id}|{entry.Key}";
            return new
            {
                dataTransacao = i.DataTransacao.ToString("dd/MM/yyyy"),
                descricao = i.Descricao,
                valor = i.Valor,
                parcela = i.QuantidadeParcelas > 1 ? $"{i.NumeroParcela}/{i.QuantidadeParcelas}" : (string?)null,
                jaImportado = jaImportadasSet.Contains(chaveCompleta),
                chaveImportacao = entry.Key
            };
        }).ToList();

        var novos = preview.Where(p => !p.jaImportado).ToList();
        var existentes = preview.Where(p => p.jaImportado).ToList();

        return JsonSerializer.Serialize(new
        {
            cartao = new { cartao.Id, cartao.Nome, cartao.Bandeira, cartao.NumeroFinal },
            vencimentoFatura = vencimento.ToString("dd/MM/yyyy"),
            totalItens = preview.Count,
            novos = novos.Count,
            jaImportados = existentes.Count,
            valorNovos = novos.Sum(n => n.valor),
            valorJaImportados = existentes.Sum(e => e.valor),
            itens = preview
        });
    }
}
