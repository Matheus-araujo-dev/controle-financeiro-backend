using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Cadastros.Pessoas;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using Microsoft.EntityFrameworkCore;
using ControleFinanceiro.Domain.Identidade;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Resolve os nomes informados pelo agente e delega a gravação ao fluxo único de importação
/// (<see cref="ImportacaoFaturaAgenteAppService"/>), o mesmo da tela: abre a revisão da fatura e cria as
/// contas pelo lote — chave de importação, deduplicação contra compras já lançadas no cartão (INT-07),
/// parcelas futuras, memória do estabelecimento, pagador e bloqueio de fatura fechada ficam num lugar só.
/// </summary>
public sealed class ConfirmarImportacaoFaturaCartaoTool(
    ImportacaoFaturaAgenteAppService importacao,
    PessoaAvulsaAppService avulsas,
    IReferenciaResolver referencias) : IFinanceTool
{
    public string Name => "confirmar_importacao_fatura";
    public string Description => "Confirma a importação de lançamentos novos de uma fatura de cartão. Use APÓS o preview (importar_fatura_cartao) e APÓS o usuário confirmar. Cada item é categorizado como na tela: memória do estabelecimento, depois a sugestão da IA configurada (categoria, recebedor e pagador item a item). recebedorNome e contaGerencialNome são apenas padrões opcionais para itens que a IA não resolver; pagadorNome, se informado, vale para todos. Por item dá para sobrepor recebedor/pagador/categoria e informar rateio, recorrência, reembolso, pagadores adicionais e o que aprender, igual à tela de revisão. Apenas Administradores podem confirmar.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "cartaoNome": { "type": "string", "description": "Nome do cartão (ex: 'Mercado Pago')" },
            "dataVencimentoFatura": { "type": "string", "description": "Data de vencimento da fatura DD/MM/YYYY" },
            "recebedorNome": { "type": "string", "description": "Opcional: recebedor padrão (fornecedor) só para itens que memória e IA não resolverem. Se não existir, vira pessoa avulsa." },
            "contaGerencialNome": { "type": "string", "description": "Opcional: conta gerencial padrão só para itens que memória e IA não categorizarem." },
            "pagadorNome": { "type": "string", "description": "Nome do pagador (quem arca com as compras). Opcional: sem ele vale o pagador memorizado do estabelecimento, o pagador padrão do cartão ou o único pagador da família." },
            "itens": {
              "type": "array",
              "description": "Lançamentos a importar (apenas os novos, não os já importados)",
              "items": {
                "type": "object",
                "properties": {
                  "dataTransacao": { "type": "string", "description": "Data da transação DD/MM/YYYY" },
                  "descricao": { "type": "string", "description": "Descrição do lançamento" },
                  "valor": { "type": "number", "description": "Valor em reais (positivo)" },
                  "numeroParcela": { "type": "integer", "description": "Número da parcela atual (padrão 1)" },
                  "quantidadeParcelas": { "type": "integer", "description": "Total de parcelas (padrão 1)" },
                  "importarMesmoSeDuplicata": { "type": "boolean", "description": "Só quando o usuário confirmar que o item não é a mesma compra já lançada no cartão (padrão false)" },
                  "descricaoLancamento": { "type": "string", "description": "Descrição do lançamento criado (padrão: sugestão da IA/memória ou a da fatura)" },
        """ + LeitorOpcoesItemFatura.SchemaOpcoes + """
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
        var recebedorNome = input?["recebedorNome"]?.GetValue<string>();
        var contaGerencialNome = input?["contaGerencialNome"]?.GetValue<string>();
        var pagadorNome = input?["pagadorNome"]?.GetValue<string>();
        var itensNode = input?["itens"]?.AsArray();

        if (string.IsNullOrWhiteSpace(cartaoNome))
            return JsonSerializer.Serialize(new { erro = "cartaoNome é obrigatório." });
        if (ItensFaturaAgente.LerData(vencimentoStr) is not { } vencimento)
            return JsonSerializer.Serialize(new { erro = "dataVencimentoFatura inválida. Use DD/MM/YYYY." });
        if (itensNode is null || itensNode.Count == 0)
            return JsonSerializer.Serialize(new { erro = "Nenhum item informado para importar." });

        // INT-39: nomes resolvidos pelo mesmo resolvedor das outras ferramentas (determinístico, só
        // contas lançáveis de despesa); nome ambíguo devolve as candidatas em vez de escolher uma.
        var cartaoResolvido = await referencias.ResolverAsync(TipoReferencia.Cartao, cartaoNome, cancellationToken);
        if (cartaoResolvido.Status != StatusResolucao.Resolvida || cartaoResolvido.Item is not { } cartao)
            return ErroDeResolucao("Cartão", cartaoNome, cartaoResolvido);

        Guid? contaGerencialId = null;
        if (!string.IsNullOrWhiteSpace(contaGerencialNome))
        {
            var categoria = await referencias.ResolverAsync(TipoReferencia.CategoriaDespesa, contaGerencialNome, cancellationToken);
            if (categoria.Status != StatusResolucao.Resolvida || categoria.Item is null)
                return ErroDeResolucao("Conta gerencial", contaGerencialNome, categoria);
            contaGerencialId = categoria.Item.Id;
        }

        Guid? pagadorId = null;
        if (!string.IsNullOrWhiteSpace(pagadorNome))
        {
            var pagador = await referencias.ResolverAsync(TipoReferencia.Pessoa, pagadorNome, cancellationToken);
            if (pagador.Status != StatusResolucao.Resolvida || pagador.Item is null)
                return ErroDeResolucao("Pagador", pagadorNome, pagador);
            pagadorId = pagador.Item.Id;
        }

        var leitura = ItensFaturaAgente.LerItens(itensNode, vencimento);
        var invalidos = leitura.PosicoesInvalidas;
        if (invalidos.Count > 0)
            return JsonSerializer.Serialize(new
            {
                erro = $"Itens sem data DD/MM/YYYY, descrição ou valor positivo: {string.Join(", ", invalidos)}. Corrija-os antes de confirmar."
            });
        var leitorOpcoes = new LeitorOpcoesItemFatura(referencias);
        var itens = new List<ItemFaturaAgente>();
        var recebedoresNovos = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        for (var indice = 0; indice < leitura.Itens.Count; indice++)
        {
            var lido = leitura.Itens[indice];
            var (lidas, erroOpcoes) = await leitorOpcoes.LerAsync(
                itensNode[indice], lido.Item.Valor, vencimento, vencimento.Day, vencimento,
                lido.Item.Descricao, permitirRecebedorNovo: true, cancellationToken);
            if (erroOpcoes is not null)
                return JsonSerializer.Serialize(new { erro = $"Item {indice + 1} ({lido.Item.Descricao}): {erroOpcoes}" });

            var opcoes = lidas!.Opcoes;
            if (lidas.RecebedorNomeNovo is { } nomeNovo)
            {
                if (!recebedoresNovos.TryGetValue(nomeNovo, out var novoId))
                {
                    novoId = await CriarRecebedorAsync(nomeNovo, cancellationToken);
                    recebedoresNovos[nomeNovo] = novoId;
                }
                opcoes = opcoes with { RecebedorId = novoId };
            }
            itens.Add(new ItemFaturaAgente(lido.Item, lido.Chave, lido.ImportarMesmoSeDuplicata, opcoes));
        }

        Guid? recebedorId = null;
        if (!string.IsNullOrWhiteSpace(recebedorNome))
        {
            var recebedor = await referencias.ResolverAsync(TipoReferencia.Pessoa, recebedorNome, cancellationToken);
            if (recebedor.Status is StatusResolucao.Ambigua or StatusResolucao.Inativa)
                return ErroDeResolucao("Recebedor", recebedorNome, recebedor);
            recebedorId = recebedor.Item?.Id ?? await CriarRecebedorAsync(recebedorNome, cancellationToken);
        }

        ConfirmacaoFaturaAgente resultado;
        try
        {
            resultado = await importacao.ConfirmarAsync(cartao.Id, vencimento, itens, recebedorId, contaGerencialId, pagadorId, cancellationToken);
        }
        catch (ApplicationValidationException ex)
        {
            return JsonSerializer.Serialize(new { erro = string.Join(" ", ex.Errors.SelectMany(e => e.Value)) });
        }

        var avisos = new List<string>();
        if (resultado.Duplicadas > 0)
            avisos.Add($"{resultado.Duplicadas} item(ns) já tinham sido importados e foram ignorados.");
        if (resultado.PossivelmenteDuplicadas > 0)
            avisos.Add($"{resultado.PossivelmenteDuplicadas} item(ns) batem com compras já lançadas no cartão (data, valor e parcela) e NÃO foram importados. " +
                       "Se o usuário confirmar que são compras diferentes, repita só esses itens com importarMesmoSeDuplicata=true; eles também ficam pendentes na revisão da fatura, na tela.");
        if (resultado.EmFaturaFechada > 0)
            avisos.Add($"{resultado.EmFaturaFechada} item(ns) caem em fatura fechada ou paga e não foram importados; reabra a fatura antes, se for o caso.");
        if (resultado.Erros.Count > 0)
            avisos.Add($"{resultado.Erros.Count} item(ns) não foram importados: {string.Join(" ", resultado.Erros.Take(10))}");

        return JsonSerializer.Serialize(new
        {
            sucesso = resultado.Erros.Count == 0 || resultado.Criadas > 0,
            faturaId = resultado.FaturaId,
            conciliacaoId = resultado.ConciliacaoId,
            criadas = resultado.Criadas,
            duplicadas = resultado.Duplicadas,
            possivelmenteDuplicadas = resultado.PossivelmenteDuplicadas,
            emFaturaFechada = resultado.EmFaturaFechada,
            comErro = resultado.Erros.Count,
            mensagem = $"Importação concluída: {resultado.Criadas} lançamento(s) criado(s) no cartão {cartao.Nome}, vencimento {vencimento:dd/MM/yyyy}."
                + (avisos.Count > 0 ? " " + string.Join(" ", avisos) : "")
        });
    }

    private static string ErroDeResolucao(string tipo, string termo, ResolucaoReferencia resolucao) =>
        JsonSerializer.Serialize(new
        {
            erro = resolucao.Status == StatusResolucao.Ambigua
                ? $"{tipo} '{termo}' é ambíguo. Pergunte ao usuário qual das opções usar."
                : resolucao.Status == StatusResolucao.Inativa
                    ? $"{tipo} '{resolucao.Item?.Nome ?? termo}' está inativo e não pode ser usado em lançamentos. Reative no cadastro ou escolha outra opção ativa."
                    : $"{tipo} '{termo}' não encontrado.",
            candidatos = resolucao.Candidatos.Select(c => c.Nome).ToArray()
        });

    /// <summary>Recebedor desconhecido vira pessoa AVULSA (nunca cadastrada), reaproveitada pelo nome.</summary>
    private async Task<Guid> CriarRecebedorAsync(string nome, CancellationToken ct)
    {
        var avulsa = await avulsas.ObterOuCriarAsync(
            nome.Trim(), comoPagador: false, comoRecebedor: true, Domain.Cadastros.Pessoas.TipoPessoa.Juridica,
            "Registrada pela importação de fatura via agente IA", ct);
        referencias.Invalidar(TipoReferencia.Pessoa);
        return avulsa.Id;
    }
}
