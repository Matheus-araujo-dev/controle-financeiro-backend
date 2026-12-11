using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Application.Financeiro.Transferencias;
using ControleFinanceiro.Contracts.Financeiro.Transferencias;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>Transferência entre contas da família (gera saída e entrada nos saldos).</summary>
public sealed class CriarTransferenciaOperacao(
    ResolucaoCampos campos,
    TransferenciaAppService transferencias) : IOperacaoAgente
{
    public string Nome => "criar_transferencia";

    public string Titulo => "Transferir entre contas";

    public string Descricao =>
        "Transfere dinheiro entre duas contas bancárias da família (ex.: 'passei 500 do Itaú para a poupança'). " +
        "Não é despesa nem receita: apenas move saldo.";

    public IReadOnlyList<CampoOperacao> Campos { get; } =
    [
        new("contaOrigem", TipoCampo.Referencia, "Conta bancária de onde o dinheiro sai.", Obrigatorio: true),
        new("contaDestino", TipoCampo.Referencia, "Conta bancária que recebe o dinheiro.", Obrigatorio: true),
        new("valor", TipoCampo.Numero, "Valor transferido em reais.", Obrigatorio: true),
        new("data", TipoCampo.Data, "Data da transferência (padrão: hoje)."),
        new("descricao", TipoCampo.Texto, "Descrição opcional.")
    ];

    public async Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken)
    {
        var plano = new PlanoOperacao();

        var origem = await campos.ResolverAsync(plano, dados, "contaOrigem", "De", TipoReferencia.ContaBancaria,
            "De qual conta sai o dinheiro?", cancellationToken);
        var destino = await campos.ResolverAsync(plano, dados, "contaDestino", "Para", TipoReferencia.ContaBancaria,
            "Para qual conta vai o dinheiro?", cancellationToken);

        if (origem is not null && destino is not null && origem.Id == destino.Id)
            plano.Pendente("contaDestino", "A conta de destino deve ser diferente da conta de origem.",
                ResolucaoCampos.Opcoes((await campos.Resolver.ListarAsync(TipoReferencia.ContaBancaria, cancellationToken)).Where(c => c.Id != origem.Id)));

        var valor = dados.Decimal("valor");
        if (valor is null)
        {
            if (!dados.Informado("valor"))
                plano.Pendente("valor", "Qual o valor da transferência?");
        }
        else if (valor <= 0)
            plano.Pendente("valor", "O valor deve ser maior que zero.");
        else
            plano.Definir("valor", "Valor", Formato.Moeda(valor.Value), valor.Value, OrigemValor.Informado);

        var data = dados.Data("data") ?? dados.Hoje;
        plano.Definir("data", "Data", Formato.Data(data), data, dados.Informado("data") ? OrigemValor.Informado : OrigemValor.Padrao);

        var descricao = dados.Texto("descricao");
        if (descricao is { Length: > CriarDespesaOperacao.TamanhoMaximoDescricao })
            plano.Pendente("descricao", $"A descrição deve ter no máximo {CriarDespesaOperacao.TamanhoMaximoDescricao} caracteres.");
        else if (descricao is not null)
            plano.Definir("descricao", "Descrição", descricao, descricao, OrigemValor.Informado);

        plano.AdicionarPendencias(dados.ErrosFormato);
        if (plano.Pronto && origem is not null && destino is not null && valor is not null)
            plano.Comando = new CriarTransferenciaRequest(origem.Id, destino.Id, valor.Value, data, descricao);

        return plano;
    }

    public async Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken)
    {
        var transferencia = await transferencias.CriarAsync((CriarTransferenciaRequest)plano.Comando!, cancellationToken);
        return new
        {
            id = transferencia.Id,
            de = transferencia.OrigemNome,
            para = transferencia.DestinoNome,
            valor = transferencia.Valor,
            data = transferencia.DataTransferencia
        };
    }
}
