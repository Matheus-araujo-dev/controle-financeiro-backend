using ControleFinanceiro.Application.Cadastros.ContasBancarias;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Cadastros.ContasBancarias;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>Adaptador do agente para contas bancárias: delega ao <see cref="ContaBancariaAppService"/> (ARQ-01).</summary>
public sealed class GerenciarContaBancariaTool(ContaBancariaAppService contas, IClock clock) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "gerenciar_conta_bancaria";
    public string Description => "Gerencia contas bancárias: criar nova ou atualizar existente. As contas cadastradas vêm em carregar_contexto.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "acao":                        { "type": "string",  "enum": ["criar", "atualizar"], "description": "Ação a executar" },
            "contaBancariaId":             { "type": "string",  "description": "ID da conta bancária (obrigatório para atualizar)" },
            "nome":                        { "type": "string",  "description": "Nome da conta" },
            "banco":                       { "type": "string",  "description": "Nome do banco" },
            "agencia":                     { "type": "string",  "description": "Agência (opcional)" },
            "numeroConta":                 { "type": "string",  "description": "Número da conta (opcional)" },
            "tipoConta":                   { "type": "string",  "description": "Tipo: corrente, poupança, etc. (opcional)" },
            "saldoInicial":                { "type": "number",  "description": "Saldo inicial em reais" },
            "dataSaldoInicial":            { "type": "string",  "description": "Data do saldo inicial YYYY-MM-DD (padrão: hoje)" },
            "limiteCartoesCompartilhado":  { "type": "number",  "description": "Limite compartilhado de cartões (opcional)" },
            "ativo":                       { "type": "boolean", "description": "Se a conta está ativa (padrão: true)" }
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
            "atualizar" => await AtualizarAsync(args, context, cancellationToken),
            _ => RespostaFerramenta.AcaoInvalida("criar", "atualizar")
        };
    }

    private async Task<string> CriarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var conta = await contas.CriarAsync(new CriarContaBancariaRequest(
            args.TextoObrigatorio("nome", "Nome da conta é obrigatório."),
            args.TextoObrigatorio("banco", "Banco é obrigatório."),
            args.Texto("agencia"),
            args.Texto("numeroConta"),
            args.Texto("tipoConta"),
            args.Decimal("saldoInicial") ?? 0m,
            args.Data("dataSaldoInicial") ?? DataReferencia.Hoje(clock),
            args.Decimal("limiteCartoesCompartilhado", 0),
            args.Booleano("ativo") ?? true), ct);

        return RespostaFerramenta.Sucesso($"Conta bancária '{conta.Nome}' criada com sucesso.", new { contaBancariaId = conta.Id });
    }

    private async Task<string> AtualizarAsync(ArgumentosFerramenta args, ToolContext context, CancellationToken ct)
    {
        var id = args.IdObrigatorio("contaBancariaId");
        var atual = await contas.ObterPorIdAsync(id, ct);
        if (atual is null)
            return RespostaFerramenta.NaoEncontrado("contaBancariaId", "Conta bancária não encontrada.");

        // O saldo inicial reescreve o saldo de todo o histórico da conta: só o Administrador
        // altera (SEG-13). Membro atualiza os demais dados.
        var saldoInicial = args.Decimal("saldoInicial") ?? atual.SaldoInicial;
        var dataSaldoInicial = args.Data("dataSaldoInicial") ?? atual.DataSaldoInicial;
        if (context.Papel != PapelFamilia.Administrador
            && (saldoInicial != atual.SaldoInicial || dataSaldoInicial != atual.DataSaldoInicial))
        {
            return ErroFerramenta.Criar(
                CodigoErroFerramenta.Permissao,
                "Apenas administradores da família podem alterar o saldo inicial de uma conta bancária.",
                "saldoInicial");
        }

        var conta = await contas.AtualizarAsync(id, new AtualizarContaBancariaRequest(
            args.Texto("nome") ?? atual.Nome,
            args.Texto("banco") ?? atual.Banco,
            args.Texto("agencia") ?? atual.Agencia,
            args.Texto("numeroConta") ?? atual.NumeroConta,
            args.Texto("tipoConta") ?? atual.TipoConta,
            saldoInicial,
            dataSaldoInicial,
            args.Decimal("limiteCartoesCompartilhado", 0) ?? atual.LimiteCartoesCompartilhado,
            args.Booleano("ativo") ?? atual.Ativo,
            atual.Icone,
            atual.Cor), ct);

        return conta is null
            ? RespostaFerramenta.NaoEncontrado("contaBancariaId", "Conta bancária não encontrada.")
            : RespostaFerramenta.Sucesso($"Conta bancária '{conta.Nome}' atualizada com sucesso.", new { contaBancariaId = conta.Id });
    }
}
