using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.PlanejamentoCompras;

public enum PrioridadePlanejamentoCompra
{
    Baixa = 1,
    Media = 2,
    Alta = 3
}

public enum StatusPlanejamentoCompra
{
    Planejada = 1,
    Comprada = 2,
    Cancelada = 3
}

public sealed class PlanejamentoCompra : TenantEntity
{
    private PlanejamentoCompra()
    {
    }

    public string Titulo { get; private set; } = string.Empty;

    public string? Descricao { get; private set; }

    public decimal ValorEstimado { get; private set; }

    public DateOnly? DataDesejada { get; private set; }

    public PrioridadePlanejamentoCompra Prioridade { get; private set; }

    public StatusPlanejamentoCompra Status { get; private set; }

    public bool Parcelavel { get; private set; }

    public int? QuantidadeParcelasDesejada { get; private set; }

    public Guid ContaGerencialId { get; private set; }

    public Guid PagadorId { get; private set; }

    public string? Link { get; private set; }

    public string? Observacao { get; private set; }

    public Guid? ContaPagarGeradaId { get; private set; }

    public DateTime? ConvertidaEmContaPagarEmUtc { get; private set; }

    public static PlanejamentoCompra Criar(
        string titulo,
        string? descricao,
        decimal valorEstimado,
        DateOnly? dataDesejada,
        PrioridadePlanejamentoCompra prioridade,
        bool parcelavel,
        int? quantidadeParcelasDesejada,
        Guid contaGerencialId,
        Guid pagadorId,
        string? link,
        string? observacao)
    {
        var planejamento = new PlanejamentoCompra { Status = StatusPlanejamentoCompra.Planejada };
        planejamento.Atualizar(
            titulo,
            descricao,
            valorEstimado,
            dataDesejada,
            prioridade,
            parcelavel,
            quantidadeParcelasDesejada,
            contaGerencialId,
            pagadorId,
            link,
            observacao);

        return planejamento;
    }

    public void Atualizar(
        string titulo,
        string? descricao,
        decimal valorEstimado,
        DateOnly? dataDesejada,
        PrioridadePlanejamentoCompra prioridade,
        bool parcelavel,
        int? quantidadeParcelasDesejada,
        Guid contaGerencialId,
        Guid pagadorId,
        string? link,
        string? observacao)
    {
        if (string.IsNullOrWhiteSpace(titulo))
        {
            throw new ArgumentException("Título é obrigatório.", nameof(titulo));
        }

        if (valorEstimado <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(valorEstimado), "Valor estimado deve ser maior que zero.");
        }

        if (contaGerencialId == Guid.Empty)
        {
            throw new ArgumentException("Conta gerencial é obrigatória.", nameof(contaGerencialId));
        }

        if (pagadorId == Guid.Empty)
        {
            throw new ArgumentException("Pagador é obrigatório.", nameof(pagadorId));
        }

        if (!string.IsNullOrWhiteSpace(link) &&
            (!Uri.TryCreate(link.Trim(), UriKind.Absolute, out var parsedLink)
                || (parsedLink.Scheme != Uri.UriSchemeHttp && parsedLink.Scheme != Uri.UriSchemeHttps)))
        {
            throw new ArgumentException("Link inválido. Informe uma URL http ou https.", nameof(link));
        }

        if (quantidadeParcelasDesejada.HasValue && quantidadeParcelasDesejada.Value < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(quantidadeParcelasDesejada), "Quantidade de parcelas desejada deve ser maior ou igual a 2.");
        }

        Titulo = titulo.Trim();
        Descricao = NormalizarOpcional(descricao);
        ValorEstimado = decimal.Round(valorEstimado, 2, MidpointRounding.AwayFromZero);
        DataDesejada = dataDesejada;
        Prioridade = prioridade;
        Parcelavel = parcelavel;
        QuantidadeParcelasDesejada = parcelavel ? quantidadeParcelasDesejada : null;
        ContaGerencialId = contaGerencialId;
        PagadorId = pagadorId;
        Link = NormalizarOpcional(link);
        Observacao = NormalizarOpcional(observacao);
    }

    public void MarcarComoConvertidaEmContaPagar(Guid contaPagarId, DateTime convertidaEmUtc)
    {
        if (contaPagarId == Guid.Empty)
        {
            throw new ArgumentException("Conta a pagar gerada e obrigatoria.", nameof(contaPagarId));
        }

        if (ContaPagarGeradaId.HasValue)
        {
            throw new InvalidOperationException("Compra planejada ja foi convertida em conta a pagar.");
        }

        ContaPagarGeradaId = contaPagarId;
        ConvertidaEmContaPagarEmUtc = convertidaEmUtc;
        Status = StatusPlanejamentoCompra.Comprada;
    }

    public void MarcarComoComprada()
    {
        if (Status == StatusPlanejamentoCompra.Comprada)
        {
            throw new InvalidOperationException("Compra planejada ja foi realizada.");
        }

        Status = StatusPlanejamentoCompra.Comprada;
    }

    /// <summary>
    /// Volta a compra para "Planejada". Se ela já gerou uma conta a pagar, só é permitido depois
    /// que essa conta foi cancelada (ARQ-05): do contrário a conta ficaria órfã.
    /// </summary>
    public void ReverterParaPlanejada(bool contaGeradaCancelada = false)
    {
        GarantirSemContaAtiva(contaGeradaCancelada);
        Status = StatusPlanejamentoCompra.Planejada;
        ContaPagarGeradaId = null;
        ConvertidaEmContaPagarEmUtc = null;
    }

    /// <summary>Cancela o planejamento; com conta a pagar gerada, exige que ela já esteja cancelada.</summary>
    public void CancelarPlanejamento(bool contaGeradaCancelada = false)
    {
        GarantirSemContaAtiva(contaGeradaCancelada);
        Status = StatusPlanejamentoCompra.Cancelada;
        ContaPagarGeradaId = null;
        ConvertidaEmContaPagarEmUtc = null;
    }

    private void GarantirSemContaAtiva(bool contaGeradaCancelada)
    {
        if (ContaPagarGeradaId.HasValue && !contaGeradaCancelada)
        {
            throw new InvalidOperationException("A compra planejada já gerou uma conta a pagar; cancele a conta antes de alterar o planejamento.");
        }
    }

    private static string? NormalizarOpcional(string? valor)
    {
        return string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();
    }
}
