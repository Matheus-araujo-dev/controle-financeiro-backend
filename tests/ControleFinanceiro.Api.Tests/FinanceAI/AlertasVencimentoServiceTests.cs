using System.Net.Http.Json;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

public sealed class AlertasVencimentoServiceTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory = factory;

    private sealed class FakeOutbound : IWhatsappOutboundService
    {
        public List<(string Telefone, string Texto)> Enviados { get; } = [];

        public Task EnviarAsync(string telefone, string texto, CancellationToken cancellationToken)
        {
            Enviados.Add((telefone, texto));
            return Task.CompletedTask;
        }

        public Task EnviarMidiaAsync(string telefone, string tipo, string base64Content, string mimeType, string? nomeArquivo, string? legenda, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task<WhatsappBridgeQrResponse> ObterQrAsync(CancellationToken cancellationToken)
            => Task.FromResult(new WhatsappBridgeQrResponse("disconnected", null));
    }

    [Fact]
    public async Task ProcessarAsync_SemAlertasConfigurados_DeveCompletarSemEnviar()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        await FinancialFixtureSeed.CreateAsync(client);

        using var scope = _factory.Services.CreateWorkspaceScope();
        var outbound = new FakeOutbound();
        var servico = new AlertasVencimentoService(
            scope.ServiceProvider.GetRequiredService<IAppDbContext>(),
            outbound,
            NullLogger<AlertasVencimentoService>.Instance,
            _factory.Services.GetRequiredService<IClock>());

        await servico.ProcessarAsync(CancellationToken.None);

        outbound.Enviados.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessarAsync_ComContaVencendoEUsuarioComAlerta_DeveEnviarLembrete()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var familiaId = _factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId;
        var vencimento = DatasNegocio.Hoje.AddDays(3);

        // Conta a pagar pendente vencendo em 3 dias (criada via API → estampada na família dev)
        await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = DatasNegocio.Hoje.ToString("yyyy-MM-dd"),
            recebedorId = fixture.RecebedorId,
            dataVencimento = vencimento.ToString("yyyy-MM-dd"),
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 250m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Conta a vencer",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 250m } }
        });

        // Usuário WhatsApp + config de alerta de vencimento (3 dias)
        using var scope = _factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var usuario = Usuario.Criar("sub-alerta", "alerta@test.local", "Usuário Alerta", null);
        db.Usuarios.Add(usuario);
        var wup = WhatsappUsuario.Criar(familiaId, usuario.Id, "5531988887777");
        wup.Verificar(DateTimeOffset.UtcNow);
        db.WhatsappUsuarios.Add(wup);
        var cfg = WhatsappConfigAlerta.CriarPadrao(familiaId, usuario.Id);
        cfg.Atualizar(true, 3, false, false);
        db.WhatsappConfigAlertas.Add(cfg);
        await db.SaveChangesAsync(CancellationToken.None);

        var outbound = new FakeOutbound();
        var servico = new AlertasVencimentoService(db, outbound, NullLogger<AlertasVencimentoService>.Instance,
            _factory.Services.GetRequiredService<IClock>());

        await servico.ProcessarAsync(CancellationToken.None);

        outbound.Enviados.Should().ContainSingle();
        outbound.Enviados[0].Telefone.Should().Be("5531988887777");
        outbound.Enviados[0].Texto.Should().Contain("Conta a vencer");
    }

    [Fact]
    public async Task ProcessarAsync_ComLimiteCategoriaAtingido_DeveEnviarAlertaAviso()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var familiaId = _factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId;
        var hoje = DatasNegocio.Hoje;
        var competencia = hoje.ToString("yyyy-MM");
        var dataVencimento = new DateOnly(hoje.Year, hoje.Month, 15);

        // Conta a pagar no mês corrente com rateio de R$950 (95% de R$1.000)
        var postResp = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = hoje.ToString("yyyy-MM-dd"),
            recebedorId = fixture.RecebedorId,
            dataVencimento = dataVencimento.ToString("yyyy-MM-dd"),
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 950m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Despesa Operacional Limite",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 950m } }
        });
        postResp.EnsureSuccessStatusCode();

        using var scope = _factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var usuario = Usuario.Criar("sub-limite-aviso", "limite-aviso@test.local", "Usuário Limite Aviso", null);
        db.Usuarios.Add(usuario);
        var wup = WhatsappUsuario.Criar(familiaId, usuario.Id, "5531911112222");
        wup.Verificar(DateTimeOffset.UtcNow);
        db.WhatsappUsuarios.Add(wup);
        var cfg = WhatsappConfigAlerta.CriarPadrao(familiaId, usuario.Id);
        cfg.Atualizar(false, 3, true, false);
        db.WhatsappConfigAlertas.Add(cfg);

        var meta = MetaOrcamento.Criar(fixture.ContaGerencialDespesaId, competencia, 1000m);
        meta.AtribuirFamilia(familiaId);
        db.MetasOrcamento.Add(meta);
        await db.SaveChangesAsync(CancellationToken.None);

        var outbound = new FakeOutbound();
        var servico = new AlertasVencimentoService(db, outbound, NullLogger<AlertasVencimentoService>.Instance,
            _factory.Services.GetRequiredService<IClock>());
        await servico.ProcessarAsync(CancellationToken.None);

        outbound.Enviados.Should().ContainSingle();
        outbound.Enviados[0].Telefone.Should().Be("5531911112222");
        outbound.Enviados[0].Texto.Should().Contain("⚠️");
        outbound.Enviados[0].Texto.Should().Contain("95%");
    }

    [Fact]
    public async Task ProcessarAsync_ComLimiteCategoriaExcedido_DeveEnviarAlertaCritico()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var familiaId = _factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId;
        var hoje = DatasNegocio.Hoje;
        var competencia = hoje.ToString("yyyy-MM");
        var dataVencimento = new DateOnly(hoje.Year, hoje.Month, 15);

        // Conta a pagar com rateio de R$1.050 (105% de R$1.000)
        var postResp = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = hoje.ToString("yyyy-MM-dd"),
            recebedorId = fixture.RecebedorId,
            dataVencimento = dataVencimento.ToString("yyyy-MM-dd"),
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 1050m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Despesa Excedida",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 1050m } }
        });
        postResp.EnsureSuccessStatusCode();

        using var scope = _factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var usuario = Usuario.Criar("sub-limite-crit", "limite-crit@test.local", "Usuário Limite Crítico", null);
        db.Usuarios.Add(usuario);
        var wup = WhatsappUsuario.Criar(familiaId, usuario.Id, "5531922223333");
        wup.Verificar(DateTimeOffset.UtcNow);
        db.WhatsappUsuarios.Add(wup);
        var cfg = WhatsappConfigAlerta.CriarPadrao(familiaId, usuario.Id);
        cfg.Atualizar(false, 3, true, false);
        db.WhatsappConfigAlertas.Add(cfg);

        var meta = MetaOrcamento.Criar(fixture.ContaGerencialDespesaId, competencia, 1000m);
        meta.AtribuirFamilia(familiaId);
        db.MetasOrcamento.Add(meta);
        await db.SaveChangesAsync(CancellationToken.None);

        var outbound = new FakeOutbound();
        var servico = new AlertasVencimentoService(db, outbound, NullLogger<AlertasVencimentoService>.Instance,
            _factory.Services.GetRequiredService<IClock>());
        await servico.ProcessarAsync(CancellationToken.None);

        outbound.Enviados.Should().ContainSingle();
        outbound.Enviados[0].Texto.Should().Contain("🚨");
        outbound.Enviados[0].Texto.Should().Contain("105%");
    }

    [Fact]
    public async Task ProcessarAsync_ComAlertaLimiteCategoriaJaEnviado_NaoDeveReenviar()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var familiaId = _factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId;
        var hoje = DatasNegocio.Hoje;
        var competencia = hoje.ToString("yyyy-MM");
        var dataVencimento = new DateOnly(hoje.Year, hoje.Month, 15);

        var postResp = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = hoje.ToString("yyyy-MM-dd"),
            recebedorId = fixture.RecebedorId,
            dataVencimento = dataVencimento.ToString("yyyy-MM-dd"),
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 950m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Despesa Idempotente",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 950m } }
        });
        postResp.EnsureSuccessStatusCode();

        using var scope = _factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var usuario = Usuario.Criar("sub-limite-idem", "limite-idem@test.local", "Usuário Idempotente", null);
        db.Usuarios.Add(usuario);
        var wup = WhatsappUsuario.Criar(familiaId, usuario.Id, "5531933334444");
        wup.Verificar(DateTimeOffset.UtcNow);
        db.WhatsappUsuarios.Add(wup);
        var cfg = WhatsappConfigAlerta.CriarPadrao(familiaId, usuario.Id);
        cfg.Atualizar(false, 3, true, false);
        db.WhatsappConfigAlertas.Add(cfg);

        var meta = MetaOrcamento.Criar(fixture.ContaGerencialDespesaId, competencia, 1000m);
        meta.AtribuirFamilia(familiaId);
        db.MetasOrcamento.Add(meta);
        await db.SaveChangesAsync(CancellationToken.None);

        var outbound = new FakeOutbound();
        var servico = new AlertasVencimentoService(db, outbound, NullLogger<AlertasVencimentoService>.Instance,
            _factory.Services.GetRequiredService<IClock>());

        // Primeiro processamento envia o alerta
        await servico.ProcessarAsync(CancellationToken.None);
        outbound.Enviados.Should().ContainSingle();

        // Segundo processamento não deve reenviar (idempotência)
        await servico.ProcessarAsync(CancellationToken.None);
        outbound.Enviados.Should().ContainSingle();
    }

    private sealed class RelogioAjustavel(DateTime utc) : IClock
    {
        public DateTime UtcNow { get; set; } = utc;
    }

    // LOG-16: o mesmo aviso da faixa (90%) não se repete nos dias seguintes; passar de 100% avisa de novo.
    [Fact]
    public async Task ProcessarAsync_LimiteCategoria_NaoReenviaNoDiaSeguinteMasAvisaNovaFaixa()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var familiaId = _factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId;
        var referencia = new DateOnly(DatasNegocio.Hoje.Year, DatasNegocio.Hoje.Month, 10);
        var competencia = referencia.ToString("yyyy-MM");

        async Task CriarDespesaAsync(decimal valor)
        {
            var resposta = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
            {
                dataEmissao = referencia.ToString("yyyy-MM-dd"),
                recebedorId = fixture.RecebedorId,
                dataVencimento = referencia.AddDays(5).ToString("yyyy-MM-dd"),
                formaPagamentoId = fixture.FormaPagamentoManualId,
                valorOriginal = valor,
                valorDesconto = 0m,
                valorJuros = 0m,
                valorMulta = 0m,
                quantidadeParcelas = 1,
                descricao = "Despesa Faixa",
                rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor } }
            });
            resposta.EnsureSuccessStatusCode();
        }

        await CriarDespesaAsync(950m);

        using var scope = _factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var usuario = Usuario.Criar("sub-limite-faixa", "limite-faixa@test.local", "Usuário Faixa", null);
        db.Usuarios.Add(usuario);
        var wup = WhatsappUsuario.Criar(familiaId, usuario.Id, "5531944445555");
        wup.Verificar(DateTimeOffset.UtcNow);
        db.WhatsappUsuarios.Add(wup);
        var cfg = WhatsappConfigAlerta.CriarPadrao(familiaId, usuario.Id);
        cfg.Atualizar(false, 3, true, false);
        db.WhatsappConfigAlertas.Add(cfg);
        var meta = MetaOrcamento.Criar(fixture.ContaGerencialDespesaId, competencia, 1000m);
        meta.AtribuirFamilia(familiaId);
        db.MetasOrcamento.Add(meta);
        await db.SaveChangesAsync(CancellationToken.None);

        var relogio = new RelogioAjustavel(referencia.ToDateTime(new TimeOnly(15, 0), DateTimeKind.Utc));
        var outbound = new FakeOutbound();
        var servico = new AlertasVencimentoService(db, outbound, NullLogger<AlertasVencimentoService>.Instance, relogio);

        await servico.ProcessarAsync(CancellationToken.None);
        outbound.Enviados.Should().ContainSingle();

        relogio.UtcNow = relogio.UtcNow.AddDays(1);
        await servico.ProcessarAsync(CancellationToken.None);
        outbound.Enviados.Should().ContainSingle("o aviso de 90% da mesma competência já foi enviado");

        await CriarDespesaAsync(100m);
        relogio.UtcNow = relogio.UtcNow.AddDays(1);
        await servico.ProcessarAsync(CancellationToken.None);
        outbound.Enviados.Should().HaveCount(2, "passar de 100% é uma faixa nova");
    }

    [Fact]
    public async Task ProcessarAsync_SemMetaOrcamento_NaoDeveEnviarAlertaLimiteCategoria()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var familiaId = _factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId;
        var hoje = DatasNegocio.Hoje;
        var dataVencimento = new DateOnly(hoje.Year, hoje.Month, 15);

        // Conta com rateio mas sem meta orçamentária cadastrada
        await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = hoje.ToString("yyyy-MM-dd"),
            recebedorId = fixture.RecebedorId,
            dataVencimento = dataVencimento.ToString("yyyy-MM-dd"),
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 999m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Despesa Sem Meta",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 999m } }
        });

        using var scope = _factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var usuario = Usuario.Criar("sub-sem-meta", "sem-meta@test.local", "Usuário Sem Meta", null);
        db.Usuarios.Add(usuario);
        var wup = WhatsappUsuario.Criar(familiaId, usuario.Id, "5531944445555");
        wup.Verificar(DateTimeOffset.UtcNow);
        db.WhatsappUsuarios.Add(wup);
        var cfg = WhatsappConfigAlerta.CriarPadrao(familiaId, usuario.Id);
        cfg.Atualizar(false, 3, true, false);
        db.WhatsappConfigAlertas.Add(cfg);

        // Sem MetaOrcamento — nenhuma meta cadastrada para a família
        await db.SaveChangesAsync(CancellationToken.None);

        var outbound = new FakeOutbound();
        var servico = new AlertasVencimentoService(db, outbound, NullLogger<AlertasVencimentoService>.Instance,
            _factory.Services.GetRequiredService<IClock>());
        await servico.ProcessarAsync(CancellationToken.None);

        outbound.Enviados.Should().BeEmpty();
    }
}
