using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.Cadastros.Cartoes;

public sealed class Cartao : TenantEntity
{
    private Cartao()
    {
    }

    public string Nome { get; private set; } = string.Empty;

    public string Bandeira { get; private set; } = string.Empty;

    public string NumeroFinal { get; private set; } = string.Empty;

    public int DiaFechamentoFatura { get; private set; }

    public int DiaVencimentoFatura { get; private set; }

    public Guid? ContaBancariaPagamentoPadraoId { get; private set; }

    public decimal? LimiteCredito { get; private set; }

    public bool Ativo { get; private set; }

    public string? Icone { get; private set; }

    public string? Cor { get; private set; }

    public Guid? RecebedorPadraoFaturaId { get; private set; }

    public Guid? FormaPagamentoPadraoFaturaId { get; private set; }

    /// <summary>Pagador sugerido nas compras deste cartão ao importar a fatura (R2-IMP-08). Opcional.</summary>
    public Guid? PagadorPadraoId { get; private set; }

    public static Cartao Criar(
        string nome,
        string bandeira,
        string numeroFinal,
        int diaFechamentoFatura,
        int diaVencimentoFatura,
        Guid? contaBancariaPagamentoPadraoId,
        decimal? limiteCredito,
        bool ativo,
        string? icone = null,
        string? cor = null,
        Guid? recebedorPadraoFaturaId = null,
        Guid? formaPagamentoPadraoFaturaId = null,
        Guid? pagadorPadraoId = null)
    {
        var cartao = new Cartao();
        cartao.Atualizar(
            nome,
            bandeira,
            numeroFinal,
            diaFechamentoFatura,
            diaVencimentoFatura,
            contaBancariaPagamentoPadraoId,
            limiteCredito,
            ativo,
            icone,
            cor,
            recebedorPadraoFaturaId,
            formaPagamentoPadraoFaturaId,
            pagadorPadraoId);

        return cartao;
    }

    public void Atualizar(
        string nome,
        string bandeira,
        string numeroFinal,
        int diaFechamentoFatura,
        int diaVencimentoFatura,
        Guid? contaBancariaPagamentoPadraoId,
        decimal? limiteCredito,
        bool ativo,
        string? icone = null,
        string? cor = null,
        Guid? recebedorPadraoFaturaId = null,
        Guid? formaPagamentoPadraoFaturaId = null,
        Guid? pagadorPadraoId = null)
    {
        if (string.IsNullOrWhiteSpace(nome))
        {
            throw new ArgumentException("Nome é obrigatório.", nameof(nome));
        }

        if (string.IsNullOrWhiteSpace(bandeira))
        {
            throw new ArgumentException("Bandeira é obrigatória.", nameof(bandeira));
        }

        if (string.IsNullOrWhiteSpace(numeroFinal) || numeroFinal.Length != 4 || numeroFinal.Any(ch => !char.IsDigit(ch)))
        {
            throw new ArgumentException("Número final deve possuir exatamente 4 dígitos.", nameof(numeroFinal));
        }

        if (diaFechamentoFatura < 1 || diaFechamentoFatura > 31)
        {
            throw new ArgumentOutOfRangeException(nameof(diaFechamentoFatura), "Dia de fechamento deve ficar entre 1 e 31.");
        }

        if (diaVencimentoFatura < 1 || diaVencimentoFatura > 31)
        {
            throw new ArgumentOutOfRangeException(nameof(diaVencimentoFatura), "Dia de vencimento deve ficar entre 1 e 31.");
        }

        Nome = nome.Trim();
        Bandeira = bandeira.Trim();
        NumeroFinal = numeroFinal;
        DiaFechamentoFatura = diaFechamentoFatura;
        DiaVencimentoFatura = diaVencimentoFatura;
        ContaBancariaPagamentoPadraoId = contaBancariaPagamentoPadraoId;
        LimiteCredito = limiteCredito.HasValue
            ? decimal.Round(limiteCredito.Value, 2, MidpointRounding.AwayFromZero)
            : null;
        Ativo = ativo;
        Icone = string.IsNullOrWhiteSpace(icone) ? null : icone.Trim();
        Cor = string.IsNullOrWhiteSpace(cor) ? null : cor.Trim();
        RecebedorPadraoFaturaId = recebedorPadraoFaturaId == Guid.Empty ? null : recebedorPadraoFaturaId;
        FormaPagamentoPadraoFaturaId = formaPagamentoPadraoFaturaId == Guid.Empty ? null : formaPagamentoPadraoFaturaId;
        PagadorPadraoId = pagadorPadraoId == Guid.Empty ? null : pagadorPadraoId;
    }
}
