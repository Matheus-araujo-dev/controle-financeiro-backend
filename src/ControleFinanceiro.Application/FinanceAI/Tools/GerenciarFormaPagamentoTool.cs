using ControleFinanceiro.Application.Cadastros.FormasPagamento;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Cadastros.FormasPagamento;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>Adaptador do agente para formas de pagamento: delega ao <see cref="FormaPagamentoAppService"/> (ARQ-01).</summary>
public sealed class GerenciarFormaPagamentoTool(FormaPagamentoAppService formas, IClock clock) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "gerenciar_forma_pagamento";
    public string Description => "Gerencia formas de pagamento: criar nova ou atualizar existente. Apenas administradores. As formas cadastradas vêm em carregar_contexto.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "acao":                   { "type": "string",  "enum": ["criar", "atualizar"], "description": "Ação a executar" },
            "formaPagamentoId":       { "type": "string",  "description": "ID da forma de pagamento (obrigatório para atualizar)" },
            "nome":                   { "type": "string",  "description": "Nome da forma de pagamento" },
            "tipo":                   { "type": "string",  "enum": ["dinheiro", "pix", "boleto", "transferencia", "debito", "credito", "outro"], "description": "Tipo. Crédito é sempre cartão (vai para a fatura), definido pelo servidor." },
            "baixarAutomaticamente":  { "type": "boolean", "description": "Se baixa automaticamente (padrão: false)" },
            "ativo":                  { "type": "boolean", "description": "Se está ativa (padrão: true)" }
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
        var nome = args.TextoObrigatorio("nome", "Nome da forma de pagamento é obrigatório.");
        var tipo = args.Opcao<FormaPagamentoTipo>("tipo")
            ?? throw ValidationExceptionFactory.Create("tipo", "Tipo é obrigatório. Use: dinheiro, pix, boleto, transferencia, debito, credito ou outro.");

        var forma = await formas.CriarAsync(new CriarFormaPagamentoRequest(
            nome,
            tipo,
            FormaPagamentoAppService.EhCartao(tipo),
            args.Booleano("baixarAutomaticamente") ?? false,
            args.Booleano("ativo") ?? true), ct);

        return RespostaFerramenta.Sucesso($"Forma de pagamento '{forma.Nome}' criada com sucesso.", new { formaPagamentoId = forma.Id });
    }

    private async Task<string> AtualizarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("formaPagamentoId");
        var atual = await formas.ObterPorIdAsync(id, ct);
        if (atual is null)
            return RespostaFerramenta.NaoEncontrado("formaPagamentoId", "Forma de pagamento não encontrada.");

        var forma = await formas.AtualizarAsync(id, new AtualizarFormaPagamentoRequest(
            args.Texto("nome") ?? atual.Nome,
            args.Opcao<FormaPagamentoTipo>("tipo") ?? atual.Tipo,
            atual.EhCartao, // o servidor deriva do tipo (crédito = cartão); débito mantém o atual
            args.Booleano("baixarAutomaticamente") ?? atual.BaixarAutomaticamente,
            args.Booleano("ativo") ?? atual.Ativo), ct);

        return forma is null
            ? RespostaFerramenta.NaoEncontrado("formaPagamentoId", "Forma de pagamento não encontrada.")
            : RespostaFerramenta.Sucesso($"Forma de pagamento '{forma.Nome}' atualizada com sucesso.", new { formaPagamentoId = forma.Id });
    }
}
