using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.Financeiro;

public sealed class ContaReceber : TenantEntityExcluivel
{
    private readonly List<RateioContaGerencial> _rateios = [];

    private ContaReceber()
    {
    }

    public string? NumeroDocumento { get; private set; }

    public DateOnly DataEmissao { get; private set; }

    public Guid? RecebedorId { get; private set; }

    public Guid PagadorId { get; private set; }

    public DateOnly DataVencimento { get; private set; }

    public DateOnly? DataLiquidacao { get; private set; }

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

    public string Descricao { get; private set; } = string.Empty;

    public string? Observacao { get; private set; }

    public Guid StatusContaId { get; private set; }

    public bool EhRecorrente { get; private set; }

    public Guid? RegraRecorrenciaId { get; private set; }

    public OrigemLancamento Origem { get; private set; }

    public Guid? ContaVinculadaId { get; private set; }

    public TipoContaVinculada? TipoContaVinculada { get; private set; }

    public Guid? GrupoReembolsoId { get; private set; }

    public Guid? GrupoRecebedoresId { get; private set; }

    public IReadOnlyCollection<RateioContaGerencial> Rateios => _rateios;

    /// <summary>Mês que identifica a ocorrência gerada pela regra de recorrência (ver <see cref="ContaPagar.CompetenciaRecorrencia"/>).</summary>
    public DateOnly? CompetenciaRecorrencia { get; private set; }

    public static ContaReceber Criar(
        string? numeroDocumento,
        DateOnly dataEmissao,
        Guid? recebedorId,
        Guid pagadorId,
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
        string descricao,
        string? observacao,
        Guid statusContaId,
        bool ehRecorrente,
        Guid? regraRecorrenciaId,
        OrigemLancamento origem,
        IReadOnlyCollection<RateioPlano> rateios)
    {
        var conta = new ContaReceber();
        conta.DefinirCampos(
            numeroDocumento,
            dataEmissao,
            recebedorId,
            pagadorId,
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
            descricao,
            observacao,
            statusContaId,
            ehRecorrente,
            regraRecorrenciaId,
            origem);
        conta.SubstituirRateios(rateios);
        conta.CompetenciaRecorrencia = ContaPagar.CalcularCompetenciaRecorrencia(origem, regraRecorrenciaId, dataVencimento);
        return conta;
    }

    public static IReadOnlyCollection<ContaReceber> CriarParcelas(
        string? numeroDocumento,
        DateOnly dataEmissao,
        Guid? recebedorId,
        Guid pagadorId,
        DateOnly dataVencimento,
        Guid formaPagamentoId,
        Guid? cartaoId,
        Guid? contaBancariaId,
        decimal valorOriginal,
        decimal valorDesconto,
        decimal valorJuros,
        decimal valorMulta,
        int quantidadeParcelas,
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
                    recebedorId,
                    pagadorId,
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
                    descricao,
                    observacao,
                    dataAtual.HasValue && ContaFinanceiraRegras.VencimentoEmMesFuturo(dataVencimento, dataAtual.Value)
                        ? StatusConta.FuturoId
                        : statusContaId,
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
        var parcelas = new List<ContaReceber>(quantidadeParcelas);

        for (var index = 0; index < quantidadeParcelas; index++)
        {
            var dataVenc = dataVencimento.AddMonths(index);
            var statusParaParcela = dataAtual.HasValue && ContaFinanceiraRegras.VencimentoEmMesFuturo(dataVenc, dataAtual.Value)
                ? StatusConta.FuturoId
                : statusContaId;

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
                recebedorId,
                pagadorId,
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

    public void Atualizar(
        string? numeroDocumento,
        DateOnly dataEmissao,
        Guid? recebedorId,
        Guid pagadorId,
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
        IReadOnlyCollection<RateioPlano> rateios)
    {
        ContaFinanceiraRegras.GarantirEditavel(StatusContaId);

        // A edição não decide o status (ARQ-03/INT-33): o estado atual é preservado.
        var statusContaId = StatusContaId;

        DefinirCampos(
            numeroDocumento,
            dataEmissao,
            recebedorId,
            pagadorId,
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
            descricao,
            observacao,
            statusContaId,
            EhRecorrente,
            RegraRecorrenciaId,
            Origem);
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

    /// <summary>Quita a conta (inclusive o restante de uma conta com recebimento parcial).</summary>
    public void Liquidar(DateOnly dataLiquidacao, Guid contaBancariaId)
    {
        ContaFinanceiraRegras.GarantirPodeLiquidar(StatusContaId);

        DataLiquidacao = dataLiquidacao;
        ContaBancariaId = contaBancariaId;
        StatusContaId = StatusConta.LiquidadaId;
    }

    /// <summary>Registra um recebimento que não quita a conta: ela fica "Parcial".</summary>
    public void RegistrarPagamentoParcial(DateOnly dataLiquidacao, Guid contaBancariaId)
    {
        ContaFinanceiraRegras.GarantirPodeLiquidar(StatusContaId);

        DataLiquidacao = dataLiquidacao;
        ContaBancariaId = contaBancariaId;
        StatusContaId = StatusConta.ParcialId;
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

    /// <summary>Desfaz a liquidação; a conta bancária é mantida como a prevista para o próximo recebimento.</summary>
    public void Estornar()
    {
        ContaFinanceiraRegras.GarantirPodeEstornar(StatusContaId);

        StatusContaId = StatusConta.PendenteId;
        DataLiquidacao = null;
    }

    public bool CanceladaPorPausaRecorrencia { get; private set; }

    public void CancelarPorPausaRecorrencia()
    {
        if (StatusContaId != StatusConta.FuturoId) return;
        Cancelar();
        CanceladaPorPausaRecorrencia = true;
    }

    public void RetomarAposPausaRecorrencia()
    {
        if (!CanceladaPorPausaRecorrencia || StatusContaId != StatusConta.CanceladaId) return;
        StatusContaId = StatusConta.FuturoId;
        CanceladaPorPausaRecorrencia = false;
    }

    public void Cancelar()
    {
        if (ContaFinanceiraRegras.GarantirPodeCancelar(StatusContaId))
            StatusContaId = StatusConta.CanceladaId;
    }

    private void DefinirCampos(
        string? numeroDocumento,
        DateOnly dataEmissao,
        Guid? recebedorId,
        Guid pagadorId,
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
        string descricao,
        string? observacao,
        Guid statusContaId,
        bool ehRecorrente,
        Guid? regraRecorrenciaId,
        OrigemLancamento origem)
    {
        if (pagadorId == Guid.Empty)
        {
            throw new ArgumentException("Pagador é obrigatório.", nameof(pagadorId));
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
        RecebedorId = recebedorId;
        PagadorId = pagadorId;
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
        Descricao = descricao.Trim();
        Observacao = string.IsNullOrWhiteSpace(observacao) ? null : observacao.Trim();
        StatusContaId = statusContaId;
        EhRecorrente = ehRecorrente;
        RegraRecorrenciaId = regraRecorrenciaId;
        Origem = origem;

        if (ValorLiquido <= 0)
        {
            throw new ArgumentException("Valor líquido deve ser maior que zero.", nameof(valorOriginal));
        }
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
        _rateios.AddRange(rateios.Select(rateio => RateioContaGerencial.CriarContaReceber(Id, rateio, ValorLiquido)));
    }

    private static void ValidarRateios(IReadOnlyCollection<RateioPlano> rateios, decimal valorLiquido)
        => ContaFinanceiraRegras.ValidarRateios(rateios, valorLiquido);

    public void DefinirGrupoReembolso(Guid grupoReembolsoId)
    {
        GrupoReembolsoId = grupoReembolsoId;
    }

    /// <summary>Desfaz o vínculo com um reembolso cancelado, liberando a conta para um novo (PRD-02).</summary>
    public void LimparGrupoReembolso()
    {
        GrupoReembolsoId = null;
    }

    public void DefinirGrupoRecebedores(Guid grupoRecebedoresId)
    {
        GrupoRecebedoresId = grupoRecebedoresId;
    }

    /// <summary>
    /// Descrição da parcela "x/N": troca só o marcador do fim da descrição; números no meio do
    /// texto (datas, por exemplo) ficam. Regra única, usada também por quem monta parcelas fora do
    /// agregado (reembolso).
    /// </summary>
    public static string AjustarDescricaoParcela(string descricao, int numeroParcela, int quantidadeParcelas)
        => ContaFinanceiraRegras.AjustarDescricaoParcela(descricao, numeroParcela, quantidadeParcelas);

    private static decimal CalcularValorLiquido(decimal valorOriginal, decimal valorDesconto, decimal valorJuros, decimal valorMulta)
        => CalculoFinanceiro.ValorLiquido(valorOriginal, valorDesconto, valorJuros, valorMulta);
}
