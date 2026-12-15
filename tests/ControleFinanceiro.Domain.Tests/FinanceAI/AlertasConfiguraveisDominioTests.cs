using ControleFinanceiro.Domain.FinanceAI;
using FluentAssertions;
using Xunit;

namespace ControleFinanceiro.Domain.Tests.FinanceAI;

public class AlertasConfiguraveisDominioTests
{
    private static readonly Guid FamiliaId = Guid.NewGuid();
    private static readonly Guid UsuarioId = Guid.NewGuid();

    [Fact]
    public void CriarPadrao_UsaHorariosSeteEDezoitoEFusoDeSaoPaulo()
    {
        var cfg = ConfiguracaoNotificacao.CriarPadrao(FamiliaId, UsuarioId);

        cfg.Horarios.Should().Equal(new TimeOnly(7, 0), new TimeOnly(18, 0));
        cfg.FusoHorario.Should().Be("America/Sao_Paulo");
    }

    [Fact]
    public void DefinirAgenda_NormalizaHorariosEAceitaFusoValido()
    {
        var cfg = ConfiguracaoNotificacao.CriarPadrao(FamiliaId, UsuarioId);

        cfg.DefinirAgenda(["18:30", "06:00", "18:30"], "UTC", " eu@exemplo.com ");

        cfg.HorariosEnvio.Should().Be("06:00,18:30");
        cfg.FusoHorario.Should().Be("UTC");
        cfg.EmailDestinatario.Should().Be("eu@exemplo.com");
    }

    [Theory]
    [InlineData("7h")]
    [InlineData("25:00")]
    [InlineData("")]
    public void DefinirAgenda_HorarioInvalido_Lanca(string horario)
    {
        var cfg = ConfiguracaoNotificacao.CriarPadrao(FamiliaId, UsuarioId);

        var acao = () => cfg.DefinirAgenda([horario], null, null);

        acao.Should().Throw<ArgumentException>().WithMessage("*Horário inválido*");
    }

    [Fact]
    public void DefinirAgenda_SemHorarios_OuFusoDesconhecido_Lanca()
    {
        var cfg = ConfiguracaoNotificacao.CriarPadrao(FamiliaId, UsuarioId);

        ((Action)(() => cfg.DefinirAgenda([], null, null))).Should().Throw<ArgumentException>();
        ((Action)(() => cfg.DefinirAgenda(["07:00"], "Marte/Olympus", null))).Should().Throw<ArgumentException>();
        ((Action)(() => cfg.DefinirAgenda(Enumerable.Range(0, 9).Select(h => $"{h:00}:00"), null, null)))
            .Should().Throw<ArgumentException>();
    }

    [Fact]
    public void PreferenciaAlerta_NormalizaAntecedencias_EIgnoraEmTipoSemAntecedencia()
    {
        var pref = PreferenciaAlerta.Criar(FamiliaId, UsuarioId,
            new PreferenciaAlertaValor("contapagarvencendo", true, true, false, true, [3, 0, 1, 0]));
        pref.Tipo.Should().Be(TipoAlerta.ContaPagarVencendo);
        pref.Antecedencias.Should().Equal(0, 1, 3);

        var limite = PreferenciaAlerta.Criar(FamiliaId, UsuarioId,
            new PreferenciaAlertaValor(TipoAlerta.LimiteCategoria, true, false, false, true, [5]));
        limite.Antecedencias.Should().BeEmpty();
        limite.ParaValor().Tela.Should().BeTrue();
    }

    [Fact]
    public void PreferenciaAlerta_ValoresInvalidos_Lanca()
    {
        ((Action)(() => PreferenciaAlerta.FormatarAntecedencias([61]))).Should().Throw<ArgumentException>();
        ((Action)(() => PreferenciaAlerta.FormatarAntecedencias([-1]))).Should().Throw<ArgumentException>();
        ((Action)(() => PreferenciaAlerta.FormatarAntecedencias(Enumerable.Range(0, 11)))).Should().Throw<ArgumentException>();
        ((Action)(() => PreferenciaAlerta.Criar(FamiliaId, UsuarioId,
            new PreferenciaAlertaValor("Inexistente", true, false, false, true, [])))).Should().Throw<ArgumentException>();
        PreferenciaAlerta.ParseAntecedencias("1, x, 0,1").Should().Equal(0, 1);
        PreferenciaAlerta.ParseAntecedencias(null).Should().BeEmpty();
    }

    [Fact]
    public void Derivar_SemConfiguracaoAntiga_TodosAtivosSoNaTela()
    {
        var prefs = PreferenciasAlertaPadrao.Derivar(null);

        prefs.Select(p => p.Tipo).Should().Equal(TipoAlerta.Todos.Select(t => t.Codigo));
        prefs.Should().OnlyContain(p => p.Ativo && p.Tela && !p.Push && !p.Email);
        prefs.Single(p => p.Tipo == TipoAlerta.ContaPagarVencendo).AntecedenciasDias.Should().Equal(0, 1);
    }

    [Fact]
    public void Derivar_ConfiguracaoAntiga_PreservaCanaisEAntecedenciasDeVencimentoELimite()
    {
        var cfg = ConfiguracaoNotificacao.CriarPadrao(FamiliaId, UsuarioId);
        cfg.Atualizar(true, "a@b.com", true, 3, true, true, true, 1, false);

        var prefs = PreferenciasAlertaPadrao.Derivar(cfg);

        var vencimento = prefs.Single(p => p.Tipo == TipoAlerta.ContaPagarVencendo);
        vencimento.Email.Should().BeTrue();
        vencimento.Push.Should().BeTrue();
        vencimento.AntecedenciasDias.Should().Equal(1, 3);

        var limite = prefs.Single(p => p.Tipo == TipoAlerta.LimiteCategoria);
        limite.Email.Should().BeTrue();
        limite.Push.Should().BeFalse();

        // Tipos novos não ganham push/e-mail sem o usuário pedir.
        prefs.Where(p => p.Tipo is not TipoAlerta.ContaPagarVencendo and not TipoAlerta.LimiteCategoria)
            .Should().OnlyContain(p => !p.Push && !p.Email);
    }

    [Fact]
    public void Derivar_CanalDesligadoNoLegado_NaoEnvia()
    {
        var cfg = ConfiguracaoNotificacao.CriarPadrao(FamiliaId, UsuarioId);
        cfg.Atualizar(false, "a@b.com", true, 3, true, true, false, 2, true);

        var prefs = PreferenciasAlertaPadrao.Derivar(cfg);

        var vencimento = prefs.Single(p => p.Tipo == TipoAlerta.ContaPagarVencendo);
        vencimento.Email.Should().BeFalse();
        vencimento.Push.Should().BeFalse();
        vencimento.AntecedenciasDias.Should().Equal(0, 1);
        prefs.Single(p => p.Tipo == TipoAlerta.LimiteCategoria).Push.Should().BeTrue();
    }

    [Fact]
    public void Completar_MantemSalvasEPreencheFaltantes()
    {
        var salva = new PreferenciaAlertaValor(TipoAlerta.FaturaVencendo, false, false, false, false, [2]);

        var prefs = PreferenciasAlertaPadrao.Completar([salva], null);

        prefs.Should().HaveCount(TipoAlerta.Todos.Count);
        prefs.Single(p => p.Tipo == TipoAlerta.FaturaVencendo).Should().Be(salva);
        TipoAlerta.Obter("faturafechando")!.Codigo.Should().Be(TipoAlerta.FaturaFechando);
        TipoAlerta.Obter(null).Should().BeNull();
    }
}
