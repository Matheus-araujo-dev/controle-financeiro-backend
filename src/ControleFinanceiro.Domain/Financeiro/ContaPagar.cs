using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.Financeiro;

public sealed class ContaPagar : TenantEntityExcluivel
{
    private readonly List<RateioContaGerencial> _rateios = [];

    private ContaPagar()
    {
    }

    public string? NumeroDocumento { get; private set; }

    public DateOnly DataEmissao { get; private set; }

    public Guid? PagadorId { get; private set; }

    public Guid RecebedorId { get; private set; }

    public DateOnly DataVencimento { get; private set; }

    public DateOnly? DataLiquidacao { get; private set; }

    public DateOnly? DataCompra { get; private set; }

    public Guid FormaPagamentoId { get; private set; }

    public Guid? CartaoId { get; private set; }

    public Guid? ContaBancariaId { get; private set; }

    public decimal ValorOriginal { get; private set; }

    public decimal ValorDesconto { get; private set; }

    public decimal ValorJuros { get; private set; }

    public decimal ValorMulta { get; private set; }

    public decimal ValorLiquido { get; private set; }

    public int QuantidadeParcelas { get; private set; }

    public int NumeroParcela { get; private set; }

    public Guid? GrupoParcelamentoId { get; private set; }

    public Guid? OrigemCompraPlanejadaId { get; private set; }

    public Guid? OrigemImportacaoWhatsappId { get; private set; }

    public Guid? FaturaCartaoId { get; private set; }

    public string? ChaveSerieImportacaoCartao { get; private set; }

    public string Descricao { get; private set; } = string.Empty;

    public string? Observacao { get; private set; }

    public Guid StatusContaId { get; private set; }

    public bool EhRecorrente { get; private set; }

    public Guid? RegraRecorrenciaId { get; private set; }

    /// <summary>
    /// Plano que gerou esta conta ao adiantar uma parcela (R2-BE-08). Com o vínculo, pagar a conta
    /// conta o aporte no plano, estornar desfaz o aporte e cancelar ou excluir devolve a parcela.
    /// </summary>
    public Guid? PlanoId { get; private set; }

    public OrigemLancamento Origem { get; private set; }

    public Guid? ContaVinculadaId { get; private set; }

    public TipoContaVinculada? TipoContaVinculada { get; private set; }

    public Guid? GrupoReembolsoId { get; private set; }

    public Guid? GrupoPagadoresId { get; private set; }

    /// <summary>
    /// Mês (primeiro dia) que identifica a ocorrência gerada por uma regra de recorrência. Preenchido
    /// só em ocorrências geradas (<see cref="OrigemLancamento.Recorrencia"/>) e nunca alterado depois:
    /// o índice único (regra, competência) impede que duas gerações simultâneas criem o mesmo mês.
    /// </summary>
    public DateOnly? CompetenciaRecorrencia { get; private set; }

    /// <summary>Compra recorrente retirada da fatura: fica cancelada (e não é recriada pela regra).</summary>
    public bool RemovidaDaFatura { get; private set; }

    /// <summary>Código para pagar a conta (Pix copia-e-cola, chave Pix ou linha digitável), já normalizado.</summary>
    public string? CodigoPagamento { get; private set; }

    public TipoCodigoPagamento? TipoCodigoPagamento { get; private set; }

    /// <summary>
    /// Define ou limpa (nulo) o código de pagamento. Vale para qualquer situação da conta: é só
    /// informação de como pagar, não altera valores nem status.
    /// </summary>
    public void DefinirCodigoPagamento(CodigoPagamento? codigo)
    {
        CodigoPagamento = codigo?.Valor;
        TipoCodigoPagamento = codigo?.Tipo;
    }

    public IReadOnlyCollection<RateioContaGerencial> Rateios => _rateios;

    public static ContaPagar Criar(
        string? numeroDocumento,
        DateOnly dataEmissao,
        Guid? pagadorId,
        Guid recebedorId,
        DateOnly dataVencimento,
        Guid formaPagamentoId,
        Guid? cartaoId,
        Guid? contaBancariaId,
        decimal valorOriginal,
        decimal valorDesconto,
        decimal valorJuros,
        decimal valorMulta,
        int quantidadeParcelas,
        int numeroParcela,
        Guid? grupoParcelamentoId,
        Guid? origemCompraPlanejadaId,
        string descricao,
        string? observacao,
        Guid statusContaId,
        bool ehRecorrente,
        Guid? regraRecorrenciaId,
        OrigemLancamento origem,
        IReadOnlyCollection<RateioPlano> rateios,
        DateOnly? dataCompra = null)
    {
        var conta = new ContaPagar();
        conta.DefinirCampos(
            numeroDocumento,
            dataEmissao,
            pagadorId,
            recebedorId,
            dataVencimento,
            formaPagamentoId,
            cartaoId,
            contaBancariaId,
            valorOriginal,
            valorDesconto,
            valorJuros,
            valorMulta,
            quantidadeParcelas,
            numeroParcela,
            grupoParcelamentoId,
            origemCompraPlanejadaId,
            descricao,
            observacao,
            statusContaId,
            ehRecorrente,
            regraRecorrenciaId,
            origem,
            dataCompra);
        conta.SubstituirRateios(rateios);
        conta.CompetenciaRecorrencia = CalcularCompetenciaRecorrencia(origem, regraRecorrenciaId, dataVencimento);
        return conta;
    }

    /// <summary>
    /// Conta a pagar que representa o pagamento de uma fatura de cartão (ARQ-11). É a única
    /// conta sem rateios: as categorias estão nas compras da fatura, e ratear o total de novo
    /// contaria a despesa em dobro. Identificada por <see cref="EhContaDaFatura"/>.
    /// </summary>
    public static ContaPagar CriarParaFatura(
        Guid recebedorId,
        DateOnly dataVencimento,
        Guid formaPagamentoId,
        decimal valorTotal,
        string descricao,
        DateOnly dataEmissao)
    {
        var conta = new ContaPagar();
        conta.DefinirCampos(
            null,
            dataEmissao,
            null,
            recebedorId,
            dataVencimento,
            formaPagamentoId,
            null,
            null,
            valorTotal,
            0m, 0m, 0m,
            1, 1,
            null, null,
            descricao,
            null,
            StatusConta.PendenteId,
            false,
            null,
            OrigemLancamento.Manual);
        return conta;
    }

    public static IReadOnlyCollection<ContaPagar> CriarParcelas(
        string? numeroDocumento,
        DateOnly dataEmissao,
        Guid? pagadorId,
        Guid recebedorId,
        DateOnly dataVencimento,
        Guid formaPagamentoId,
        Guid? cartaoId,
        Guid? contaBancariaId,
        decimal valorOriginal,
        decimal valorDesconto,
        decimal valorJuros,
        decimal valorMulta,
        int quantidadeParcelas,
        Guid? origemCompraPlanejadaId,
        string descricao,
        string? observacao,
        Guid statusContaId,
        bool ehRecorrente,
        Guid? regraRecorrenciaId,
        OrigemLancamento origem,
        IReadOnlyCollection<RateioPlano> rateios,
        DateOnly? dataAtual = null)
    {
        if (quantidadeParcelas <= 1)
        {
            return
            [
                Criar(
                    numeroDocumento,
                    dataEmissao,
                    pagadorId,
                    recebedorId,
                    dataVencimento,
                    formaPagamentoId,
                    cartaoId,
                    contaBancariaId,
                    valorOriginal,
                    valorDesconto,
                    valorJuros,
                    valorMulta,
                    1,
                    1,
                    null,
                    origemCompraPlanejadaId,
                    descricao,
                    observacao,
                    StatusParaVencimento(statusContaId, dataVencimento, dataAtual),
                    ehRecorrente,
                    regraRecorrenciaId,
                    origem,
                    rateios)
            ];
        }

        var valorLiquidoTotal = CalcularValorLiquido(valorOriginal, valorDesconto, valorJuros, valorMulta);
        ValidarRateios(rateios, valorLiquidoTotal);

        var valorOriginalParcelado = ParcelamentoHelper.Distribuir(valorOriginal, quantidadeParcelas).ToArray();
        var valorDescontoParcelado = ParcelamentoHelper.Distribuir(valorDesconto, quantidadeParcelas).ToArray();
        var valorJurosParcelado = ParcelamentoHelper.Distribuir(valorJuros, quantidadeParcelas).ToArray();
        var valorMultaParcelado = ParcelamentoHelper.Distribuir(valorMulta, quantidadeParcelas).ToArray();

        var grupoParcelamentoId = Guid.NewGuid();
        var parcelas = new List<ContaPagar>(quantidadeParcelas);

        for (var index = 0; index < quantidadeParcelas; index++)
        {
            var dataVenc = dataVencimento.AddMonths(index);
            var statusParaParcela = StatusParaVencimento(statusContaId, dataVenc, dataAtual);

            // O líquido da parcela é derivado dos componentes já distribuídos (e não de uma
            // distribuição própria): assim ele bate com o que a parcela recalcula e a soma fecha no total.
            var valorParcela = CalcularValorLiquido(
                valorOriginalParcelado[index],
                valorDescontoParcelado[index],
                valorJurosParcelado[index],
                valorMultaParcelado[index]);
            var rateiosParcela = ParcelamentoHelper.DistribuirRateios(rateios, valorParcela, valorLiquidoTotal);
            var descricaoParcela = AjustarDescricaoParcela(descricao, index + 1, quantidadeParcelas);

            parcelas.Add(Criar(
                numeroDocumento,
                dataEmissao,
                pagadorId,
                recebedorId,
                dataVenc,
                formaPagamentoId,
                cartaoId,
                contaBancariaId,
                valorOriginalParcelado[index],
                valorDescontoParcelado[index],
                valorJurosParcelado[index],
                valorMultaParcelado[index],
                quantidadeParcelas,
                index + 1,
                grupoParcelamentoId,
                origemCompraPlanejadaId,
                descricaoParcela,
                observacao,
                statusParaParcela,
                ehRecorrente,
                regraRecorrenciaId,
                origem,
                rateiosParcela));
        }

        return parcelas;
    }

    public static IReadOnlyCollection<ContaPagar> CriarParcelasCartao(
        string? numeroDocumento,
        DateOnly dataEmissao,
        Guid? pagadorId,
        Guid recebedorId,
        Guid formaPagamentoId,
        Guid cartaoId,
        decimal valorOriginal,
        decimal valorDesconto,
        decimal valorJuros,
        decimal valorMulta,
        int quantidadeParcelas,
        Guid? origemCompraPlanejadaId,
        string descricao,
        string? observacao,
        Guid statusContaId,
        bool ehRecorrente,
        Guid? regraRecorrenciaId,
        OrigemLancamento origem,
        IReadOnlyCollection<RateioPlano> rateios,
        int diaFechamentoFatura,
        int diaVencimentoFatura,
        DateOnly? dataCompra = null,
        DateOnly? dataVencimentoFaturaOverride = null)
    {
        var valorLiquidoTotal = CalcularValorLiquido(valorOriginal, valorDesconto, valorJuros, valorMulta);
        ValidarRateios(rateios, valorLiquidoTotal);

        var dataReferenciaCompetencia = dataCompra ?? dataEmissao;

        if (quantidadeParcelas <= 1)
        {
            var dataVencimento = dataVencimentoFaturaOverride
                ?? FaturaCartaoCompetencia.Calcular(dataReferenciaCompetencia, diaFechamentoFatura, diaVencimentoFatura).DataVencimento;
            return
            [
                Criar(
                    numeroDocumento,
                    dataEmissao,
                    pagadorId,
                    recebedorId,
                    dataVencimento,
                    formaPagamentoId,
                    cartaoId,
                    null,
                    valorOriginal,
                    valorDesconto,
                    valorJuros,
                    valorMulta,
                    1,
                    1,
                    null,
                    origemCompraPlanejadaId,
                    descricao,
                    observacao,
                    statusContaId,
                    ehRecorrente,
                    regraRecorrenciaId,
                    origem,
                    rateios,
                    dataCompra)
            ];
        }

        var valorOriginalParcelado = ParcelamentoHelper.Distribuir(valorOriginal, quantidadeParcelas).ToArray();
        var valorDescontoParcelado = ParcelamentoHelper.Distribuir(valorDesconto, quantidadeParcelas).ToArray();
        var valorJurosParcelado = ParcelamentoHelper.Distribuir(valorJuros, quantidadeParcelas).ToArray();
        var valorMultaParcelado = ParcelamentoHelper.Distribuir(valorMulta, quantidadeParcelas).ToArray();

        var grupoParcelamentoId = Guid.NewGuid();
        var parcelas = new List<ContaPagar>(quantidadeParcelas);

        for (var index = 0; index < quantidadeParcelas; index++)
        {
            var dataEmissaoParcela = dataEmissao.AddMonths(index);
            var dataVencimentoParcela = dataVencimentoFaturaOverride.HasValue
                ? FaturaCartaoCompetencia.AvancarVencimento(dataVencimentoFaturaOverride.Value, index, diaVencimentoFatura)
                : FaturaCartaoCompetencia.CalcularParcela(dataReferenciaCompetencia, diaFechamentoFatura, diaVencimentoFatura, index).DataVencimento;
            // O líquido da parcela é derivado dos componentes já distribuídos (e não de uma
            // distribuição própria): assim ele bate com o que a parcela recalcula e a soma fecha no total.
            var valorParcela = CalcularValorLiquido(
                valorOriginalParcelado[index],
                valorDescontoParcelado[index],
                valorJurosParcelado[index],
                valorMultaParcelado[index]);
            var rateiosParcela = ParcelamentoHelper.DistribuirRateios(rateios, valorParcela, valorLiquidoTotal);
            var descricaoParcela = AjustarDescricaoParcela(descricao, index + 1, quantidadeParcelas);

            parcelas.Add(Criar(
                numeroDocumento,
                dataEmissaoParcela,
                pagadorId,
                recebedorId,
                dataVencimentoParcela,
                formaPagamentoId,
                cartaoId,
                null,
                valorOriginalParcelado[index],
                valorDescontoParcelado[index],
                valorJurosParcelado[index],
                valorMultaParcelado[index],
                quantidadeParcelas,
                index + 1,
                grupoParcelamentoId,
                origemCompraPlanejadaId,
                descricaoParcela,
                observacao,
                statusContaId,
                ehRecorrente,
                regraRecorrenciaId,
                origem,
                rateiosParcela,
                dataCompra));
        }

        return parcelas;
    }

    public static IReadOnlyCollection<ContaPagar> CriarParcelasCartaoImportadas(
        DateOnly dataEmissaoParcelaAtual,
        Guid? pagadorId,
        Guid recebedorId,
        Guid formaPagamentoId,
        Guid cartaoId,
        decimal valorParcela,
        int numeroParcelaAtual,
        int quantidadeParcelas,
        string descricao,
        string? observacao,
        bool ehRecorrente,
        Guid? regraRecorrenciaId,
        IReadOnlyCollection<RateioPlano> rateiosParcela,
        DateOnly dataVencimentoParcelaAtual,
        DateOnly? dataCompra = null,
        int? diaVencimentoFatura = null)
    {
        if (numeroParcelaAtual < 1 || quantidadeParcelas < numeroParcelaAtual)
            throw new ArgumentException("Parcela atual inválida.", nameof(numeroParcelaAtual));

        ValidarRateios(rateiosParcela, valorParcela);
        var grupoParcelamentoId = quantidadeParcelas > 1 ? Guid.NewGuid() : (Guid?)null;
        var parcelas = new List<ContaPagar>(quantidadeParcelas - numeroParcelaAtual + 1);

        for (var numero = numeroParcelaAtual; numero <= quantidadeParcelas; numero++)
        {
            var deslocamento = numero - numeroParcelaAtual;
            var rateios = rateiosParcela
                .Select(x => RateioPlano.CreateSigned(x.ContaGerencialId, x.Valor))
                .ToArray();
            parcelas.Add(Criar(
                null, dataEmissaoParcelaAtual.AddMonths(deslocamento), pagadorId, recebedorId,
                diaVencimentoFatura.HasValue
                    ? FaturaCartaoCompetencia.AvancarVencimento(dataVencimentoParcelaAtual, deslocamento, diaVencimentoFatura.Value)
                    : dataVencimentoParcelaAtual.AddMonths(deslocamento),
                formaPagamentoId, cartaoId, null,
                valorParcela, 0, 0, 0, quantidadeParcelas, numero, grupoParcelamentoId, null,
                quantidadeParcelas > 1 ? AjustarDescricaoParcela(descricao, numero, quantidadeParcelas) : descricao,
                observacao, StatusConta.EmFaturaId, ehRecorrente, regraRecorrenciaId,
                OrigemLancamento.Importacao, rateios, dataCompra));
        }

        return parcelas;
    }

    private static string AjustarDescricaoParcela(string descricao, int numeroParcela, int quantidadeParcelas)
        => ContaFinanceiraRegras.AjustarDescricaoParcela(descricao, numeroParcela, quantidadeParcelas);

    // Conta com vencimento em mês posterior ao atual nasce "Futuro" (parcelada ou não).
    private static Guid StatusParaVencimento(Guid statusContaId, DateOnly dataVencimento, DateOnly? dataAtual) =>
        dataAtual.HasValue && ContaFinanceiraRegras.VencimentoEmMesFuturo(dataVencimento, dataAtual.Value)
            ? StatusConta.FuturoId
            : statusContaId;

    public void Atualizar(
        string? numeroDocumento,
        DateOnly dataEmissao,
        Guid? pagadorId,
        Guid recebedorId,
        DateOnly dataVencimento,
        Guid formaPagamentoId,
        Guid? cartaoId,
        Guid? contaBancariaId,
        decimal valorOriginal,
        decimal valorDesconto,
        decimal valorJuros,
        decimal valorMulta,
        string descricao,
        string? observacao,
        IReadOnlyCollection<RateioPlano> rateios,
        DateOnly? dataCompra = null)
    {
        ContaFinanceiraRegras.GarantirEditavel(StatusContaId);

        // A edição não decide o status (ARQ-03/INT-33): ele só alterna entre "Em fatura" e
        // "Pendente" quando o cartão entra ou sai da conta; os demais estados — inclusive o
        // pagamento parcial — são preservados.
        var statusContaId = cartaoId.HasValue && StatusContaId != StatusConta.ParcialId
            ? StatusConta.EmFaturaId
            : StatusContaId == StatusConta.EmFaturaId ? StatusConta.PendenteId : StatusContaId;

        DefinirCampos(
            numeroDocumento,
            dataEmissao,
            pagadorId,
            recebedorId,
            dataVencimento,
            formaPagamentoId,
            cartaoId,
            contaBancariaId,
            valorOriginal,
            valorDesconto,
            valorJuros,
            valorMulta,
            QuantidadeParcelas,
            NumeroParcela,
            GrupoParcelamentoId,
            OrigemCompraPlanejadaId,
            descricao,
            observacao,
            statusContaId,
            EhRecorrente,
            RegraRecorrenciaId,
            Origem,
            dataCompra);
        SubstituirRateios(rateios);
    }

    public void VincularRecorrencia(Guid regraRecorrenciaId)
    {
        ContaFinanceiraRegras.GarantirEditavel(StatusContaId);
        DefinirVinculoRecorrencia(regraRecorrenciaId);
    }

    /// <summary>
    /// Vincula a regra a um lançamento já liquidado sem editar nenhum campo dele
    /// (ex.: salário/Petlove de dez/2026): a conta liquidada fica como está e a
    /// regra gera as ocorrências futuras. Conta cancelada continua barrada.
    /// </summary>
    public void VincularRecorrenciaSemEditar(Guid regraRecorrenciaId)
    {
        if (StatusContaId == StatusConta.CanceladaId)
            throw new InvalidOperationException("Não é permitido vincular recorrência a contas canceladas.");

        DefinirVinculoRecorrencia(regraRecorrenciaId);
    }

    private void DefinirVinculoRecorrencia(Guid regraRecorrenciaId)
    {
        if (regraRecorrenciaId == Guid.Empty)
        {
            throw new ArgumentException("Regra de recorrência é obrigatória.", nameof(regraRecorrenciaId));
        }

        EhRecorrente = true;
        RegraRecorrenciaId = regraRecorrenciaId;
    }

    /// <summary>Quita a conta (inclusive o restante de uma conta com pagamento parcial).</summary>
    public void Liquidar(DateOnly dataLiquidacao, Guid contaBancariaId)
    {
        ContaFinanceiraRegras.GarantirPodeLiquidar(StatusContaId);

        DataLiquidacao = dataLiquidacao;
        ContaBancariaId = contaBancariaId;
        StatusContaId = StatusConta.LiquidadaId;
    }

    /// <summary>Registra um pagamento que não quita a conta: ela fica "Parcial" e não emite o evento de liquidação.</summary>
    public void RegistrarPagamentoParcial(DateOnly dataLiquidacao, Guid contaBancariaId)
    {
        ContaFinanceiraRegras.GarantirPodeLiquidar(StatusContaId);

        DataLiquidacao = dataLiquidacao;
        ContaBancariaId = contaBancariaId;
        StatusContaId = StatusConta.ParcialId;
    }

    public void AjustarValorConciliacaoFatura(decimal valorFatura, IReadOnlyCollection<RateioPlano> rateios)
    {
        if (!CartaoId.HasValue || StatusContaId == StatusConta.LiquidadaId || StatusContaId == StatusConta.CanceladaId)
            throw new InvalidOperationException("Somente compras de cartão abertas podem ter o valor conciliado.");
        if (valorFatura == 0 || Math.Sign(valorFatura) != Math.Sign(ValorLiquido)
            || decimal.Round(valorFatura, 2) != valorFatura)
            throw new ArgumentException("Valor da fatura deve preservar o sinal e conter no máximo duas casas decimais.", nameof(valorFatura));

        // Valida antes de mudar o agregado, preservando os componentes financeiros e os vínculos.
        ValidarRateios(rateios, valorFatura);
        foreach (var rateio in rateios)
            if (rateio.ContaGerencialId == Guid.Empty || rateio.Valor == 0
                || Math.Sign(rateio.Valor) != Math.Sign(valorFatura)
                || decimal.Round(rateio.Valor, 2) != rateio.Valor)
                throw new ArgumentException("Rateio inválido para o valor conciliado.", nameof(rateios));

        ValorOriginal = valorFatura + ValorDesconto - ValorJuros - ValorMulta;
        ValorLiquido = valorFatura;
        SubstituirRateios(rateios);
    }

    public void AtualizarValorLiquido(decimal novoValorLiquido, IReadOnlyCollection<RateioPlano> rateios)
    {
        ContaFinanceiraRegras.GarantirEditavel(StatusContaId);

        if (novoValorLiquido <= 0)
        {
            throw new ArgumentException("Valor líquido deve ser maior que zero.", nameof(novoValorLiquido));
        }

        var novoValorOriginal = decimal.Round(novoValorLiquido + ValorDesconto - ValorJuros - ValorMulta, 2, MidpointRounding.AwayFromZero);
        if (novoValorOriginal <= 0)
        {
            throw new ArgumentException("Valor original deve ser maior que zero.", nameof(novoValorLiquido));
        }

        ValorOriginal = novoValorOriginal;
        ValorLiquido = decimal.Round(novoValorLiquido, 2, MidpointRounding.AwayFromZero);
        SubstituirRateios(rateios);
    }

    /// <summary>
    /// Desfaz a liquidação: compra de cartão volta para "Em fatura" e as demais para "Pendente".
    /// A conta bancária é mantida como a prevista para o próximo pagamento.
    /// </summary>
    public void Estornar()
    {
        ContaFinanceiraRegras.GarantirPodeEstornar(StatusContaId);

        StatusContaId = CartaoId.HasValue ? StatusConta.EmFaturaId : StatusConta.PendenteId;
        DataLiquidacao = null;
    }

    public bool CanceladaPorPausaRecorrencia { get; private set; }

    public void CancelarPorPausaRecorrencia()
    {
        // Ocorrências de cartão nascem EmFatura (fatura futura); as demais, Futuro.
        if (StatusContaId != StatusConta.FuturoId && StatusContaId != StatusConta.EmFaturaId) return;
        Cancelar();
        CanceladaPorPausaRecorrencia = true;
    }

    public void RetomarAposPausaRecorrencia()
    {
        if (!CanceladaPorPausaRecorrencia || StatusContaId != StatusConta.CanceladaId) return;
        StatusContaId = CartaoId.HasValue ? StatusConta.EmFaturaId : StatusConta.FuturoId;
        CanceladaPorPausaRecorrencia = false;
    }

    /// <summary>
    /// Retira da fatura uma compra ligada a uma regra de recorrência. A conta é cancelada e mantida
    /// (não excluída) para que a geração da regra continue reconhecendo o mês como já tratado.
    /// </summary>
    public void RemoverDaFatura()
    {
        Cancelar();
        RemovidaDaFatura = true;
    }

    internal static DateOnly? CalcularCompetenciaRecorrencia(OrigemLancamento origem, Guid? regraRecorrenciaId, DateOnly dataVencimento) =>
        origem == OrigemLancamento.Recorrencia && regraRecorrenciaId.HasValue
            ? new DateOnly(dataVencimento.Year, dataVencimento.Month, 1)
            : null;

    public void VincularPlano(Guid planoId)
    {
        if (planoId == Guid.Empty)
            throw new ArgumentException("Plano é obrigatório.", nameof(planoId));

        PlanoId = planoId;
    }

    public void Cancelar()
    {
        if (ContaFinanceiraRegras.GarantirPodeCancelar(StatusContaId))
            StatusContaId = StatusConta.CanceladaId;
    }

    public void DefinirGrupoReembolso(Guid grupoReembolsoId)
    {
        GrupoReembolsoId = grupoReembolsoId;
    }

    /// <summary>Desfaz o vínculo com um reembolso cancelado, liberando a conta para um novo (PRD-02).</summary>
    public void LimparGrupoReembolso()
    {
        GrupoReembolsoId = null;
    }

    public void DefinirGrupoPagadores(Guid grupoPagadoresId)
    {
        GrupoPagadoresId = grupoPagadoresId;
    }

    public void VincularOrigemImportacao(Guid importacaoWhatsappId)
    {
        if (importacaoWhatsappId == Guid.Empty)
        {
            throw new ArgumentException("Importação é obrigatória.", nameof(importacaoWhatsappId));
        }

        OrigemImportacaoWhatsappId = importacaoWhatsappId;
    }

    public void VincularFaturaCartao(Guid faturaCartaoId)
    {
        if (faturaCartaoId == Guid.Empty)
        {
            throw new ArgumentException("Fatura é obrigatória.", nameof(faturaCartaoId));
        }

        FaturaCartaoId = faturaCartaoId;
    }

    /// <summary>
    /// Conta a pagar consolidada da fatura (gerada no fechamento ou na aprovação de importação): é só o
    /// instrumento de pagamento da fatura, sem cartão próprio.
    /// </summary>
    public bool EhContaDaFatura => FaturaCartaoId.HasValue && !CartaoId.HasValue;

    /// <summary>
    /// INT-28: a conta da fatura acompanha o total da fatura enquanto não foi paga — compras
    /// lançadas, editadas ou estornadas depois do fechamento mudam o total e a conta junto.
    /// </summary>
    public void AtualizarValorDaFatura(decimal valorTotalFatura)
    {
        if (!EhContaDaFatura)
        {
            throw new InvalidOperationException("Somente a conta da fatura acompanha o total da fatura.");
        }

        if (StatusContaId == StatusConta.LiquidadaId || StatusContaId == StatusConta.ParcialId || StatusContaId == StatusConta.CanceladaId)
        {
            throw new InvalidOperationException("Conta da fatura já paga ou cancelada não tem o valor alterado.");
        }

        if (valorTotalFatura <= 0)
        {
            throw new ArgumentException("Valor da fatura deve ser maior que zero.", nameof(valorTotalFatura));
        }

        ValorOriginal = CalculoFinanceiro.Arredondar(valorTotalFatura);
        ValorDesconto = 0m;
        ValorJuros = 0m;
        ValorMulta = 0m;
        ValorLiquido = ValorOriginal;
    }

    public void ReatribuirFaturaCartao(Guid? novaFaturaCartaoId)
    {
        FaturaCartaoId = novaFaturaCartaoId;
    }

    public void DefinirChaveSerieImportacaoCartao(string? chaveSerie)
    {
        ChaveSerieImportacaoCartao = string.IsNullOrWhiteSpace(chaveSerie) ? null : chaveSerie.Trim();
    }

    public void VincularContaContraria(Guid contaVinculadaId, TipoContaVinculada tipo)
    {
        if (contaVinculadaId == Guid.Empty)
        {
            throw new ArgumentException("Conta vinculada é obrigatória.", nameof(contaVinculadaId));
        }

        ContaVinculadaId = contaVinculadaId;
        TipoContaVinculada = tipo;
    }

    public void DesvincularContaContraria()
    {
        ContaVinculadaId = null;
        TipoContaVinculada = null;
    }

    private void DefinirCampos(
        string? numeroDocumento,
        DateOnly dataEmissao,
        Guid? pagadorId,
        Guid recebedorId,
        DateOnly dataVencimento,
        Guid formaPagamentoId,
        Guid? cartaoId,
        Guid? contaBancariaId,
        decimal valorOriginal,
        decimal valorDesconto,
        decimal valorJuros,
        decimal valorMulta,
        int quantidadeParcelas,
        int numeroParcela,
        Guid? grupoParcelamentoId,
        Guid? origemCompraPlanejadaId,
        string descricao,
        string? observacao,
        Guid statusContaId,
        bool ehRecorrente,
        Guid? regraRecorrenciaId,
        OrigemLancamento origem,
        DateOnly? dataCompra = null)
    {
        if (recebedorId == Guid.Empty)
        {
            throw new ArgumentException("Recebedor é obrigatório.", nameof(recebedorId));
        }

        if (formaPagamentoId == Guid.Empty)
        {
            throw new ArgumentException("Forma de pagamento é obrigatória.", nameof(formaPagamentoId));
        }

        if (string.IsNullOrWhiteSpace(descricao))
        {
            throw new ArgumentException("Descrição é obrigatória.", nameof(descricao));
        }

        if (quantidadeParcelas < 1)
        {
            throw new ArgumentException("Quantidade de parcelas inválida.", nameof(quantidadeParcelas));
        }

        if (numeroParcela < 1 || numeroParcela > quantidadeParcelas)
        {
            throw new ArgumentException("Número da parcela inválido.", nameof(numeroParcela));
        }

        NumeroDocumento = string.IsNullOrWhiteSpace(numeroDocumento) ? null : numeroDocumento.Trim();
        DataEmissao = dataEmissao;
        PagadorId = pagadorId;
        RecebedorId = recebedorId;
        DataVencimento = dataVencimento;
        FormaPagamentoId = formaPagamentoId;
        CartaoId = cartaoId;
        ContaBancariaId = contaBancariaId;
        ValorOriginal = decimal.Round(valorOriginal, 2, MidpointRounding.AwayFromZero);
        ValorDesconto = decimal.Round(valorDesconto, 2, MidpointRounding.AwayFromZero);
        ValorJuros = decimal.Round(valorJuros, 2, MidpointRounding.AwayFromZero);
        ValorMulta = decimal.Round(valorMulta, 2, MidpointRounding.AwayFromZero);
        ValorLiquido = CalcularValorLiquido(valorOriginal, valorDesconto, valorJuros, valorMulta);
        QuantidadeParcelas = quantidadeParcelas;
        NumeroParcela = numeroParcela;
        GrupoParcelamentoId = grupoParcelamentoId;
        OrigemCompraPlanejadaId = origemCompraPlanejadaId;
        Descricao = descricao.Trim();
        Observacao = string.IsNullOrWhiteSpace(observacao) ? null : observacao.Trim();
        // Compra de cartão não é uma conta em aberto: fica "Em fatura" e será
        // liquidada em massa quando a fatura do cartão for paga (e vice-versa
        // quando o cartão é removido da conta).
        StatusContaId = statusContaId switch
        {
            _ when cartaoId.HasValue && statusContaId == StatusConta.PendenteId => StatusConta.EmFaturaId,
            _ when !cartaoId.HasValue && statusContaId == StatusConta.EmFaturaId => StatusConta.PendenteId,
            _ => statusContaId
        };
        EhRecorrente = ehRecorrente;
        RegraRecorrenciaId = regraRecorrenciaId;
        Origem = origem;
        DataCompra = dataCompra;

        if (ValorLiquido == 0)
        {
            throw new ArgumentException("Valor liquido deve ser diferente de zero.", nameof(valorOriginal));
        }

        if (ValorLiquido < 0 && !CartaoId.HasValue)
        {
            throw new ArgumentException("Valor liquido deve ser maior que zero para contas operacionais.", nameof(valorOriginal));
        }
    }

    /// <summary>
    /// Reclassifica a categoria (rateio por conta gerencial) sem mexer em valor, saldo, status,
    /// vencimento, fatura, pessoas ou descrição. Vale também para conta liquidada, item de fatura
    /// fechada/paga e mês fechado: a categoria é só classificação e não pede estorno. O rateio
    /// continua tendo de fechar exatamente o valor líquido. Conta cancelada segue barrada.
    /// </summary>
    public void ReclassificarRateios(IReadOnlyCollection<RateioPlano> rateios)
    {
        if (StatusContaId == StatusConta.CanceladaId)
            throw new InvalidOperationException("Não é permitido alterar a categoria de contas canceladas.");

        SubstituirRateios(rateios);
    }

    private void SubstituirRateios(IReadOnlyCollection<RateioPlano> rateios)
    {
        ValidarRateios(rateios, ValorLiquido);
        _rateios.Clear();
        _rateios.AddRange(rateios.Select(rateio => RateioContaGerencial.CriarContaPagar(Id, rateio, ValorLiquido)));
    }

    private static void ValidarRateios(IReadOnlyCollection<RateioPlano> rateios, decimal valorLiquido)
        => ContaFinanceiraRegras.ValidarRateios(rateios, valorLiquido);

    private static decimal CalcularValorLiquido(decimal valorOriginal, decimal valorDesconto, decimal valorJuros, decimal valorMulta)
        => CalculoFinanceiro.ValorLiquido(valorOriginal, valorDesconto, valorJuros, valorMulta);
}
