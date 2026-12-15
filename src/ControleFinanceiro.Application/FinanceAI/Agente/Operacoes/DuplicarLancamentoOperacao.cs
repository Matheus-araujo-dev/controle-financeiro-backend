using System.Text.RegularExpressions;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Duplica um lançamento como o "Duplicar" da tela: abre um lançamento novo com os
/// mesmos dados (contraparte, responsável, forma, cartão/conta, valores com
/// desconto/juros/multa, rateios, documento e observação), gravado pelo mesmo
/// serviço de criação da tela. A cópia nasce em aberto (sem a liquidação do
/// original), sem recorrência e sem vínculo de reembolso/compra planejada.
/// Duplicar uma parcela copia o valor daquela parcela; quantidadeParcelas maior
/// que 1 gera esse número de parcelas com o mesmo valor de parcela.
/// </summary>
public sealed partial class DuplicarLancamentoOperacao(
    IContaPagarQueryService consultaPagar,
    IContaReceberQueryService consultaReceber,
    IContaPagarCriacaoService criacaoPagar,
    IContaReceberCriacaoService criacaoReceber) : IOperacaoAgente
{
    public string Nome => "duplicar_lancamento";

    public string Titulo => "Duplicar lançamento";

    public string Descricao =>
        "Duplica uma conta a pagar ou a receber, como o botão Duplicar da tela: cria um lançamento novo com os mesmos " +
        "dados do original (valor, contraparte, forma de pagamento, cartão/conta, rateios e observação), em aberto e " +
        "sem recorrência nem vínculo de reembolso. Datas e descrição podem ser trocadas na cópia; sem informar, valem " +
        "as do original. Para achar o ID use buscar_contas_a_pagar/buscar_contas_a_receber.";

    public IReadOnlyList<CampoOperacao> Campos { get; } =
    [
        new("id", TipoCampo.Texto, "ID do lançamento a duplicar.", Obrigatorio: true),
        new("tipo", TipoCampo.Texto, "'pagar' ou 'receber' (opcional: sem ele, o ID é procurado nos dois).",
            Valores: [LancamentoExistente.TipoPagar, LancamentoExistente.TipoReceber]),
        new("descricao", TipoCampo.Texto, "Descrição da cópia (opcional; padrão: a do original, sem o marcador de parcela)."),
        new("dataEmissao", TipoCampo.Data, "Data de emissão da cópia (opcional; padrão: a do original)."),
        new("dataVencimento", TipoCampo.Data, "Data de vencimento da cópia (opcional; padrão: a do original)."),
        new("quantidadeParcelas", TipoCampo.Inteiro,
            "Parcelas da cópia (padrão: 1, com o valor da parcela original; maior que 1 repete esse valor de parcela).")
    ];

    public async Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken)
    {
        var plano = new PlanoOperacao();
        var lancamento = await LancamentoExistente.CarregarAsync(plano, dados, consultaPagar, consultaReceber, cancellationToken);
        if (lancamento is null)
            return plano;

        plano.Definir("id", lancamento.Rotulo, lancamento.Exibicao, lancamento.Id, OrigemValor.Informado);

        if (lancamento.Cancelado)
        {
            plano.Pendente("id", "Lançamento cancelado não pode ser duplicado.");
            return plano;
        }

        var parcelas = dados.Inteiro("quantidadeParcelas") ?? 1;
        if (parcelas is < 1 or > 120)
        {
            plano.Pendente("quantidadeParcelas", "Quantidade de parcelas deve ficar entre 1 e 120.");
            return plano;
        }

        var descricao = dados.Texto("descricao") ?? SemMarcadorParcela(lancamento.Descricao);
        plano.Definir("descricao", "Descrição da cópia", descricao, descricao,
            dados.Informado("descricao") ? OrigemValor.Informado : OrigemValor.Padrao);

        var emissaoOriginal = lancamento.Pagar?.DataEmissao ?? lancamento.Receber!.DataEmissao;
        var emissao = dados.Data("dataEmissao") ?? emissaoOriginal;
        plano.Definir("dataEmissao", "Emissão", Formato.Data(emissao), emissao,
            dados.Informado("dataEmissao") ? OrigemValor.Informado : OrigemValor.Padrao);

        var vencimento = dados.Data("dataVencimento") ?? lancamento.DataVencimento;
        plano.Definir("dataVencimento", "Vencimento", Formato.Data(vencimento), vencimento,
            dados.Informado("dataVencimento") ? OrigemValor.Informado : OrigemValor.Padrao);

        plano.Definir("valor", "Valor", Formato.Moeda(lancamento.ValorLiquido * parcelas),
            lancamento.ValorLiquido * parcelas, OrigemValor.Padrao);
        if (parcelas > 1)
            plano.Definir("quantidadeParcelas", "Parcelas",
                $"{parcelas}x de {Formato.Moeda(lancamento.ValorLiquido)}", parcelas, OrigemValor.Informado);
        else if (lancamento.QuantidadeParcelas > 1)
            plano.Avisar($"O original é a parcela {lancamento.NumeroParcela}/{lancamento.QuantidadeParcelas}: " +
                "a cópia é uma conta única com o valor dessa parcela (informe quantidadeParcelas para parcelar a cópia).");

        if ((lancamento.Pagar?.FormaPagamentoBaixarAutomaticamente ?? lancamento.Receber!.FormaPagamentoBaixarAutomaticamente)
            && lancamento.CartaoId is null)
            plano.Avisar("A forma de pagamento baixa automaticamente: a cópia já nasce liquidada, como ao salvar na tela.");
        if (lancamento.Liquidado || lancamento.Parcial)
            plano.Avisar("O original já foi liquidado: a cópia nasce em aberto, sem pagamento.");
        if (lancamento.EhRecorrente)
            plano.Avisar("O original é recorrente: a cópia não entra na recorrência.");
        if (lancamento.Pagar?.GrupoReembolsoId is not null || lancamento.Receber?.GrupoReembolsoId is not null)
            plano.Avisar("O original faz parte de um reembolso: a cópia não fica vinculada a ele.");

        plano.Comando = new Duplicacao(lancamento, descricao, emissao, vencimento, parcelas);
        plano.AdicionarPendencias(dados.ErrosFormato);
        return plano;
    }

    public async Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken)
    {
        var duplicacao = (Duplicacao)plano.Comando!;
        var parcelas = duplicacao.QuantidadeParcelas;

        if (duplicacao.Lancamento.Pagar is { } pagar)
        {
            var conta = await criacaoPagar.CriarAsync(new CriarContaPagarRequest(
                OrigemCompraPlanejadaId: null,
                NumeroDocumento: pagar.NumeroDocumento,
                DataEmissao: duplicacao.DataEmissao,
                PagadorId: pagar.PagadorId,
                RecebedorId: pagar.RecebedorId,
                DataVencimento: duplicacao.DataVencimento,
                FormaPagamentoId: pagar.FormaPagamentoId,
                CartaoId: pagar.CartaoId,
                ContaBancariaId: pagar.ContaBancariaId,
                DataLiquidacao: null,
                ValorOriginal: pagar.ValorOriginal * parcelas,
                ValorDesconto: pagar.ValorDesconto * parcelas,
                ValorJuros: pagar.ValorJuros * parcelas,
                ValorMulta: pagar.ValorMulta * parcelas,
                QuantidadeParcelas: parcelas,
                Descricao: duplicacao.Descricao,
                Observacao: pagar.Observacao,
                Rateios: pagar.Rateios.Select(r => new RateioRequest(r.ContaGerencialId, r.Valor * parcelas)).ToArray(),
                Recorrencia: null,
                DataCompra: pagar.CartaoId is null ? null : duplicacao.DataEmissao), cancellationToken);
            return new
            {
                id = conta.Id, tipo = LancamentoExistente.TipoPagar, descricao = conta.Descricao,
                valor = conta.ValorLiquido, vencimento = conta.DataVencimento.ToString("yyyy-MM-dd"),
                status = conta.StatusNome, duplicadoDe = pagar.Id
            };
        }

        var receber = duplicacao.Lancamento.Receber!;
        var nova = await criacaoReceber.CriarAsync(new CriarContaReceberRequest(
            NumeroDocumento: receber.NumeroDocumento,
            DataEmissao: duplicacao.DataEmissao,
            RecebedorId: receber.RecebedorId,
            PagadorId: receber.PagadorId,
            DataVencimento: duplicacao.DataVencimento,
            FormaPagamentoId: receber.FormaPagamentoId,
            CartaoId: receber.CartaoId,
            ContaBancariaId: receber.ContaBancariaId,
            DataLiquidacao: null,
            ValorOriginal: receber.ValorOriginal * parcelas,
            ValorDesconto: receber.ValorDesconto * parcelas,
            ValorJuros: receber.ValorJuros * parcelas,
            ValorMulta: receber.ValorMulta * parcelas,
            QuantidadeParcelas: parcelas,
            Descricao: duplicacao.Descricao,
            Observacao: receber.Observacao,
            Rateios: receber.Rateios.Select(r => new RateioRequest(r.ContaGerencialId, r.Valor * parcelas)).ToArray(),
            Recorrencia: null), cancellationToken);
        return new
        {
            id = nova.Id, tipo = LancamentoExistente.TipoReceber, descricao = nova.Descricao,
            valor = nova.ValorLiquido, vencimento = nova.DataVencimento.ToString("yyyy-MM-dd"),
            status = nova.StatusNome, duplicadoDe = receber.Id
        };
    }

    private static string SemMarcadorParcela(string descricao) =>
        MarcadorParcelaFinal().Replace(descricao.Trim(), string.Empty).TrimEnd();

    [GeneratedRegex(@"\s+\d+/\d+$")]
    private static partial Regex MarcadorParcelaFinal();

    private sealed record Duplicacao(
        LancamentoExistente Lancamento,
        string Descricao,
        DateOnly DataEmissao,
        DateOnly DataVencimento,
        int QuantidadeParcelas);
}
