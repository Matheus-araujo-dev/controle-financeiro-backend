using System.Text.RegularExpressions;
using ControleFinanceiro.Domain.Financeiro.Events;
using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.Financeiro;

public sealed class ContaReceber : TenantEntity
{
    private static readonly Regex ParcelaDescricaoRegex = new(
        @"(?<!\d)(?<atual>\d{1,2})\s*/\s*(?<total>\d{1,2})(?!\d)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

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
                    statusContaId,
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
            var statusParaParcela = dataAtual.HasValue &&
                (dataVenc.Year > dataAtual.Value.Year ||
                 (dataVenc.Year == dataAtual.Value.Year && dataVenc.Month > dataAtual.Value.Month))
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
        Guid statusContaId,
        IReadOnlyCollection<RateioPlano> rateios)
    {
        if (StatusContaId == StatusConta.LiquidadaId || StatusContaId == StatusConta.CanceladaId)
        {
            throw new InvalidOperationException("Não é permitido editar contas liquidadas ou canceladas.");
        }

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
        if (StatusContaId == StatusConta.LiquidadaId || StatusContaId == StatusConta.CanceladaId)
        {
            throw new InvalidOperationException("Não é permitido editar contas liquidadas ou canceladas.");
        }

        if (regraRecorrenciaId == Guid.Empty)
        {
            throw new ArgumentException("Regra de recorrência é obrigatória.", nameof(regraRecorrenciaId));
        }

        EhRecorrente = true;
        RegraRecorrenciaId = regraRecorrenciaId;
    }

    public void Liquidar(DateOnly dataLiquidacao, Guid contaBancariaId, Guid statusContaLiquidadaId)
    {
        if (StatusContaId == StatusConta.CanceladaId)
        {
            throw new InvalidOperationException("Conta cancelada não pode ser liquidada.");
        }

        DataLiquidacao = dataLiquidacao;
        ContaBancariaId = contaBancariaId;
        StatusContaId = statusContaLiquidadaId;
        AddDomainEvent(new ContaReceberRecebidaEvent(Id, NumeroDocumento, PagadorId, Descricao, ValorLiquido, dataLiquidacao, contaBancariaId));
    }

    public void AtualizarValorLiquido(decimal novoValorLiquido, IReadOnlyCollection<RateioPlano> rateios)
    {
        if (StatusContaId == StatusConta.LiquidadaId || StatusContaId == StatusConta.CanceladaId)
        {
            throw new InvalidOperationException("Não é permitido editar contas liquidadas ou canceladas.");
        }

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

    public void Estornar(Guid statusContaPendenteId)
    {
        if (StatusContaId != StatusConta.LiquidadaId && StatusContaId != StatusConta.ParcialId)
        {
            throw new InvalidOperationException("Apenas contas liquidadas ou com pagamento parcial podem ser estornadas.");
        }

        StatusContaId = statusContaPendenteId;
        DataLiquidacao = null;
        ContaBancariaId = null;
    }

    public bool CanceladaPorPausaRecorrencia { get; private set; }

    public void CancelarPorPausaRecorrencia()
    {
        if (StatusContaId != StatusConta.FuturoId) return;
        Cancelar(StatusConta.CanceladaId);
        CanceladaPorPausaRecorrencia = true;
    }

    public void RetomarAposPausaRecorrencia()
    {
        if (!CanceladaPorPausaRecorrencia || StatusContaId != StatusConta.CanceladaId) return;
        StatusContaId = StatusConta.FuturoId;
        CanceladaPorPausaRecorrencia = false;
    }

    public void Cancelar(Guid statusContaCanceladaId)
    {
        if (StatusContaId == StatusConta.LiquidadaId)
        {
            throw new InvalidOperationException("Conta liquidada não pode ser cancelada.");
        }

        StatusContaId = statusContaCanceladaId;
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

    private void SubstituirRateios(IReadOnlyCollection<RateioPlano> rateios)
    {
        ValidarRateios(rateios, ValorLiquido);
        _rateios.Clear();
        _rateios.AddRange(rateios.Select(rateio => RateioContaGerencial.CriarContaReceber(Id, rateio, ValorLiquido)));
    }

    private static void ValidarRateios(IReadOnlyCollection<RateioPlano> rateios, decimal valorLiquido)
    {
        if (rateios.Count == 0)
        {
            throw new ArgumentException("Ao menos um rateio é obrigatório.", nameof(rateios));
        }

        var totalRateio = rateios.Sum(x => x.Valor);

        if (totalRateio != valorLiquido)
        {
            throw new ArgumentException("A soma dos rateios deve fechar exatamente o valor líquido.", nameof(rateios));
        }
    }

    public void DefinirGrupoReembolso(Guid grupoReembolsoId)
    {
        GrupoReembolsoId = grupoReembolsoId;
    }

    public void DefinirGrupoRecebedores(Guid grupoRecebedoresId)
    {
        GrupoRecebedoresId = grupoRecebedoresId;
    }

    private static string AjustarDescricaoParcela(string descricao, int numeroParcela, int quantidadeParcelas)
    {
        if (string.IsNullOrWhiteSpace(descricao))
            return descricao;

        var semMarcador = ParcelaDescricaoRegex.Replace(descricao, string.Empty).Trim();
        return $"{semMarcador} {numeroParcela}/{quantidadeParcelas}";
    }

    private static decimal CalcularValorLiquido(decimal valorOriginal, decimal valorDesconto, decimal valorJuros, decimal valorMulta)
        => CalculoFinanceiro.ValorLiquido(valorOriginal, valorDesconto, valorJuros, valorMulta);
}
