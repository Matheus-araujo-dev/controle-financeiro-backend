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
    public string Description => "Gerencia planos de economia: criar, atualizar, adiantar parcela, retirar dinheiro ou cancelar. Criar/atualizar aceitam formaPagamentoId, recebedorId e contaGerencialId (gerar conta a pagar ao adiantar, como na tela); na atualização, campo omitido mantém o atual e null limpa anulável. Para consultar planos, use buscar_planos.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "acao":              { "type": "string",  "enum": ["criar", "atualizar", "adiantar_parcela", "retirar", "cancelar"], "description": "Ação a executar" },
            "planoId":           { "type": "string",  "description": "ID do plano (obrigatório para atualizar, adiantar_parcela, retirar e cancelar)" },
            "nome":              { "type": "string",  "description": "Nome do plano (criar)" },
            "descricao":         { "type": "string",  "description": "Descrição do plano (criar, opcional)" },
            "valorMensal":       { "type": "number",  "description": "Valor mensal a poupar em reais (criar)" },
            "numParcelas":       { "type": "integer", "description": "Número total de parcelas/meses (criar)" },
            "contaBancariaId":   { "type": "string",  "description": "ID da conta bancária caixa do plano (criar)" },
            "valor":             { "type": "number",  "description": "Valor a retirar do plano (retirar)" },
            "formaPagamentoId":  { "type": "string",  "description": "Forma de pagamento da conta a pagar gerada ao adiantar (criar/atualizar, opcional; nome ou ID; null limpa)" },
            "recebedorId":       { "type": "string",  "description": "Recebedor da conta a pagar gerada ao adiantar (criar/atualizar, opcional; nome ou ID; null limpa)" },
            "contaGerencialId":  { "type": "string",  "description": "Categoria de despesa da conta a pagar gerada ao adiantar (criar/atualizar, opcional; nome ou ID; null limpa)" }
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
            "atualizar" => await AtualizarAsync(args, cancellationToken),
            "adiantar_parcela" => Resultado(await planos.AdiantarParcelaAsync(args.IdObrigatorio("planoId"), cancellationToken),
                p => $"Parcela adiantada. Progresso: {p.ParcelasPagas}/{p.NumParcelas}. Acumulado: R$ {p.TotalAcumulado:N2}."),
            "retirar" => Resultado(await planos.RetirarDinheiroAsync(
                    args.IdObrigatorio("planoId"),
                    new RetirarDinheiroRequest(args.Decimal("valor") ?? 0m),
                    cancellationToken),
                p => $"Retirada realizada. Saldo acumulado restante: R$ {p.TotalAcumulado:N2}."),
            "cancelar" => Resultado(await planos.CancelarAsync(args.IdObrigatorio("planoId"), cancellationToken),
                p => $"Plano '{p.Nome}' cancelado. Acumulado final: R$ {p.TotalAcumulado:N2}."),
            _ => RespostaFerramenta.AcaoInvalida("criar", "atualizar", "adiantar_parcela", "retirar", "cancelar")
        };
    }

    private async Task<string> CriarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var plano = await planos.CriarAsync(new CriarPlanoRequest(
            args.TextoObrigatorio("nome", "Nome do plano é obrigatório."),
            args.Texto("descricao"),
            args.Decimal("valorMensal") ?? 0m,
            args.Inteiro("numParcelas", 1) ?? 0,
            args.IdObrigatorio("contaBancariaId"),
            args.Id("formaPagamentoId"),
            args.Id("recebedorId"),
            args.Id("contaGerencialId")), ct);

        return RespostaFerramenta.Sucesso(
            $"Plano '{plano.Nome}' criado: R$ {plano.ValorMensal:N2}/mês x {plano.NumParcelas} parcelas = R$ {plano.ValorTotal:N2} total.",
            new { planoId = plano.Id });
    }


    private async Task<string> AtualizarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("planoId");
        var atual = await planos.ObterPorIdAsync(id, ct);
        if (atual is null)
            return RespostaFerramenta.NaoEncontrado("planoId", "Plano não encontrado.");

        // Mesmo request da tela (AtualizarPlanoRequest não troca a conta caixa):
        // omitido mantém, null limpa descricao/forma/recebedor/categoria.
        var plano = await planos.AtualizarAsync(id, new AtualizarPlanoRequest(
            args.Texto("nome") ?? atual.Nome,
            args.OuAtual("descricao", atual.Descricao, () => args.Texto("descricao")),
            args.Decimal("valorMensal") ?? atual.ValorMensal,
            args.Inteiro("numParcelas", 1) ?? atual.NumParcelas,
            args.OuAtual("formaPagamentoId", atual.FormaPagamentoId, () => args.Id("formaPagamentoId")),
            args.OuAtual("recebedorId", atual.RecebedorId, () => args.Id("recebedorId")),
            args.OuAtual("contaGerencialId", atual.ContaGerencialId, () => args.Id("contaGerencialId"))), ct);

        return Resultado(plano, p => $"Plano '{p.Nome}' atualizado: R$ {p.ValorMensal:N2}/mês x {p.NumParcelas} parcelas.");
    }

    private static string Resultado(PlanoResumoResponse? plano, Func<PlanoResumoResponse, string> mensagem) =>
        plano is null
            ? RespostaFerramenta.NaoEncontrado("planoId", "Plano não encontrado.")
            : RespostaFerramenta.Sucesso(mensagem(plano), new { planoId = plano.Id });
}
