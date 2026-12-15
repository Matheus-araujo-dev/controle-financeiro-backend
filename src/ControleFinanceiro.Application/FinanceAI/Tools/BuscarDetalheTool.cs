using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Application.Financeiro.Investimentos;
using ControleFinanceiro.Application.Financeiro.Planos;
using ControleFinanceiro.Application.PlanejamentoCompras;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Detalhe individual (o mesmo DTO da tela de edição/detalhe) de lançamento, plano,
/// investimento ou compra planejada — antes só havia listas resumidas.
/// </summary>
public sealed class BuscarDetalheTool(
    ContaPagarAppService contasPagar,
    ContaReceberAppService contasReceber,
    PlanoAppService planos,
    InvestimentoAppService investimentos,
    PlanejamentoCompraAppService compras,
    IClock clock) : IFinanceTool
{
    public string Name => "buscar_detalhe";
    public string Description => "Detalhe completo de um registro pelo ID, igual à tela: conta a pagar, conta a receber, plano de poupança, investimento ou compra planejada (inclui categoria, pagador, link, observação, rateios, reembolso e recorrência quando houver). Use o ID vindo das buscas/listagens.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "tipo": { "type": "string", "enum": ["conta_pagar", "conta_receber", "plano", "investimento", "compra_planejada"], "description": "Tipo do registro" },
            "id": { "type": "string", "description": "ID do registro (GUID)" }
          },
          "required": ["tipo", "id"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        var tipo = args.TextoObrigatorio("tipo", "tipo é obrigatório.").Trim().ToLowerInvariant();
        var id = args.IdObrigatorio("id");

        object? detalhe = tipo switch
        {
            "conta_pagar" or "pagar" => await contasPagar.ObterPorIdAsync(id, cancellationToken),
            "conta_receber" or "receber" => await contasReceber.ObterPorIdAsync(id, cancellationToken),
            "plano" => await planos.ObterPorIdAsync(id, cancellationToken),
            "investimento" => await investimentos.ObterPorIdAsync(id, cancellationToken),
            "compra_planejada" or "compra" => await compras.ObterPorIdAsync(id, cancellationToken),
            _ => throw new ArgumentException(
                $"tipo '{tipo}' inválido. Use: conta_pagar, conta_receber, plano, investimento ou compra_planejada.")
        };

        return detalhe is null
            ? RespostaFerramenta.NaoEncontrado("id", $"Nenhum registro do tipo {tipo} com esse ID nesta família.")
            : AgenteJson.Serializar(new { tipo, detalhe });
    }
}
