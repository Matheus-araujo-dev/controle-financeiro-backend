using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Conciliacao;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Prévia somente leitura, pelas mesmas regras do fluxo único de importação: o que já foi importado,
/// o que bate com uma compra já lançada no cartão e o que a memória do estabelecimento sugere.
/// </summary>
public sealed class ImportarFaturaCartaoTool(IAppDbContext db, ImportacaoFaturaAgenteAppService importacao) : IFinanceTool
{
    public string Name => "importar_fatura_cartao";
    public string Description => "Gera preview de importação de fatura de cartão de crédito. Recebe os lançamentos extraídos de uma fatura (PDF ou digitados), identifica quais já foram importados e quais são novos e sugere, item a item, categoria, recebedor e pagador (memória do estabelecimento, histórico e IA configurada, igual à tela). Mostre as sugestões ao usuário antes de confirmar. Use quando o usuário enviar uma fatura ou pedir para importar lançamentos de cartão.";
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
        var lidos = ItensFaturaAgente.LerItens(itensNode, vencimento).Itens
            .Select(lido => new ItemFaturaAgente(lido.Item, lido.Chave))
            .ToArray();

        if (lidos.Length == 0)
            return JsonSerializer.Serialize(new { erro = "Nenhum item válido após validação de datas e valores." });

        PreviaFaturaAgente previa;
        try
        {
            previa = await importacao.PreverAsync(cartao.Id, vencimento, lidos, cancellationToken);
        }
        catch (ApplicationValidationException ex)
        {
            return JsonSerializer.Serialize(new { erro = string.Join(" ", ex.Errors.SelectMany(e => e.Value)) });
        }

        var preview = previa.Itens.Select(entry =>
        {
            var i = entry.Item;
            return new
            {
                dataTransacao = i.DataTransacao.ToString("dd/MM/yyyy"),
                descricao = i.Descricao,
                valor = i.Valor,
                parcela = i.QuantidadeParcelas > 1 ? $"{i.NumeroParcela}/{i.QuantidadeParcelas}" : (string?)null,
                jaImportado = entry.JaImportado,
                possivelDuplicata = entry.PossivelDuplicata,
                memoria = entry.Preferencias is { Origem: "memoria" },
                sugestao = entry.Sugestao is null ? null : new
                {
                    descricao = entry.Sugestao.Descricao,
                    categoria = entry.Sugestao.Categoria,
                    recebedor = entry.Sugestao.Recebedor,
                    pagador = entry.Sugestao.Pagador,
                    confianca = entry.Sugestao.Confianca,
                    origem = entry.Sugestao.Origem,
                    baixaConfianca = entry.Sugestao.BaixaConfianca,
                    motivoBaixaConfianca = entry.Sugestao.MotivoBaixaConfianca,
                    categoriaSugeridaNova = entry.Sugestao.CategoriaSugeridaNova,
                    recebedorSugeridoNovo = entry.Sugestao.RecebedorSugeridoNovo
                },
                chaveImportacao = entry.Chave
            };
        }).ToList();

        var novos = preview.Where(p => !p.jaImportado).ToList();
        var existentes = preview.Where(p => p.jaImportado).ToList();

        return JsonSerializer.Serialize(new
        {
            cartao = new { cartao.Id, cartao.Nome, cartao.Bandeira, cartao.NumeroFinal },
            vencimentoFatura = previa.Vencimento.ToString("dd/MM/yyyy"),
            faturaId = previa.FaturaId,
            faturaSeraCriada = previa.FaturaSeraCriada,
            statusFatura = previa.StatusFatura,
            totalItens = preview.Count,
            novos = novos.Count,
            jaImportados = existentes.Count,
            possiveisDuplicatas = preview.Count(p => p.possivelDuplicata),
            valorNovos = novos.Sum(n => n.valor),
            valorJaImportados = existentes.Sum(e => e.valor),
            itens = preview
        });
    }
}
