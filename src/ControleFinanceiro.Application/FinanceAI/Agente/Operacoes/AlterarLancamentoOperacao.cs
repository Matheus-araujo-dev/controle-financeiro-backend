using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Financeiro;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Altera descrição, valor, vencimento, categoria ou observação de uma conta a
/// pagar/receber pelo mesmo serviço de edição da tela (<c>AtualizarAsync</c>):
/// o restante do lançamento é reenviado como está, o rateio em várias categorias
/// é preservado (ou redistribuído na proporção, se o valor mudar) e o bloqueio de
/// fatura fechada/paga continua valendo. Com conta vinculada, a alteração pode ser
/// propagada para ela (PropagarParaVinculada), pelo mesmo AppService da tela.
/// </summary>
public sealed class AlterarLancamentoOperacao(
    ResolucaoCampos campos,
    IContaPagarQueryService consultaPagar,
    IContaReceberQueryService consultaReceber,
    ContaPagarAppService comandosPagar,
    ContaReceberAppService comandosReceber,
    ContaPagarSharedHelper auxiliarPagar,
    ContaReceberSharedHelper auxiliarReceber) : IOperacaoAgente
{
    private static readonly string[] CamposAlteraveis = ["descricao", "valor", "dataVencimento", "categoria", "observacao"];
    private static readonly string[] CamposRecorrencia = ["recorrente", "recorrenciaDiaVencimento", "recorrenciaTipoDia", "recorrenciaDataFim"];

    public string Nome => "alterar_lancamento";

    public string Titulo => "Alterar lançamento";

    public string Descricao =>
        "Altera uma conta a pagar ou a receber pelas mesmas regras da tela. Envie o ID e SOMENTE os campos que mudam; " +
        "o resto é mantido (inclusive o rateio em várias categorias, redistribuído na proporção se o valor mudar). " +
        "Contas liquidadas, canceladas, com pagamento parcial ou compras de fatura fechada/paga não podem ser alteradas, " +
        "exceto para vincular recorrência automática (recorrente=true) a um lançamento liquidado sem regra. " +
        "Para achar o ID use buscar_contas_a_pagar/buscar_contas_a_receber.";

    public IReadOnlyList<CampoOperacao> Campos { get; } =
    [
        new("id", TipoCampo.Texto, "ID do lançamento a alterar.", Obrigatorio: true),
        new("tipo", TipoCampo.Texto, "'pagar' ou 'receber' (opcional: sem ele, o ID é procurado nos dois).",
            Valores: [LancamentoExistente.TipoPagar, LancamentoExistente.TipoReceber]),
        new("descricao", TipoCampo.Texto, "Nova descrição."),
        new("valor", TipoCampo.Numero, "Novo valor original em reais."),
        new("dataVencimento", TipoCampo.Data, "Nova data de vencimento (não vale para compras no cartão: o vencimento é o da fatura)."),
        new("categoria", TipoCampo.Referencia, "Nova categoria (substitui o rateio por 100% nela)."),
        new("observacao", TipoCampo.Texto, "Nova observação."),
        new("atualizarParcelasFuturas", TipoCampo.Booleano,
            "Conta a pagar parcelada: aplicar também às parcelas seguintes em aberto (na 1ª parcela isso sempre acontece)."),
        new("propagarParaVinculada", TipoCampo.Booleano,
            "true para propagar descrição/vencimento/valores também para a conta vinculada, como na tela."),
        .. RecorrenciaOperacao.Campos
    ];

    public async Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken)
    {
        var plano = new PlanoOperacao();
        var lancamento = await LancamentoExistente.CarregarAsync(plano, dados, consultaPagar, consultaReceber, cancellationToken);
        if (lancamento is null)
            return plano;

        plano.Definir("id", lancamento.Rotulo, lancamento.Exibicao, lancamento.Id, OrigemValor.Informado);

        // Vincular recorrência a lançamento já criado (inclusive liquidado, ex.: salário
        // recebido dia 1º) é a única alteração permitida em conta liquidada: o restante
        // é reenviado como está e a regra gera as ocorrências futuras.
        var somenteRecorrencia = CamposRecorrencia.Any(dados.Informado) && !CamposAlteraveis.Any(dados.Informado);
        var motivo = lancamento switch
        {
            { Cancelado: true } => "Lançamento cancelado não pode ser alterado.",
            { Liquidado: true } when !somenteRecorrencia => "Lançamento liquidado não pode ser alterado: estorne o pagamento/recebimento antes (pela tela). Para só vincular recorrência, envie apenas os campos de recorrência.",
            { Parcial: true } => "Lançamento com pagamento parcial não pode ser alterado pelo assistente; use a tela.",
            _ => null
        };
        if (motivo is not null)
        {
            plano.Pendente("id", motivo);
            return plano;
        }

        if (!CamposAlteraveis.Any(dados.Informado) && !CamposRecorrencia.Any(dados.Informado))
        {
            plano.Pendente("descricao", "O que deve ser alterado? Informe descrição, valor, dataVencimento, categoria, observação ou recorrente=true para vincular recorrência automática.");
            return plano;
        }

        var descricao = dados.Texto("descricao");
        if (descricao is not null)
            plano.Definir("descricao", "Descrição", $"{lancamento.Descricao} → {descricao}", descricao, OrigemValor.Informado);

        var valor = dados.Decimal("valor");
        if (valor is <= 0)
            plano.Pendente("valor", "O valor deve ser maior que zero.");
        else if (valor is { } novoValor)
            plano.Definir("valor", "Valor original", $"{Formato.Moeda(lancamento.ValorOriginal)} → {Formato.Moeda(novoValor)}", novoValor, OrigemValor.Informado);

        var vencimento = dados.Data("dataVencimento");
        if (vencimento is not null && lancamento.CartaoId is not null)
            plano.Pendente("dataVencimento",
                "Em compras no cartão o vencimento é o da fatura e não pode ser alterado aqui. Para mudar de fatura, use a tela.");
        else if (vencimento is { } novoVencimento)
            plano.Definir("dataVencimento", "Vencimento", $"{Formato.Data(lancamento.DataVencimento)} → {Formato.Data(novoVencimento)}",
                novoVencimento, OrigemValor.Informado);

        Guid? categoriaId = null;
        if (dados.Texto("categoria") is { } termoCategoria)
        {
            var tipoCategoria = lancamento.Tipo == LancamentoExistente.TipoPagar ? TipoReferencia.CategoriaDespesa : TipoReferencia.CategoriaReceita;
            var categoria = await campos.ResolverInformadoAsync(plano, "categoria", tipoCategoria, termoCategoria, cancellationToken);
            if (categoria is not null)
            {
                categoriaId = categoria.Id;
                plano.Definir("categoria", "Categoria", categoria.Nome, categoria.Id, OrigemValor.Informado);
                if (Rateios(lancamento).Count > 1)
                    plano.Avisar($"O rateio atual em {Rateios(lancamento).Count} categorias será substituído por 100% em {categoria.Nome}.");
            }
        }
        else if (valor is > 0 && Rateios(lancamento).Count > 1)
        {
            plano.Avisar($"O rateio em {Rateios(lancamento).Count} categorias será redistribuído na mesma proporção para o novo valor.");
        }

        var observacao = dados.Texto("observacao");
        if (observacao is not null)
            plano.Definir("observacao", "Observação", observacao, observacao, OrigemValor.Informado);

        var parcelasFuturas = false;
        if (lancamento.Pagar is { GrupoParcelamentoId: not null } pagar)
        {
            parcelasFuturas = pagar.NumeroParcela == 1 || dados.Booleano("atualizarParcelasFuturas") == true;
            if (parcelasFuturas)
            {
                plano.Definir("atualizarParcelasFuturas", "Aplicar às parcelas seguintes em aberto",
                    pagar.NumeroParcela == 1 ? "sim (1ª parcela: regra da tela)" : "sim", true,
                    pagar.NumeroParcela == 1 ? OrigemValor.Padrao : OrigemValor.Informado);
            }
        }

        var propagar = dados.Booleano("propagarParaVinculada") ?? false;
        if (propagar && lancamento.ContaVinculada is null)
            plano.Pendente("propagarParaVinculada", "Esse lançamento não tem conta vinculada; não há para onde propagar a alteração.");
        else if (lancamento.ContaVinculada is { } vinculada)
        {
            plano.Definir("propagarParaVinculada", "Propagar para a conta vinculada",
                propagar ? $"sim ({vinculada.Descricao})" : $"não ({vinculada.Descricao} fica como está)",
                propagar, dados.Informado("propagarParaVinculada") ? OrigemValor.Informado : OrigemValor.Padrao);
        }

        RecorrenciaConfigRequest? recorrencia = null;
        if (CamposRecorrencia.Any(dados.Informado))
        {
            if (lancamento.EhRecorrente)
                plano.Pendente("recorrente", "Este lançamento já tem regra de recorrência. Para pausar, retomar ou encerrar, use gerenciar_recorrencia.");
            else
                recorrencia = RecorrenciaOperacao.Planejar(plano, dados, vencimento ?? lancamento.DataVencimento, lancamento.QuantidadeParcelas);
        }

        plano.Comando = new Alteracao(lancamento, descricao, valor is > 0 ? valor : null, vencimento, categoriaId, observacao, parcelasFuturas, propagar, recorrencia);
        plano.AdicionarPendencias(dados.ErrosFormato);
        return plano;
    }

    public async Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken)
    {
        var alteracao = (Alteracao)plano.Comando!;
        var lancamento = alteracao.Lancamento;

        if (lancamento.Pagar is { } p)
        {
            var valorOriginal = alteracao.Valor ?? p.ValorOriginal;
            var rateios = await RateiosAsync(alteracao, p.Rateios,
                CalculoFinanceiro.ValorLiquido(valorOriginal, p.ValorDesconto, p.ValorJuros, p.ValorMulta),
                async (total, ct) => await auxiliarPagar.RecalcularRateiosAsync(p.Id, total, ct), cancellationToken);

            var request = new AtualizarContaPagarRequest(
                p.Id, p.NumeroDocumento, p.DataEmissao, p.PagadorId, p.RecebedorId,
                alteracao.Vencimento ?? p.DataVencimento, p.FormaPagamentoId, p.CartaoId, p.ContaBancariaId, p.DataLiquidacao,
                valorOriginal, p.ValorDesconto, p.ValorJuros, p.ValorMulta, p.QuantidadeParcelas,
                alteracao.Descricao ?? p.Descricao, alteracao.Observacao ?? p.Observacao, rateios, Recorrencia: alteracao.Recorrencia,
                AtualizarParcelasFuturas: alteracao.ParcelasFuturas, DataCompra: p.DataCompra, PropagarParaVinculada: alteracao.PropagarParaVinculada);

            var conta = await comandosPagar.AtualizarAsync(p.Id, request, cancellationToken)
                ?? throw new InvalidOperationException("Conta a pagar não encontrada.");
            return Resultado(conta.Id, lancamento.Tipo, conta.Descricao, conta.ValorLiquido, conta.DataVencimento, conta.StatusNome,
                conta.Rateios.Select(r => new { categoria = r.ContaGerencialDescricao, valor = r.Valor }), conta.Recorrencia);
        }

        var r = lancamento.Receber!;
        var valorReceber = alteracao.Valor ?? r.ValorOriginal;
        var rateiosReceber = await RateiosAsync(alteracao, r.Rateios,
            CalculoFinanceiro.ValorLiquido(valorReceber, r.ValorDesconto, r.ValorJuros, r.ValorMulta),
            async (total, ct) => await auxiliarReceber.RecalcularRateiosAsync(r.Id, total, ct), cancellationToken);

        var requestReceber = new AtualizarContaReceberRequest(
            r.Id, r.NumeroDocumento, r.DataEmissao, r.RecebedorId, r.PagadorId,
            alteracao.Vencimento ?? r.DataVencimento, r.FormaPagamentoId, r.CartaoId, r.ContaBancariaId, r.DataLiquidacao,
            valorReceber, r.ValorDesconto, r.ValorJuros, r.ValorMulta, r.QuantidadeParcelas,
            alteracao.Descricao ?? r.Descricao, alteracao.Observacao ?? r.Observacao, rateiosReceber, Recorrencia: alteracao.Recorrencia,
            PropagarParaVinculada: alteracao.PropagarParaVinculada);

        var receber = await comandosReceber.AtualizarAsync(r.Id, requestReceber, cancellationToken)
            ?? throw new InvalidOperationException("Conta a receber não encontrada.");
        return Resultado(receber.Id, lancamento.Tipo, receber.Descricao, receber.ValorLiquido, receber.DataVencimento, receber.StatusNome,
            receber.Rateios.Select(x => new { categoria = x.ContaGerencialDescricao, valor = x.Valor }), receber.Recorrencia);
    }

    /// <summary>
    /// Categoria nova → 100% nela; valor igual → rateio atual intacto; valor novo →
    /// redistribuição proporcional pela mesma regra da liquidação com valor diferente.
    /// </summary>
    private static async Task<IReadOnlyCollection<RateioRequest>> RateiosAsync(
        Alteracao alteracao,
        IReadOnlyCollection<RateioResponse> atuais,
        decimal novoValorLiquido,
        Func<decimal, CancellationToken, Task<IReadOnlyCollection<RateioPlano>>> recalcular,
        CancellationToken cancellationToken)
    {
        if (alteracao.CategoriaId is { } categoriaId)
            return [new RateioRequest(categoriaId, novoValorLiquido)];

        if (alteracao.Valor is null)
            return atuais.Select(x => new RateioRequest(x.ContaGerencialId, x.Valor)).ToList();

        var recalculados = await recalcular(novoValorLiquido, cancellationToken);
        return recalculados.Select(x => new RateioRequest(x.ContaGerencialId, x.Valor)).ToList();
    }

    private static IReadOnlyCollection<RateioResponse> Rateios(LancamentoExistente lancamento) =>
        lancamento.Pagar?.Rateios ?? lancamento.Receber!.Rateios;

    private static object Resultado(Guid id, string tipo, string descricao, decimal valor, DateOnly vencimento, string status, object rateios,
        RecorrenciaResponse? regra) => new
    {
        id,
        tipo,
        descricao,
        valor,
        vencimento,
        status,
        rateios,
        recorrencia = regra is null
            ? null
            : (object)new { id = regra.Id, diaVencimento = regra.DiaOrdemMensal, dataInicio = regra.DataInicio, dataFim = regra.DataFim, ativa = regra.Ativa }
    };

    private sealed record Alteracao(
        LancamentoExistente Lancamento,
        string? Descricao,
        decimal? Valor,
        DateOnly? Vencimento,
        Guid? CategoriaId,
        string? Observacao,
        bool ParcelasFuturas,
        bool PropagarParaVinculada,
        RecorrenciaConfigRequest? Recorrencia);
}
