using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.Cadastros.ContasBancarias;

public sealed class ContaBancaria : TenantEntity
{
    private ContaBancaria()
    {
    }

    public string Nome { get; private set; } = string.Empty;

    public string Banco { get; private set; } = string.Empty;

    public string? Agencia { get; private set; }

    public string? NumeroConta { get; private set; }

    public string? TipoConta { get; private set; }

    public decimal SaldoInicial { get; private set; }

    public DateOnly DataSaldoInicial { get; private set; }

    public decimal? LimiteCartoesCompartilhado { get; private set; }

    public bool Ativo { get; private set; }

    public string? Icone { get; private set; }

    public string? Cor { get; private set; }

    /// <summary>Pessoa responsável pela conta (opcional). Usada como responsável das pernas de transferência.</summary>
    public Guid? ResponsavelPessoaId { get; private set; }

    public void DefinirResponsavel(Guid? responsavelPessoaId)
    {
        ResponsavelPessoaId = responsavelPessoaId == Guid.Empty ? null : responsavelPessoaId;
    }

    public static ContaBancaria Criar(
        string nome,
        string banco,
        string? agencia,
        string? numeroConta,
        string? tipoConta,
        decimal saldoInicial,
        DateOnly dataSaldoInicial,
        decimal? limiteCartoesCompartilhado,
        bool ativo,
        string? icone = null,
        string? cor = null)
    {
        var conta = new ContaBancaria();
        conta.Atualizar(nome, banco, agencia, numeroConta, tipoConta, saldoInicial, dataSaldoInicial, limiteCartoesCompartilhado, ativo, icone, cor);
        return conta;
    }

    public void Atualizar(
        string nome,
        string banco,
        string? agencia,
        string? numeroConta,
        string? tipoConta,
        decimal saldoInicial,
        DateOnly dataSaldoInicial,
        decimal? limiteCartoesCompartilhado,
        bool ativo,
        string? icone = null,
        string? cor = null)
    {
        if (string.IsNullOrWhiteSpace(nome))
        {
            throw new ArgumentException("Nome é obrigatório.", nameof(nome));
        }

        if (string.IsNullOrWhiteSpace(banco))
        {
            throw new ArgumentException("Banco é obrigatório.", nameof(banco));
        }

        if (limiteCartoesCompartilhado.HasValue && limiteCartoesCompartilhado.Value < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limiteCartoesCompartilhado), "Limite compartilhado não pode ser negativo.");
        }

        Nome = nome.Trim();
        Banco = banco.Trim();
        Agencia = NormalizarOpcional(agencia);
        NumeroConta = NormalizarOpcional(numeroConta);
        TipoConta = NormalizarOpcional(tipoConta);
        SaldoInicial = decimal.Round(saldoInicial, 2, MidpointRounding.AwayFromZero);
        DataSaldoInicial = dataSaldoInicial;
        LimiteCartoesCompartilhado = limiteCartoesCompartilhado.HasValue
            ? decimal.Round(limiteCartoesCompartilhado.Value, 2, MidpointRounding.AwayFromZero)
            : null;
        Ativo = ativo;
        Icone = string.IsNullOrWhiteSpace(icone) ? null : icone.Trim();
        Cor = string.IsNullOrWhiteSpace(cor) ? null : cor.Trim();
    }

    private static string? NormalizarOpcional(string? valor)
    {
        return string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();
    }
}
