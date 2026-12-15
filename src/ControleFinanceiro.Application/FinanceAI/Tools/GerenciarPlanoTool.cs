using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.Financeiro.Planos;
using ControleFinanceiro.Contracts.Financeiro.Planos;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Adaptador do agente para planos de economia: delega ao <see cref="PlanoAppService"/> (ARQ-01),
/// inclusive o adiantamento de parcela, que gera a conta a pagar como na tela.
/// </summary>
public sealed class GerenciarPlanoTool(PlanoAppService planos, IClock clock) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "gerenciar_plano";
    public string Description => "Gerencia planos de economia: criar plano, adiantar parcela, retirar dinheiro ou cancelar. Para consultar planos, use buscar_planos.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "acao":              { "type": "string",  "enum": ["criar", "adiantar_parcela", "retirar", "cancelar"], "description": "Ação a executar" },
            "planoId":           { "type": "string",  "description": "ID do plano (obrigatório para adiantar_parcela, retirar e cancelar)" },
            "nome":              { "type": "string",  "description": "Nome do plano (criar)" },
            "descricao":         { "type": "string",  "description": "Descrição do plano (criar, opcional)" },
            "valorMensal":       { "type": "number",  "description": "Valor mensal a poupar em reais (criar)" },
            "numParcelas":       { "type": "integer", "description": "Número total de parcelas/meses (criar)" },
            "contaBancariaId":   { "type": "string",  "description": "ID da conta bancária caixa do plano (criar)" },
            "valor":             { "type": "number",  "description": "Valor a retirar do plano (retirar)" }
          },
          "required": ["acao"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        return args.Texto("acao") switch
        {
            "criar" => await CriarAsync(args, cancellationToken),
            "adiantar_parcela" => Resultado(await planos.AdiantarParcelaAsync(args.IdObrigatorio("planoId"), cancellationToken),
                p => $"Parcela adiantada. Progresso: {p.ParcelasPagas}/{p.NumParcelas}. Acumulado: R$ {p.TotalAcumulado:N2}."),
            "retirar" => Resultado(await planos.RetirarDinheiroAsync(
                    args.IdObrigatorio("planoId"),
                    new RetirarDinheiroRequest(args.Decimal("valor") ?? 0m),
                    cancellationToken),
                p => $"Retirada realizada. Saldo acumulado restante: R$ {p.TotalAcumulado:N2}."),
            "cancelar" => Resultado(await planos.CancelarAsync(args.IdObrigatorio("planoId"), cancellationToken),
                p => $"Plano '{p.Nome}' cancelado. Acumulado final: R$ {p.TotalAcumulado:N2}."),
            _ => RespostaFerramenta.AcaoInvalida("criar", "adiantar_parcela", "retirar", "cancelar")
        };
    }

    private async Task<string> CriarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var plano = await planos.CriarAsync(new CriarPlanoRequest(
            args.TextoObrigatorio("nome", "Nome do plano é obrigatório."),
            args.Texto("descricao"),
            args.Decimal("valorMensal") ?? 0m,
            args.Inteiro("numParcelas", 1) ?? 0,
            args.IdObrigatorio("contaBancariaId")), ct);

        return RespostaFerramenta.Sucesso(
            $"Plano '{plano.Nome}' criado: R$ {plano.ValorMensal:N2}/mês x {plano.NumParcelas} parcelas = R$ {plano.ValorTotal:N2} total.",
            new { planoId = plano.Id });
    }

    private static string Resultado(PlanoResumoResponse? plano, Func<PlanoResumoResponse, string> mensagem) =>
        plano is null
            ? RespostaFerramenta.NaoEncontrado("planoId", "Plano não encontrado.")
            : RespostaFerramenta.Sucesso(mensagem(plano), new { planoId = plano.Id });
}
