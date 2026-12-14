using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.Identidade;

public sealed class Familia : AuditableEntity
{
    private readonly List<MembroFamilia> _membros = [];

    private Familia()
    {
    }

    public string Nome { get; private set; } = string.Empty;

    public bool Ativa { get; private set; }

    /// <summary>Quando a família foi desativada; a partir daí ela aguarda o expurgo dos dados.</summary>
    public DateTime? DesativadaEmUtc { get; private set; }

    /// <summary>Padrão do horizonte de recorrência (meses à frente).</summary>
    public const int HorizonteRecorrenciaMesesPadrao = 6;

    /// <summary>Menor horizonte de recorrência aceito, em meses.</summary>
    public const int HorizonteRecorrenciaMesesMinimo = 1;

    /// <summary>Maior horizonte de recorrência aceito, em meses.</summary>
    public const int HorizonteRecorrenciaMesesMaximo = 24;

    /// <summary>Quantos meses à frente as ocorrências de recorrência são geradas (1 a 24).</summary>
    public int HorizonteRecorrenciaMeses { get; private set; } = HorizonteRecorrenciaMesesPadrao;

    /// <summary>
    /// "Gerar todas": as ocorrências são geradas até a data fim da regra, limitadas ao teto fixo da
    /// aplicação (regra sem data fim vai até o teto). Quando ligado, o número de meses é ignorado.
    /// </summary>
    public bool GerarTodasOcorrenciasRecorrencia { get; private set; }

    public IReadOnlyCollection<MembroFamilia> Membros => _membros.AsReadOnly();

    public static Familia Criar(string nome)
    {
        var familia = new Familia { Ativa = true };
        familia.Renomear(nome);
        return familia;
    }

    public void Renomear(string nome)
    {
        if (string.IsNullOrWhiteSpace(nome))
        {
            throw new ArgumentException("Nome da família é obrigatório.", nameof(nome));
        }

        Nome = nome.Trim();
    }

    public void ConfigurarHorizonteRecorrencia(int meses, bool gerarTodas)
    {
        if (meses is < HorizonteRecorrenciaMesesMinimo or > HorizonteRecorrenciaMesesMaximo)
        {
            throw new ArgumentOutOfRangeException(
                nameof(meses),
                $"O horizonte de recorrência deve ficar entre {HorizonteRecorrenciaMesesMinimo} e {HorizonteRecorrenciaMesesMaximo} meses.");
        }

        HorizonteRecorrenciaMeses = meses;
        GerarTodasOcorrenciasRecorrencia = gerarTodas;
    }

    /// <summary>
    /// Desativa a família que ficou sem membros (ex.: o único membro pediu o esquecimento) ou que
    /// o administrador excluiu. Família desativada não entra em login, jobs nem integrações e tem
    /// os dados expurgados.
    /// </summary>
    public void Desativar(DateTime utcNow)
    {
        if (!Ativa)
        {
            return;
        }

        Ativa = false;
        DesativadaEmUtc = utcNow;
    }

    public MembroFamilia AdicionarMembro(Guid usuarioId, PapelFamilia papel)
    {
        if (_membros.Any(membro => membro.UsuarioId == usuarioId))
        {
            throw new InvalidOperationException("Usuário já é membro desta família.");
        }

        var membro = MembroFamilia.Criar(Id, usuarioId, papel);
        _membros.Add(membro);
        return membro;
    }

    /// <summary>Muda o papel de um membro sem deixar a família sem administrador (ARQ-13).</summary>
    public MembroFamilia AlterarPapelMembro(Guid membroId, PapelFamilia papel)
    {
        var membro = ObterMembro(membroId);
        GarantirOutroAdministrador(membro, papel);
        membro.AlterarPapel(papel);
        return membro;
    }

    /// <summary>Remove um membro sem deixar a família sem administrador (ARQ-13).</summary>
    public MembroFamilia RemoverMembro(Guid membroId)
    {
        var membro = ObterMembro(membroId);
        GarantirOutroAdministrador(membro, novoPapel: null);
        _membros.Remove(membro);
        return membro;
    }

    private MembroFamilia ObterMembro(Guid membroId) =>
        _membros.SingleOrDefault(m => m.Id == membroId)
            ?? throw new InvalidOperationException("Membro não encontrado nesta família.");

    private void GarantirOutroAdministrador(MembroFamilia membro, PapelFamilia? novoPapel)
    {
        var deixaDeSerAdministrador = membro.Papel == PapelFamilia.Administrador
            && novoPapel != PapelFamilia.Administrador;

        if (deixaDeSerAdministrador
            && !_membros.Any(m => m.Id != membro.Id && m.Papel == PapelFamilia.Administrador))
        {
            throw new InvalidOperationException("A família precisa de ao menos um administrador.");
        }
    }
}
