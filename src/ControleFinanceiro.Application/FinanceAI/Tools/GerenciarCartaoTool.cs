using ControleFinanceiro.Application.Cadastros.Cartoes;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Cadastros.Cartoes;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>Adaptador do agente para cartões: delega ao <see cref="CartaoAppService"/> (ARQ-01).</summary>
public sealed class GerenciarCartaoTool(CartaoAppService cartoes, IClock clock) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "gerenciar_cartao";
    public string Description => "Gerencia cartões de crédito: criar novo ou atualizar existente, inclusive ícone, cor e padrões da fatura (recebedor, forma de pagamento e pagador padrão), como na tela. Na atualização, campo omitido mantém o atual e null ou \"\" limpa campo anulável. Os cartões cadastrados vêm em carregar_contexto.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "acao":                          { "type": "string",  "enum": ["criar", "atualizar"], "description": "Ação a executar" },
            "cartaoId":                      { "type": "string",  "description": "ID do cartão (obrigatório para atualizar)" },
            "nome":                          { "type": "string",  "description": "Nome do cartão" },
            "bandeira":                      { "type": "string",  "description": "Bandeira (Visa, Mastercard, etc.)" },
            "numeroFinal":                   { "type": "string",  "description": "4 últimos dígitos" },
            "diaFechamentoFatura":           { "type": "integer", "description": "Dia do fechamento (1-31)" },
            "diaVencimentoFatura":           { "type": "integer", "description": "Dia do vencimento (1-31)" },
            "contaBancariaPagamentoPadraoId":{ "type": "string",  "description": "ID da conta bancária para pagamento (opcional)" },
            "limiteCredito":                 { "type": "number",  "description": "Limite de crédito (opcional)" },
            "ativo":                         { "type": "boolean", "description": "Se o cartão está ativo (padrão: true)" },
            "icone":                         { "type": "string",  "description": "Ícone do cartão (opcional; null limpa na atualização)" },
            "cor":                           { "type": "string",  "description": "Cor do cartão (opcional; null limpa na atualização)" },
            "recebedorPadraoFaturaId":       { "type": "string",  "description": "Pessoa recebedora padrão da fatura (opcional; nome ou ID; null limpa)" },
            "formaPagamentoPadraoFaturaId":  { "type": "string",  "description": "Forma de pagamento padrão da fatura (opcional; nome ou ID; null limpa)" },
            "pagadorPadraoId":               { "type": "string",  "description": "Pagador padrão das compras (opcional; nome ou ID; null limpa)" }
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
            _ => RespostaFerramenta.AcaoInvalida("criar", "atualizar")
        };
    }

    private async Task<string> CriarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var cartao = await cartoes.CriarAsync(new CriarCartaoRequest(
            args.TextoObrigatorio("nome", "Nome do cartão é obrigatório."),
            args.TextoObrigatorio("bandeira", "Bandeira do cartão é obrigatória."),
            args.TextoObrigatorio("numeroFinal", "Informe os 4 últimos dígitos do cartão."),
            args.Inteiro("diaFechamentoFatura", 1, 31) ?? 0,
            args.Inteiro("diaVencimentoFatura", 1, 31) ?? 0,
            args.Id("contaBancariaPagamentoPadraoId"),
            args.Decimal("limiteCredito", 0),
            args.Booleano("ativo") ?? true,
            args.Texto("icone"),
            args.Texto("cor"),
            args.Id("recebedorPadraoFaturaId"),
            args.Id("formaPagamentoPadraoFaturaId"),
            args.Id("pagadorPadraoId")), ct);

        return RespostaFerramenta.Sucesso($"Cartão '{cartao.Nome}' criado com sucesso.", new { cartaoId = cartao.Id });
    }

    private async Task<string> AtualizarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("cartaoId");
        var atual = await cartoes.ObterPorIdAsync(id, ct);
        if (atual is null)
            return RespostaFerramenta.NaoEncontrado("cartaoId", "Cartão não encontrado.");

        var cartao = await cartoes.AtualizarAsync(id, new AtualizarCartaoRequest(
            args.Texto("nome") ?? atual.Nome,
            args.Texto("bandeira") ?? atual.Bandeira,
            args.Texto("numeroFinal") ?? atual.NumeroFinal,
            args.Inteiro("diaFechamentoFatura", 1, 31) ?? atual.DiaFechamentoFatura,
            args.Inteiro("diaVencimentoFatura", 1, 31) ?? atual.DiaVencimentoFatura,
            args.OuAtual("contaBancariaPagamentoPadraoId", atual.ContaBancariaPagamentoPadraoId, () => args.Id("contaBancariaPagamentoPadraoId")),
            args.OuAtual("limiteCredito", atual.LimiteCredito, () => args.Decimal("limiteCredito", 0)),
            args.Booleano("ativo") ?? atual.Ativo,
            args.OuAtual("icone", atual.Icone, () => args.Texto("icone")),
            args.OuAtual("cor", atual.Cor, () => args.Texto("cor")),
            args.OuAtual("recebedorPadraoFaturaId", atual.RecebedorPadraoFaturaId, () => args.Id("recebedorPadraoFaturaId")),
            args.OuAtual("formaPagamentoPadraoFaturaId", atual.FormaPagamentoPadraoFaturaId, () => args.Id("formaPagamentoPadraoFaturaId")),
            args.OuAtual("pagadorPadraoId", atual.PagadorPadraoId, () => args.Id("pagadorPadraoId"))), ct);

        return cartao is null
            ? RespostaFerramenta.NaoEncontrado("cartaoId", "Cartão não encontrado.")
            : RespostaFerramenta.Sucesso($"Cartão '{cartao.Nome}' atualizado com sucesso.", new { cartaoId = cartao.Id });
    }
}
