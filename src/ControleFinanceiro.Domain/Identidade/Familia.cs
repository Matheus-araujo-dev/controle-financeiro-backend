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

    /// <summary>
    /// Desativa a família que ficou sem membros (ex.: o único membro pediu o esquecimento).
    /// </summary>
    public void Desativar() => Ativa = false;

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
