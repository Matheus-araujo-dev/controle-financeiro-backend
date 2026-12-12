using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Cadastros.Pessoas;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Importacao;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.Contracts.Financeiro.ImportacaoFatura;
using ControleFinanceiro.Domain.Identidade;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Resolve os nomes informados pelo agente e delega a gravação ao <see cref="ImportacaoFaturaService"/>,
/// o mesmo da tela: chave de importação, deduplicação contra contas já lançadas no cartão (INT-07),
/// bloqueio de fatura fechada e vencimento por item ficam num lugar só.
/// </summary>
public sealed class ConfirmarImportacaoFaturaCartaoTool(
    IAppDbContext db,
    ImportacaoFaturaService importacao,
    PessoaAppService pessoas) : IFinanceTool
{
    public string Name => "confirmar_importacao_fatura";
    public string Description => "Confirma a importação de lançamentos novos de uma fatura de cartão. Use APÓS o preview (importar_fatura_cartao) e APÓS o usuário confirmar, informando recebedor e conta gerencial. Apenas Administradores podem confirmar.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "cartaoNome": { "type": "string", "description": "Nome do cartão (ex: 'Mercado Pago')" },
            "dataVencimentoFatura": { "type": "string", "description": "Data de vencimento da fatura DD/MM/YYYY" },
            "recebedorNome": { "type": "string", "description": "Nome do recebedor padrão (fornecedor). Se não existir, será criado." },
            "contaGerencialNome": { "type": "string", "description": "Nome (descrição) da conta gerencial padrão para os lançamentos." },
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
                  "importarMesmoSeDuplicata": { "type": "boolean", "description": "Só quando o usuário confirmar que o item não é a mesma compra já lançada no cartão (padrão false)" }
                },
                "required": ["dataTransacao", "descricao", "valor"]
              }
            }
          },
          "required": ["cartaoNome", "dataVencimentoFatura", "recebedorNome", "contaGerencialNome", "itens"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        if (context.Papel != PapelFamilia.Administrador)
            return JsonSerializer.Serialize(new { erro = "Apenas administradores podem confirmar importações." });

        var input = JsonNode.Parse(inputJson);
        var cartaoNome = input?["cartaoNome"]?.GetValue<string>();
        var vencimentoStr = input?["dataVencimentoFatura"]?.GetValue<string>();
        var recebedorNome = input?["recebedorNome"]?.GetValue<string>();
        var contaGerencialNome = input?["contaGerencialNome"]?.GetValue<string>();
        var itensNode = input?["itens"]?.AsArray();

        if (string.IsNullOrWhiteSpace(cartaoNome))
            return JsonSerializer.Serialize(new { erro = "cartaoNome é obrigatório." });
        if (ItensFaturaAgente.LerData(vencimentoStr) is not { } vencimento)
            return JsonSerializer.Serialize(new { erro = "dataVencimentoFatura inválida. Use DD/MM/YYYY." });
        if (string.IsNullOrWhiteSpace(recebedorNome))
            return JsonSerializer.Serialize(new { erro = "recebedorNome é obrigatório." });
        if (string.IsNullOrWhiteSpace(contaGerencialNome))
            return JsonSerializer.Serialize(new { erro = "contaGerencialNome é obrigatório." });
        if (itensNode is null || itensNode.Count == 0)
            return JsonSerializer.Serialize(new { erro = "Nenhum item informado para importar." });

        var (cartao, _) = await ItensFaturaAgente.EncontrarCartaoAsync(db, cartaoNome, cancellationToken);

        if (cartao is null)
            return JsonSerializer.Serialize(new { erro = $"Cartão '{cartaoNome}' não encontrado." });

        var contaGerencialNomeLower = contaGerencialNome.ToLower();
        var contaGerencialId = await db.ContasGerenciais.AsNoTracking()
            .Where(c => c.Ativo && EF.Functions.Like(c.Descricao.ToLower(), $"%{contaGerencialNomeLower}%"))
            .Select(c => (Guid?)c.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (contaGerencialId is null)
        {
            var disponiveis = await db.ContasGerenciais.AsNoTracking()
                .Where(c => c.Ativo && !db.ContasGerenciais.Any(child => child.ContaPaiId == c.Id))
                .Select(c => c.Descricao)
                .Take(20)
                .ToListAsync(cancellationToken);
            return JsonSerializer.Serialize(new { erro = $"Conta gerencial '{contaGerencialNome}' não encontrada.", contasDisponiveis = disponiveis });
        }

        var leitura = ItensFaturaAgente.LerItens(itensNode, vencimento);
        var invalidos = leitura.PosicoesInvalidas;
        var itens = leitura.Itens
            .Select(lido => new ImportacaoFaturaItemConfirmar(
                lido.Item.DataTransacao, lido.Item.Descricao, lido.Item.Valor, lido.Chave,
                DataVencimentoFatura: vencimento,
                NumeroParcela: lido.Item.NumeroParcela,
                QuantidadeParcelas: lido.Item.QuantidadeParcelas,
                ImportarMesmoSeDuplicata: lido.ImportarMesmoSeDuplicata))
            .ToList();

        if (invalidos.Count > 0)
            return JsonSerializer.Serialize(new
            {
                erro = $"Itens sem data DD/MM/YYYY, descrição ou valor positivo: {string.Join(", ", invalidos)}. Corrija-os antes de confirmar."
            });

        var recebedorId = await ResolverOuCriarRecebedorAsync(recebedorNome, cancellationToken);

        ConfirmarImportacaoFaturaResponse resultado;
        try
        {
            resultado = await importacao.ConfirmarAsync(
                new ConfirmarImportacaoFaturaRequest(cartao.Id, recebedorId, itens, ContaGerencialPadraoId: contaGerencialId),
                context.FamiliaId,
                cancellationToken);
        }
        catch (ApplicationValidationException ex)
        {
            return JsonSerializer.Serialize(new { erro = string.Join(" ", ex.Errors.SelectMany(e => e.Value)) });
        }

        var avisos = new List<string>();
        if (resultado.ContasDuplicadas > 0)
            avisos.Add($"{resultado.ContasDuplicadas} item(ns) já tinham sido importados e foram ignorados.");
        if (resultado.ContasPossivelmenteDuplicadas > 0)
            avisos.Add($"{resultado.ContasPossivelmenteDuplicadas} item(ns) batem com compras já lançadas no cartão (mesma data, valor e parcela) e NÃO foram importados. " +
                       "Se o usuário confirmar que são compras diferentes, repita só esses itens com importarMesmoSeDuplicata=true.");
        if (resultado.ItensEmFaturaFechada > 0)
            avisos.Add($"{resultado.ItensEmFaturaFechada} item(ns) caem em fatura fechada ou paga e não foram importados; reabra a fatura antes, se for o caso.");

        return JsonSerializer.Serialize(new
        {
            sucesso = true,
            criadas = resultado.ContasCriadas,
            duplicadas = resultado.ContasDuplicadas,
            possivelmenteDuplicadas = resultado.ContasPossivelmenteDuplicadas,
            emFaturaFechada = resultado.ItensEmFaturaFechada,
            mensagem = $"Importação concluída: {resultado.ContasCriadas} lançamento(s) criado(s) no cartão {cartao.Nome}, vencimento {vencimento:dd/MM/yyyy}."
                + (avisos.Count > 0 ? " " + string.Join(" ", avisos) : "")
        });
    }

    private async Task<Guid> ResolverOuCriarRecebedorAsync(string nome, CancellationToken ct)
    {
        var nomeLower = nome.Trim().ToLower();
        var existente = await db.Pessoas.AsNoTracking()
            .Where(p => p.Ativo && EF.Functions.Like(p.Nome.ToLower(), nomeLower))
            .Select(p => p.Id)
            .FirstOrDefaultAsync(ct);

        if (existente != Guid.Empty)
            return existente;

        var nova = await pessoas.CriarAsync(
            new CriarPessoaRequest(
                nome.Trim(), PessoaTipo.Juridica, null, null, null,
                "Criado automaticamente pela importação via agente IA", [],
                EhPagador: false, EhRecebedor: true),
            ct);
        return nova.Id;
    }
}
