using ControleFinanceiro.Application.Cadastros.ContasBancarias;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Contracts.Cadastros.ContasBancarias;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>Adaptador do agente para contas bancárias: delega ao <see cref="ContaBancariaAppService"/> (ARQ-01).</summary>
public sealed class GerenciarContaBancariaTool(ContaBancariaAppService contas, IClock clock, IReferenciaResolver referencias) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "gerenciar_conta_bancaria";
    public string Description => "Gerencia contas bancárias: criar nova ou atualizar existente, inclusive ícone e cor, como na tela. Na atualização, campo omitido mantém o atual e null ou \"\" limpa campo anulável. As contas cadastradas vêm em carregar_contexto.";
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
            "ativo":                       { "type": "boolean", "description": "Se a conta está ativa (padrão: true)" },
            "icone":                       { "type": "string",  "description": "Ícone do banco (opcional; null limpa na atualização)" },
            "cor":                         { "type": "string",  "description": "Cor da conta (opcional; null limpa na atualização)" },
            "responsavelPessoaId":         { "type": "string",  "description": "ID da pessoa responsável pela conta (opcional; null limpa na atualização). Define o responsável das transferências: saída → responsável da conta de origem; entrada → da conta de destino." },
            "responsavelNome":             { "type": "string",  "description": "Nome da pessoa responsável (alternativa a responsavelPessoaId; resolvido entre as pessoas cadastradas)" }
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

    private sealed record ResultadoResponsavel(Guid? Id, string? Erro);

    /// <summary>Lê o responsável: responsavelPessoaId (GUID) tem precedência; senão resolve responsavelNome.</summary>
    private async Task<ResultadoResponsavel?> LerResponsavelAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        if (args.Presente("responsavelPessoaId"))
            return new ResultadoResponsavel(args.Nulo("responsavelPessoaId") ? null : args.Id("responsavelPessoaId"), null);

        if (!args.Presente("responsavelNome"))
            return null;

        var nome = args.Texto("responsavelNome");
        if (string.IsNullOrWhiteSpace(nome))
            return new ResultadoResponsavel(null, null);

        var resolucao = await referencias.ResolverAsync(TipoReferencia.Pessoa, nome, ct);
        return resolucao.Status == StatusResolucao.Resolvida && resolucao.Item is not null
            ? new ResultadoResponsavel(resolucao.Item.Id, null)
            : new ResultadoResponsavel(null, $"Responsável '{nome}' não encontrado ou ambíguo; informe responsavelPessoaId.");
    }

    private async Task<string> CriarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var responsavel = await LerResponsavelAsync(args, ct);
        if (responsavel?.Erro is { } erroResp)
            return ErroFerramenta.Criar(CodigoErroFerramenta.ReferenciaNaoEncontrada, erroResp, "responsavelNome");

        var conta = await contas.CriarAsync(new CriarContaBancariaRequest(
            args.TextoObrigatorio("nome", "Nome da conta é obrigatório."),
            args.TextoObrigatorio("banco", "Banco é obrigatório."),
            args.Texto("agencia"),
            args.Texto("numeroConta"),
            args.Texto("tipoConta"),
            args.Decimal("saldoInicial") ?? 0m,
            args.Data("dataSaldoInicial") ?? DataReferencia.Hoje(clock),
            args.Decimal("limiteCartoesCompartilhado", 0),
            args.Booleano("ativo") ?? true,
            args.Texto("icone"),
            args.Texto("cor"),
            responsavel?.Id), ct);

        return RespostaFerramenta.Sucesso($"Conta bancária '{conta.Nome}' criada com sucesso.", new { contaBancariaId = conta.Id, responsavelPessoaId = conta.ResponsavelPessoaId, responsavelNome = conta.ResponsavelNome });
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

        var responsavel = await LerResponsavelAsync(args, ct);
        if (responsavel?.Erro is { } erroResp)
            return ErroFerramenta.Criar(CodigoErroFerramenta.ReferenciaNaoEncontrada, erroResp, "responsavelNome");

        var conta = await contas.AtualizarAsync(id, new AtualizarContaBancariaRequest(
            args.Texto("nome") ?? atual.Nome,
            args.Texto("banco") ?? atual.Banco,
            args.OuAtual("agencia", atual.Agencia, () => args.Texto("agencia")),
            args.OuAtual("numeroConta", atual.NumeroConta, () => args.Texto("numeroConta")),
            args.OuAtual("tipoConta", atual.TipoConta, () => args.Texto("tipoConta")),
            saldoInicial,
            dataSaldoInicial,
            args.OuAtual("limiteCartoesCompartilhado", atual.LimiteCartoesCompartilhado, () => args.Decimal("limiteCartoesCompartilhado", 0)),
            args.Booleano("ativo") ?? atual.Ativo,
            args.OuAtual("icone", atual.Icone, () => args.Texto("icone")),
            args.OuAtual("cor", atual.Cor, () => args.Texto("cor")),
            responsavel is null ? atual.ResponsavelPessoaId : responsavel.Id), ct);

        return conta is null
            ? RespostaFerramenta.NaoEncontrado("contaBancariaId", "Conta bancária não encontrada.")
            : RespostaFerramenta.Sucesso($"Conta bancária '{conta.Nome}' atualizada com sucesso.", new { contaBancariaId = conta.Id, responsavelPessoaId = conta.ResponsavelPessoaId, responsavelNome = conta.ResponsavelNome });
    }
}
