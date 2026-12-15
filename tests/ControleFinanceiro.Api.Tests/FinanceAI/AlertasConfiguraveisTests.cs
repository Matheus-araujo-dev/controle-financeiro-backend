using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.FinanceAI.Agente;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Alertas;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Application.Notificacoes;
using ControleFinanceiro.Contracts.Alertas;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

public sealed class AlertasConfiguraveisTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private sealed class FakeEmail : IEmailAlertaService
    {
        public List<(string Destinatario, string Assunto, string Html)> Enviados { get; } = [];

        public Task<bool> EnviarAsync(string destinatario, string assunto, string htmlBody, CancellationToken ct)
        {
            Enviados.Add((destinatario, assunto, htmlBody));
            return Task.FromResult(true);
        }
    }

    private sealed class FakePush : IPushAlertaService
    {
        public string GetVapidPublicKey() => "k";

        public Task<ResultadoEnvioPush> EnviarAsync(PushSubscription subscription, string titulo, string corpo, CancellationToken ct) =>
            Task.FromResult(ResultadoEnvioPush.Enviado);
    }

    private sealed class RelogioFixo(DateTime utc) : IClock
    {
        public DateTime UtcNow { get; set; } = utc;
    }

    private static async Task CriarContaPagarAsync(HttpClient client, FinancialFixtureSeed.FixtureIds f, DateOnly vencimento, string descricao)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = vencimento.AddDays(-30).ToString("yyyy-MM-dd"),
            recebedorId = f.RecebedorId,
            dataVencimento = vencimento.ToString("yyyy-MM-dd"),
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = 120m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao,
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 120m } }
        });
        resp.EnsureSuccessStatusCode();
    }

    private static object Tipo(string tipo, bool ativo = true, bool push = false, bool email = false, bool tela = true, int[]? dias = null) =>
        new { tipo, ativo, push, email, tela, antecedenciasDias = dias };

    [Fact]
    public async Task Preferencias_SemConfiguracao_DevolvePadroes()
    {
        await Factory.ResetDatabaseAsync();
        using var client = Factory.CreateClient();

        var prefs = await client.GetFromJsonAsync<PreferenciasAlertaResponse>("/api/v1/alertas/preferencias");

        prefs!.Personalizado.Should().BeFalse();
        prefs.HorariosEnvio.Should().Equal("07:00", "18:00");
        prefs.FusoHorario.Should().Be("America/Sao_Paulo");
        prefs.Tipos.Select(t => t.Tipo).Should().Equal(TipoAlerta.Todos.Select(t => t.Codigo));
        prefs.Tipos.Should().OnlyContain(t => t.Ativo && t.Tela && !t.Push && !t.Email);
    }

    [Fact]
    public async Task Preferencias_ConfiguracaoAntiga_EMigradaParaONovoModelo()
    {
        await Factory.ResetDatabaseAsync();
        using var client = Factory.CreateClient();
        (await client.PutAsJsonAsync("/api/v1/alertas/configuracao", new
        {
            emailAtivo = true, emailDestinatario = "eu@exemplo.com", emailVencimento = true, emailDiasAntecedencia = 5,
            emailLimiteCategoria = true, pushAtivo = false, pushVencimento = true, pushDiasAntecedencia = 1, pushLimiteCategoria = false
        })).EnsureSuccessStatusCode();

        var prefs = await client.GetFromJsonAsync<PreferenciasAlertaResponse>("/api/v1/alertas/preferencias");

        prefs!.EmailDestinatario.Should().Be("eu@exemplo.com");
        var vencimento = prefs.Tipos.Single(t => t.Tipo == TipoAlerta.ContaPagarVencendo);
        vencimento.Email.Should().BeTrue();
        vencimento.Push.Should().BeFalse();
        vencimento.AntecedenciasDias.Should().Equal(5);
        prefs.Tipos.Single(t => t.Tipo == TipoAlerta.LimiteCategoria).Email.Should().BeTrue();
    }

    [Fact]
    public async Task SalvarPreferencias_Invalidas_DevolveErrosPorCampo()
    {
        await Factory.ResetDatabaseAsync();
        using var client = Factory.CreateClient();

        var resp = await client.PutAsJsonAsync("/api/v1/alertas/preferencias", new
        {
            emailDestinatario = (string?)null,
            horariosEnvio = new[] { "7h" },
            fusoHorario = "Marte/Base",
            tipos = new[]
            {
                Tipo(TipoAlerta.ContaPagarVencendo, email: true, dias: [99]),
                Tipo(TipoAlerta.FaturaVencendo, push: false, email: false, tela: false),
                Tipo("Inexistente")
            }
        });

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var corpo = await resp.Content.ReadAsStringAsync();
        corpo.Should().Contain("horariosEnvio").And.Contain("fusoHorario").And.Contain("emailDestinatario")
            .And.Contain("tipos[0].antecedenciasDias").And.Contain("tipos[1].canais").And.Contain("tipos[2].tipo");
    }

    [Fact]
    public async Task SalvarPreferencias_PersisteEDevolve()
    {
        await Factory.ResetDatabaseAsync();
        using var client = Factory.CreateClient();

        var resp = await client.PutAsJsonAsync("/api/v1/alertas/preferencias", new
        {
            emailDestinatario = "eu@exemplo.com",
            horariosEnvio = new[] { "20:00", "06:30" },
            fusoHorario = "America/Manaus",
            tipos = new[] { Tipo(TipoAlerta.FaturaVencendo, push: true, email: true, tela: false, dias: [3]) }
        });
        resp.EnsureSuccessStatusCode();

        var prefs = await client.GetFromJsonAsync<PreferenciasAlertaResponse>("/api/v1/alertas/preferencias");
        prefs!.Personalizado.Should().BeTrue();
        prefs.HorariosEnvio.Should().Equal("06:30", "20:00");
        prefs.FusoHorario.Should().Be("America/Manaus");
        var fatura = prefs.Tipos.Single(t => t.Tipo == TipoAlerta.FaturaVencendo);
        fatura.Push.Should().BeTrue();
        fatura.Tela.Should().BeFalse();
        fatura.AntecedenciasDias.Should().Equal(3);
        // Tipos não enviados mantêm o padrão.
        prefs.Tipos.Single(t => t.Tipo == TipoAlerta.ContaPagarVencendo).AntecedenciasDias.Should().Equal(0, 1);
    }

    [Fact]
    public async Task AlertasAtivos_MostraVencendoHoje_DispensarRemove_TelaDesligadaOculta()
    {
        await Factory.ResetDatabaseAsync();
        using var client = Factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        await CriarContaPagarAsync(client, f, DatasNegocio.Hoje, "Luz de hoje");
        await CriarContaPagarAsync(client, f, DatasNegocio.Hoje.AddDays(-3), "Água atrasada");

        var ativos = await client.GetFromJsonAsync<List<AlertaAtivoResponse>>("/api/v1/alertas/ativos");
        var luz = ativos!.Single(a => a.Tipo == TipoAlerta.ContaPagarVencendo);
        luz.Mensagem.Should().Contain("Luz de hoje");
        luz.Titulo.Should().Contain("hoje");
        ativos.Should().Contain(a => a.Tipo == TipoAlerta.ContasVencidas && a.Mensagem.Contains("Água atrasada"));

        (await client.PostAsJsonAsync("/api/v1/alertas/ativos/dispensar", new { tipo = luz.Tipo, chave = luz.Chave }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        // Idempotente.
        (await client.PostAsJsonAsync("/api/v1/alertas/ativos/dispensar", new { tipo = luz.Tipo, chave = luz.Chave }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await client.PostAsJsonAsync("/api/v1/alertas/ativos/dispensar", new { tipo = "X", chave = "y" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        ativos = await client.GetFromJsonAsync<List<AlertaAtivoResponse>>("/api/v1/alertas/ativos");
        ativos!.Should().NotContain(a => a.Chave == luz.Chave);

        (await client.PutAsJsonAsync("/api/v1/alertas/preferencias", new
        {
            horariosEnvio = new[] { "07:00" },
            tipos = new[] { Tipo(TipoAlerta.ContasVencidas, tela: false, push: true) }
        })).EnsureSuccessStatusCode();
        ativos = await client.GetFromJsonAsync<List<AlertaAtivoResponse>>("/api/v1/alertas/ativos");
        ativos!.Should().NotContain(a => a.Tipo == TipoAlerta.ContasVencidas);
    }

    [Fact]
    public async Task Recorrencia_MarcadaParaAvisar_EntraComoRecorrenciaImportante()
    {
        await Factory.ResetDatabaseAsync();
        using var client = Factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        var hoje = DatasNegocio.Hoje;
        var resp = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = hoje, dataVencimento = hoje, recebedorId = f.RecebedorId, pagadorId = f.MembroId,
            formaPagamentoId = f.FormaPagamentoManualId, valorOriginal = 80m, quantidadeParcelas = 1, descricao = "DAS mensal",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 80m } },
            recorrencia = new
            {
                tipoPeriodicidade = "Mensal", tipoDia = "DiaFixo", diaOrdemMensal = hoje.Day,
                dataInicio = hoje, permiteEdicaoOcorrenciaIndividual = true
            }
        });
        resp.EnsureSuccessStatusCode();
        var regraId = (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("recorrencia").GetProperty("id").GetGuid();

        var recorrencias = await client.GetFromJsonAsync<List<RecorrenciaAvisoResponse>>("/api/v1/alertas/recorrencias");
        recorrencias!.Single(r => r.Id == regraId).Should().Match<RecorrenciaAvisoResponse>(r => !r.Avisar && r.Descricao == "DAS mensal");

        (await client.PutAsJsonAsync($"/api/v1/alertas/recorrencias/{regraId}/avisar", new { avisar = true }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await client.PutAsJsonAsync($"/api/v1/alertas/recorrencias/{Guid.NewGuid()}/avisar", new { avisar = true }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        var ativos = await client.GetFromJsonAsync<List<AlertaAtivoResponse>>("/api/v1/alertas/ativos");
        ativos!.Should().ContainSingle(a => a.Tipo == TipoAlerta.RecorrenciaImportante && a.Titulo.Contains("DAS mensal"));
        ativos.Should().NotContain(a => a.Tipo == TipoAlerta.ContaPagarVencendo && a.Mensagem.Contains("DAS mensal"));
    }

    [Fact]
    public async Task Job_RespeitaHorarioNoFusoDoUsuario_ETiposSalvos()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            await CriarContaPagarAsync(client, f, DatasNegocio.Hoje.AddDays(-2), "Internet atrasada");

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var familiaId = Factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId;
            var usuarioId = Guid.NewGuid();
            var cfg = ConfiguracaoNotificacao.CriarPadrao(familiaId, usuarioId);
            cfg.DefinirAgenda(["10:00"], "UTC", "fuso@exemplo.com");
            db.ConfiguracoesNotificacao.Add(cfg);
            db.PreferenciasAlerta.Add(PreferenciaAlerta.Criar(familiaId, usuarioId,
                new PreferenciaAlertaValor(TipoAlerta.ContasVencidas, true, false, true, true, [])));
            await db.SaveChangesAsync();

            var email = new FakeEmail();
            var relogio = new RelogioFixo(DatasNegocio.Hoje.ToDateTime(new TimeOnly(10, 5), DateTimeKind.Utc));
            var servico = new AlertasEmailPushService(db, email, new FakePush(), NullLogger<AlertasEmailPushService>.Instance,
                relogio, new AlertasCalculador(db), Options.Create(new AlertasConfiguraveisOptions()));

            await servico.ProcessarAsync(CancellationToken.None);
            email.Enviados.Should().ContainSingle();
            email.Enviados[0].Html.Should().Contain("Internet atrasada");

            // 07:05 em Brasília não é horário deste usuário (o dele é 10:00 UTC).
            relogio.UtcNow = DatasNegocio.Hoje.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc);
            await servico.ProcessarAsync(CancellationToken.None);
            email.Enviados.Should().ContainSingle();

            (await db.AlertasDigitaisEnviados.CountAsync(a => a.UsuarioId == usuarioId)).Should().Be(1);
        }
    }

    [Fact]
    public async Task Mcp_LerAtualizarComConfirmacao_EListarAlertas()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            await CriarContaPagarAsync(client, f, DatasNegocio.Hoje.AddDays(1), "Escola amanhã");

            var config = await ChamarAsync(scope.ServiceProvider, "buscar_configuracao_alertas", new { });
            config["configuracao"]!["horariosEnvio"]!.AsArray().Should().HaveCount(2);

            var alertas = await ChamarAsync(scope.ServiceProvider, "buscar_alertas", new { });
            alertas["alertas"]!.AsArray().Should().Contain(a => a!["mensagem"]!.GetValue<string>().Contains("Escola amanhã"));

            await using var novo = NovoEscopo();
            const string argumentos =
                $$$"""{"horariosEnvio":["08:15"],"tipos":[{"tipo":"{{{TipoAlerta.ContaPagarVencendo}}}","antecedenciasDias":[2]}]}""";
            var resumo = await ChamarAsync(novo.ServiceProvider, "atualizar_configuracao_alertas", argumentos);
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            var comCodigo = System.Text.Json.Nodes.JsonNode.Parse(argumentos)!.AsObject();
            comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
            var concluido = await ChamarAsync(novo.ServiceProvider, "atualizar_configuracao_alertas", comCodigo.ToJsonString());
            concluido["sucesso"]!.GetValue<bool>().Should().BeTrue(concluido.ToJsonString());
            concluido.ToJsonString().Should().Contain("08:15");

            await using var leitura = NovoEscopo();
            var depois = await ChamarAsync(leitura.ServiceProvider, "buscar_configuracao_alertas", new { });
            depois["configuracao"]!["horariosEnvio"]!.AsArray().Select(h => h!.GetValue<string>()).Should().Equal("08:15");

            var invalido = await ChamarAsync(leitura.ServiceProvider, "atualizar_configuracao_alertas", new { horariosEnvio = new[] { "99:99" } });
            invalido["sucesso"]?.GetValue<bool>().Should().BeFalse(invalido.ToJsonString());
        }
    }
}
