using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;

namespace ControleFinanceiro.Domain.Tests.Identidade;

/// <summary>ARQ-13: invariantes de membros na própria família; revogações idempotentes.</summary>
public sealed class FamiliaInvariantesTests
{
    private static readonly DateTime UtcNow = new(2026, 5, 10, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void AlterarPapelMembro_UltimoAdministrador_NaoPodeDeixarDeSerAdmin()
    {
        var familia = Familia.Criar("Silva");
        var admin = familia.AdicionarMembro(Guid.NewGuid(), PapelFamilia.Administrador);
        familia.AdicionarMembro(Guid.NewGuid(), PapelFamilia.Membro);

        var act = () => familia.AlterarPapelMembro(admin.Id, PapelFamilia.Membro);

        act.Should().Throw<InvalidOperationException>().WithMessage("*ao menos um administrador*");
        admin.Papel.Should().Be(PapelFamilia.Administrador);
    }

    [Fact]
    public void AlterarPapelMembro_ComOutroAdministrador_Permite()
    {
        var familia = Familia.Criar("Silva");
        var admin = familia.AdicionarMembro(Guid.NewGuid(), PapelFamilia.Administrador);
        familia.AdicionarMembro(Guid.NewGuid(), PapelFamilia.Administrador);

        familia.AlterarPapelMembro(admin.Id, PapelFamilia.Visualizador);

        admin.Papel.Should().Be(PapelFamilia.Visualizador);
    }

    [Fact]
    public void RemoverMembro_UltimoAdministrador_Falha()
    {
        var familia = Familia.Criar("Silva");
        var admin = familia.AdicionarMembro(Guid.NewGuid(), PapelFamilia.Administrador);
        familia.AdicionarMembro(Guid.NewGuid(), PapelFamilia.Membro);

        var act = () => familia.RemoverMembro(admin.Id);

        act.Should().Throw<InvalidOperationException>();
        familia.Membros.Should().HaveCount(2);
    }

    [Fact]
    public void RemoverMembro_MembroComum_RemoveDaColecao()
    {
        var familia = Familia.Criar("Silva");
        familia.AdicionarMembro(Guid.NewGuid(), PapelFamilia.Administrador);
        var membro = familia.AdicionarMembro(Guid.NewGuid(), PapelFamilia.Membro);

        var removido = familia.RemoverMembro(membro.Id);

        removido.Should().BeSameAs(membro);
        familia.Membros.Should().ContainSingle().Which.Papel.Should().Be(PapelFamilia.Administrador);
    }

    [Fact]
    public void AlterarPapelMembro_MembroDeOutraFamilia_Falha()
    {
        var familia = Familia.Criar("Silva");
        familia.AdicionarMembro(Guid.NewGuid(), PapelFamilia.Administrador);

        var act = () => familia.AlterarPapelMembro(Guid.NewGuid(), PapelFamilia.Membro);

        act.Should().Throw<InvalidOperationException>().WithMessage("*não encontrado*");
    }

    [Fact]
    public void RefreshToken_RevogarDuasVezes_PreservaPrimeiraRevogacao()
    {
        var token = RefreshToken.Criar(Guid.NewGuid(), "hash", UtcNow.AddDays(30));

        token.Revogar(UtcNow, "novo-hash");
        token.Revogar(UtcNow.AddHours(1));

        token.RevogadoEmUtc.Should().Be(UtcNow);
        token.SubstituidoPorTokenHash.Should().Be("novo-hash");
    }

    [Fact]
    public void Convite_MarcarExpirado_SoAfetaPendente()
    {
        var convite = ConviteFamilia.Criar(Guid.NewGuid(), "a@b.com", PapelFamilia.Membro, "hash", UtcNow.AddDays(1));
        convite.Revogar();

        convite.MarcarExpirado();

        convite.Status.Should().Be(StatusConviteFamilia.Revogado);
    }

    [Fact]
    public void Convite_MarcarExpirado_Pendente_Expira()
    {
        var convite = ConviteFamilia.Criar(Guid.NewGuid(), "a@b.com", PapelFamilia.Membro, "hash", UtcNow.AddDays(1));

        convite.MarcarExpirado();

        convite.Status.Should().Be(StatusConviteFamilia.Expirado);
    }

    [Fact]
    public void Convite_RegenerarToken_PendenteOuExpirado_TrocaHashEReabre()
    {
        // UX-W-29: o link novo invalida o anterior (o hash antigo deixa de existir) e renova a validade.
        var convite = ConviteFamilia.Criar(Guid.NewGuid(), "a@b.com", PapelFamilia.Membro, "hash-antigo", UtcNow.AddDays(-1));
        convite.MarcarExpirado();

        convite.RegenerarToken("hash-novo", UtcNow.AddDays(7));

        convite.TokenHash.Should().Be("hash-novo");
        convite.Status.Should().Be(StatusConviteFamilia.Pendente);
        convite.EstaValido(UtcNow).Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Convite_RegenerarToken_AceitoOuRevogado_NaoPermite(bool aceito)
    {
        var convite = ConviteFamilia.Criar(Guid.NewGuid(), "a@b.com", PapelFamilia.Membro, "hash", UtcNow.AddDays(1));
        if (aceito) convite.Aceitar(Guid.NewGuid(), UtcNow);
        else convite.Revogar();

        var regenerar = () => convite.RegenerarToken("hash-novo", UtcNow.AddDays(7));

        regenerar.Should().Throw<InvalidOperationException>();
        convite.TokenHash.Should().Be("hash");
    }

    [Fact]
    public void Convite_RegenerarToken_SemHash_Recusa()
    {
        var convite = ConviteFamilia.Criar(Guid.NewGuid(), "a@b.com", PapelFamilia.Membro, "hash", UtcNow.AddDays(1));

        var regenerar = () => convite.RegenerarToken(" ", UtcNow.AddDays(7));

        regenerar.Should().Throw<ArgumentException>();
    }
}
