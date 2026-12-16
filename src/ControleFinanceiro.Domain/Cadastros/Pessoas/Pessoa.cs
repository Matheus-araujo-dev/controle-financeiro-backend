using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.Cadastros.Pessoas;

public enum TipoPessoa
{
    Fisica = 1,
    Juridica = 2
}

/// <summary>
/// Situação do cadastro: Cadastrada (permanente, aparece nas opções), Avulsa (criada por nome num
/// lançamento ou importação; fica fora das opções e da lista de Pessoas, mas aparece na busca) ou
/// Arquivada (equivale ao antigo "inativa").
/// </summary>
public enum StatusPessoa
{
    Cadastrada = 1,
    Avulsa = 2,
    Arquivada = 3
}

public sealed class Pessoa : TenantEntityExcluivel
{
    private readonly List<PessoaChavePix> _chavesPix = [];

    private Pessoa()
    {
    }

    public string Nome { get; private set; } = string.Empty;

    public TipoPessoa TipoPessoa { get; private set; }

    public string? CpfCnpj { get; private set; }

    public string? Email { get; private set; }

    public string? Telefone { get; private set; }

    public string? Observacao { get; private set; }

    /// <summary>Compatibilidade: verdadeiro enquanto a pessoa não está arquivada (Cadastrada ou Avulsa).</summary>
    public bool Ativo { get; private set; }

    public StatusPessoa Status { get; private set; } = StatusPessoa.Cadastrada;

    /// <summary>Quando o usuário dispensou a sugestão de promover esta avulsa (UTC).</summary>
    public DateTime? SugestaoPromocaoDispensadaEmUtc { get; private set; }

    /// <summary>Quantidade de contas da avulsa no momento em que a sugestão foi dispensada.</summary>
    public int? ContasNaDispensaSugestao { get; private set; }

    public bool EhAvulsa => Status == StatusPessoa.Avulsa;

    public bool EhPagador { get; private set; }

    public bool EhRecebedor { get; private set; }

    public Guid? ContaGerencialDespesaId { get; private set; }

    public Guid? ContaGerencialReceitaId { get; private set; }

    public IReadOnlyCollection<PessoaChavePix> ChavesPix => _chavesPix;

    public static Pessoa Criar(
        string nome,
        TipoPessoa tipoPessoa,
        string? cpfCnpj,
        string? email,
        string? telefone,
        string? observacao,
        IReadOnlyCollection<ChavePixPlano> chavesPix,
        bool ativo,
        bool ehPagador = true,
        bool ehRecebedor = true,
        Guid? contaGerencialDespesaId = null,
        Guid? contaGerencialReceitaId = null)
    {
        var pessoa = new Pessoa();
        pessoa.AtualizarDadosBasicos(nome, tipoPessoa, cpfCnpj, email, telefone, observacao, ativo, ehPagador, ehRecebedor, contaGerencialDespesaId, contaGerencialReceitaId);
        pessoa.SubstituirChavesPix(chavesPix);
        return pessoa;
    }

    /// <summary>Pessoa avulsa: criada só com o nome, a partir de um lançamento ou importação.</summary>
    public static Pessoa CriarAvulsa(string nome, TipoPessoa tipoPessoa, bool ehPagador, bool ehRecebedor, string? observacao = null)
    {
        var pessoa = Criar(nome, tipoPessoa, null, null, null, observacao, [], true, ehPagador, ehRecebedor);
        pessoa.Status = StatusPessoa.Avulsa;
        return pessoa;
    }

    /// <summary>Promove a avulsa a cadastrada (mantém id e todos os vínculos). Sem efeito se já for cadastrada.</summary>
    public void Promover()
    {
        if (Status == StatusPessoa.Arquivada)
        {
            throw new InvalidOperationException("Pessoa arquivada não pode ser promovida; reative-a.");
        }

        Status = StatusPessoa.Cadastrada;
        Ativo = true;
        SugestaoPromocaoDispensadaEmUtc = null;
        ContasNaDispensaSugestao = null;
    }

    public void DispensarSugestaoPromocao(DateTime agoraUtc, int quantidadeContas)
    {
        SugestaoPromocaoDispensadaEmUtc = agoraUtc;
        ContasNaDispensaSugestao = quantidadeContas;
    }

    /// <summary>Garante o papel (pagador/recebedor) de uma avulsa reaproveitada em outro tipo de lançamento.</summary>
    public void GarantirPapelAvulsa(bool ehPagador, bool ehRecebedor)
    {
        if (Status != StatusPessoa.Avulsa)
        {
            return;
        }

        EhPagador |= ehPagador;
        EhRecebedor |= ehRecebedor;
    }

    /// <summary>
    /// Junção de cadastro duplicado: o destino passa a ter também os papéis (pagador/recebedor) da
    /// pessoa absorvida, para as contas movidas continuarem válidas. Nunca remove papel.
    /// </summary>
    public void AssumirPapeis(bool ehPagador, bool ehRecebedor)
    {
        EhPagador |= ehPagador;
        EhRecebedor |= ehRecebedor;
    }

    /// <summary>
    /// Nome normalizado para casar avulsas: sem diferença de maiúsculas, acentos e espaços repetidos.
    /// </summary>
    public static string NormalizarNome(string? nome)
    {
        if (string.IsNullOrWhiteSpace(nome))
        {
            return string.Empty;
        }

        var decomposto = nome.Trim().ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(decomposto.Length);
        var espaco = false;
        foreach (var c in decomposto)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                espaco = true;
                continue;
            }

            if (espaco && sb.Length > 0)
            {
                sb.Append(' ');
            }

            espaco = false;
            sb.Append(c);
        }

        return sb.ToString().Normalize(System.Text.NormalizationForm.FormC);
    }

    public void Atualizar(
        string nome,
        TipoPessoa tipoPessoa,
        string? cpfCnpj,
        string? email,
        string? telefone,
        string? observacao,
        IReadOnlyCollection<ChavePixPlano> chavesPix,
        bool ativo,
        bool ehPagador,
        bool ehRecebedor,
        Guid? contaGerencialDespesaId = null,
        Guid? contaGerencialReceitaId = null)
    {
        AtualizarDadosBasicos(nome, tipoPessoa, cpfCnpj, email, telefone, observacao, ativo, ehPagador, ehRecebedor, contaGerencialDespesaId, contaGerencialReceitaId);
        SubstituirChavesPix(chavesPix);
    }

    public void AtualizarDadosBasicos(
        string nome,
        TipoPessoa tipoPessoa,
        string? cpfCnpj,
        string? email,
        string? telefone,
        string? observacao,
        bool ativo,
        bool ehPagador = true,
        bool ehRecebedor = true,
        Guid? contaGerencialDespesaId = null,
        Guid? contaGerencialReceitaId = null)
    {
        Nome = NormalizarObrigatorio(nome, nameof(nome), 200);
        TipoPessoa = tipoPessoa;
        CpfCnpj = NormalizarDocumento(cpfCnpj);
        Email = NormalizarOpcional(email, 200);
        Telefone = NormalizarOpcional(telefone, 50);
        Observacao = NormalizarOpcional(observacao, 1000);
        DefinirAtivo(ativo);
        EhPagador = ehPagador;
        EhRecebedor = ehRecebedor;
        ContaGerencialDespesaId = contaGerencialDespesaId;
        ContaGerencialReceitaId = contaGerencialReceitaId;
    }

    public void Ativar()
    {
        DefinirAtivo(true);
    }

    /// <summary>Arquiva a pessoa (antigo "inativar").</summary>
    public void Inativar()
    {
        DefinirAtivo(false);
    }

    private void DefinirAtivo(bool ativo)
    {
        Ativo = ativo;
        if (!ativo)
        {
            Status = StatusPessoa.Arquivada;
        }
        else if (Status == StatusPessoa.Arquivada)
        {
            Status = StatusPessoa.Cadastrada;
        }
    }

    private static string NormalizarObrigatorio(string? valor, string parametro, int maximo)
    {
        if (string.IsNullOrWhiteSpace(valor))
        {
            throw new ArgumentException("O valor informado é obrigatório.", parametro);
        }

        var normalizado = valor.Trim();

        if (normalizado.Length > maximo)
        {
            throw new ArgumentException($"O valor informado excede o limite de {maximo} caracteres.", parametro);
        }

        return normalizado;
    }

    private static string? NormalizarOpcional(string? valor, int maximo)
    {
        if (string.IsNullOrWhiteSpace(valor))
        {
            return null;
        }

        var normalizado = valor.Trim();

        if (normalizado.Length > maximo)
        {
            throw new ArgumentException($"O valor informado excede o limite de {maximo} caracteres.");
        }

        return normalizado;
    }

    private static string? NormalizarDocumento(string? cpfCnpj)
    {
        if (string.IsNullOrWhiteSpace(cpfCnpj))
        {
            return null;
        }

        var digitos = new string(cpfCnpj.Where(char.IsDigit).ToArray());
        return string.IsNullOrWhiteSpace(digitos) ? null : digitos;
    }

    /// <summary>
    /// Chave Pix padrão: a marcada como padrão ou, sem marcação, a única chave cadastrada.
    /// Com várias chaves e nenhuma marcada, não há padrão.
    /// </summary>
    public PessoaChavePix? ChavePixPadrao =>
        _chavesPix.FirstOrDefault(x => x.Padrao) ?? (_chavesPix.Count == 1 ? _chavesPix[0] : null);

    public const string MensagemChavePadraoObrigatoria =
        "Com mais de uma chave Pix, marque qual é a padrão. A chave padrão é a que aparece para copiar nas contas a pagar dessa pessoa.";

    public void SubstituirChavesPix(IReadOnlyCollection<ChavePixPlano> chavesPix)
    {
        var itens = (chavesPix ?? []).ToArray();
        var duplicada = itens
            .GroupBy(item => new { item.Tipo, item.Chave })
            .FirstOrDefault(group => group.Count() > 1);

        if (duplicada is not null)
        {
            throw new ArgumentException("Chave Pix duplicada para a mesma pessoa.", nameof(chavesPix));
        }

        if (itens.Count(item => item.Padrao) > 1)
        {
            throw new ArgumentException("Só uma chave Pix pode ser a padrão.", nameof(chavesPix));
        }

        if (itens.Length == 1 && !itens[0].Padrao)
        {
            // Com uma única chave, ela é a padrão automaticamente.
            itens[0] = itens[0] with { Padrao = true };
        }
        else if (itens.Length > 1 && !itens.Any(item => item.Padrao))
        {
            throw new ArgumentException(MensagemChavePadraoObrigatoria, nameof(chavesPix));
        }

        var quantidadeComum = Math.Min(_chavesPix.Count, itens.Length);

        for (var indice = 0; indice < quantidadeComum; indice++)
        {
            _chavesPix[indice].Atualizar(itens[indice]);
        }

        if (_chavesPix.Count > itens.Length)
        {
            _chavesPix.RemoveRange(itens.Length, _chavesPix.Count - itens.Length);
        }

        if (itens.Length > quantidadeComum)
        {
            _chavesPix.AddRange(itens
                .Skip(quantidadeComum)
                .Select(item => PessoaChavePix.Criar(Id, item)));
        }
    }
}
