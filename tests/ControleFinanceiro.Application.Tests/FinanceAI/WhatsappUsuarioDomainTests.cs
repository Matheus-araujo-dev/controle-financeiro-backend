using ControleFinanceiro.Domain.FinanceAI;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.FinanceAI;

public sealed class WhatsappUsuarioDomainTests
{
    private static readonly Guid FamiliaId = Guid.NewGuid();
    private static readonly Guid UsuarioId = Guid.NewGuid();

    [Theory]
    [InlineData("+55 31 99999-8888", "5531999998888")]
    [InlineData("55 (31) 9 9999-8888", "5531999998888")]
    [InlineData("5531999998888", "5531999998888")]
    [InlineData("31999998888", "31999998888")]
    public void NormalizarTelefone_DeveRemoverCaracteresNaoNumericos(string entrada, string esperado)
    {
        WhatsappUsuario.NormalizarTelefone(entrada).Should().Be(esperado);
    }

    [Fact]
    public void Criar_DeveIniciarInativo()
    {
        var wup = WhatsappUsuario.Criar(FamiliaId, UsuarioId, "5531999998888");

        wup.Ativo.Should().BeFalse();
        wup.VerificadoEm.Should().BeNull();
        wup.Telefone.Should().Be("5531999998888");
        wup.FamiliaId.Should().Be(FamiliaId);
        wup.UsuarioId.Should().Be(UsuarioId);
    }

    [Fact]
    public void Verificar_DeveAtivarERegistrarTimestamp()
    {
        var wup = WhatsappUsuario.Criar(FamiliaId, UsuarioId, "5531999998888");
        var agora = DateTimeOffset.UtcNow;

        wup.Verificar(agora);

        wup.Ativo.Should().BeTrue();
        wup.VerificadoEm.Should().Be(agora);
    }

    // ── SEG-04: informar o número não ativa o vínculo ───────────────────────

    private static readonly DateTimeOffset Agora = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IniciarVerificacao_DeveNormalizarEFicarInativoAteConfirmar()
    {
        var wup = WhatsappUsuario.Criar(FamiliaId, UsuarioId, "5531000000000");

        wup.IniciarVerificacao("+55 31 88888-7777", "123456", Agora);

        wup.Telefone.Should().Be("5531888887777");
        wup.Ativo.Should().BeFalse();
        wup.VerificadoEm.Should().BeNull();
        wup.VerificacaoPendente.Should().BeTrue();
        wup.CodigoVerificacaoHash.Should().NotBeNull().And.NotContain("123456");
        wup.CodigoExpiraEm.Should().Be(Agora.Add(WhatsappUsuario.ValidadeCodigo));
    }

    [Fact]
    public void IniciarVerificacao_EmVinculoAtivo_DeveDesativarAteONovoNumeroSerConfirmado()
    {
        var wup = WhatsappUsuario.Criar(FamiliaId, UsuarioId, "5531000000000");
        wup.Verificar(Agora);

        wup.IniciarVerificacao("5531888887777", "123456", Agora);

        wup.Ativo.Should().BeFalse();
        wup.VerificadoEm.Should().BeNull();
    }

    [Fact]
    public void ConfirmarCodigo_Correto_DeveAtivarEDescartarOCodigo()
    {
        var wup = WhatsappUsuario.Criar(FamiliaId, UsuarioId, "5531999998888");
        wup.IniciarVerificacao("5531999998888", "123456", Agora);

        var resultado = wup.ConfirmarCodigo(" 123456 ", Agora.AddMinutes(5));

        resultado.Should().Be(ResultadoConfirmacaoWhatsapp.Confirmado);
        wup.Ativo.Should().BeTrue();
        wup.VerificadoEm.Should().Be(Agora.AddMinutes(5));
        wup.CodigoVerificacaoHash.Should().BeNull();
        wup.ConfirmarCodigo("123456", Agora.AddMinutes(6))
            .Should().Be(ResultadoConfirmacaoWhatsapp.SemVerificacaoPendente, "o código é de uso único");
    }

    [Fact]
    public void ConfirmarCodigo_Incorreto_DeveContarTentativaEContinuarInativo()
    {
        var wup = WhatsappUsuario.Criar(FamiliaId, UsuarioId, "5531999998888");
        wup.IniciarVerificacao("5531999998888", "123456", Agora);

        var resultado = wup.ConfirmarCodigo("654321", Agora);

        resultado.Should().Be(ResultadoConfirmacaoWhatsapp.CodigoIncorreto);
        wup.Ativo.Should().BeFalse();
        wup.TentativasCodigo.Should().Be(1);
    }

    [Fact]
    public void ConfirmarCodigo_Expirado_NaoAtiva()
    {
        var wup = WhatsappUsuario.Criar(FamiliaId, UsuarioId, "5531999998888");
        wup.IniciarVerificacao("5531999998888", "123456", Agora);

        var resultado = wup.ConfirmarCodigo("123456", Agora.Add(WhatsappUsuario.ValidadeCodigo).AddSeconds(1));

        resultado.Should().Be(ResultadoConfirmacaoWhatsapp.CodigoExpirado);
        wup.Ativo.Should().BeFalse();
    }

    [Fact]
    public void ConfirmarCodigo_DepoisDoLimiteDeTentativas_RecusaAteOCodigoCerto()
    {
        var wup = WhatsappUsuario.Criar(FamiliaId, UsuarioId, "5531999998888");
        wup.IniciarVerificacao("5531999998888", "123456", Agora);
        for (var i = 0; i < WhatsappUsuario.MaximoTentativasCodigo; i++)
            wup.ConfirmarCodigo("000000", Agora);

        var resultado = wup.ConfirmarCodigo("123456", Agora);

        resultado.Should().Be(ResultadoConfirmacaoWhatsapp.TentativasEsgotadas);
        wup.Ativo.Should().BeFalse();
        wup.CodigoConfere("123456", Agora).Should().BeFalse();
    }

    [Fact]
    public void PodeEnviarNovoCodigo_RespeitaOIntervaloMinimo()
    {
        var wup = WhatsappUsuario.Criar(FamiliaId, UsuarioId, "5531999998888");
        wup.PodeEnviarNovoCodigo(Agora).Should().BeTrue();

        wup.IniciarVerificacao("5531999998888", "123456", Agora);

        wup.PodeEnviarNovoCodigo(Agora.AddSeconds(30)).Should().BeFalse();
        wup.PodeEnviarNovoCodigo(Agora.Add(WhatsappUsuario.IntervaloEntreCodigos)).Should().BeTrue();
    }

    [Fact]
    public void Desativar_DeveDescartarVerificacaoPendente()
    {
        var wup = WhatsappUsuario.Criar(FamiliaId, UsuarioId, "5531999998888");
        wup.IniciarVerificacao("5531999998888", "123456", Agora);

        wup.Desativar();

        wup.VerificacaoPendente.Should().BeFalse();
        wup.ConfirmarCodigo("123456", Agora).Should().Be(ResultadoConfirmacaoWhatsapp.SemVerificacaoPendente);
    }

    [Fact]
    public void Desativar_DeveSetarAtivoFalso()
    {
        var wup = WhatsappUsuario.Criar(FamiliaId, UsuarioId, "5531999998888");
        wup.Verificar(DateTimeOffset.UtcNow);

        wup.Desativar();

        wup.Ativo.Should().BeFalse();
    }
}
