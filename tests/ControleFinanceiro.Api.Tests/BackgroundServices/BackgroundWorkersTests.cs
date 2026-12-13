using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.BackgroundServices;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.SharedKernel.Abstractions;
using ControleFinanceiro.Contracts.Financeiro.Common;
using StatusConta = ControleFinanceiro.Domain.Financeiro.StatusConta;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControleFinanceiro.Api.Tests.BackgroundServices;

public sealed class BackgroundWorkersTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory = factory;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task AtualizacaoStatusContasWorker_DeveMarcarContaVencidaNaPrimeiraIteracao()
    {
        await _factory.ResetDatabaseAsync();
        await RegistrarWorkspaceAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var resposta = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2020-01-01",
            recebedorId = fixture.RecebedorId,
            dataVencimento = DatasNegocio.Hoje.AddDays(-3).ToString("yyyy-MM-dd"),
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 70m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Worker vencida",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 70m } }
        });
        resposta.EnsureSuccessStatusCode();
        var id = (await resposta.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var worker = new AtualizacaoStatusContasWorker(
            _factory.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AtualizacaoStatusContasWorker>.Instance,
            EstadoMigracoes.JaConcluidas());

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await PollUntilAsync(async () => await ObterStatusAsync(client, id) == "VENCIDA");
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        (await ObterStatusAsync(client, id)).Should().Be("VENCIDA");
    }

    [Fact]
    public async Task RecorrenciaMensalWorker_PrimeiraIteracao_RecriaOcorrenciasQueFaltam()
    {
        await _factory.ResetDatabaseAsync();
        await RegistrarWorkspaceAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var hoje = DatasNegocio.Hoje;
        var conta = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(
            fixture, 45m, hoje, hoje.AddDays(1), "Worker recorrência",
            recorrencia: new RecorrenciaConfigRequest(
                TipoPeriodicidadeRecorrencia.Mensal, TipoDiaRecorrencia.DiaFixo, hoje.AddDays(1).Day,
                DataInicio: null, DataFim: null, PermiteEdicaoOcorrenciaIndividual: true, Observacao: null)));

        var geradasNaCriacao = await ContarOcorrenciasAsync(conta.Id);
        geradasNaCriacao.Should().BeGreaterThan(0, "a criação já gera as ocorrências do horizonte");
        await using (var scope = _factory.Services.CreateWorkspaceAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.ContasPagar.Where(c => c.Id != conta.Id && c.RegraRecorrenciaId != null).ExecuteDeleteAsync();
        }

        (await ContarOcorrenciasAsync(conta.Id)).Should().Be(0);

        var worker = new RecorrenciaMensalWorker(
            _factory.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<RecorrenciaMensalWorker>.Instance,
            _factory.Services.GetRequiredService<IClock>(),
            EstadoMigracoes.JaConcluidas());

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await PollUntilAsync(async () => await ContarOcorrenciasAsync(conta.Id) > 0);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        (await ContarOcorrenciasAsync(conta.Id)).Should().BeGreaterThan(0, "o worker gera as ocorrências que faltam");
    }

    [Fact]
    public async Task TransicaoStatusFuturoWorker_PrimeiraIteracao_PromoveContaFuturaDoMesParaPendente()
    {
        await _factory.ResetDatabaseAsync();
        await RegistrarWorkspaceAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var hoje = DatasNegocio.Hoje;
        var conta = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(
            fixture, 80m, hoje, hoje, "Worker futuro"));
        await using (var scope = _factory.Services.CreateWorkspaceAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.ContasPagar.Where(c => c.Id == conta.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.StatusContaId, StatusConta.FuturoId));
        }

        (await ObterStatusAsync(client, conta.Id)).Should().Be("FUTURO");

        var worker = new TransicaoStatusFuturoWorker(
            _factory.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<TransicaoStatusFuturoWorker>.Instance,
            EstadoMigracoes.JaConcluidas());

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await PollUntilAsync(async () => await ObterStatusAsync(client, conta.Id) == "PENDENTE");
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        (await ObterStatusAsync(client, conta.Id)).Should().Be("PENDENTE");
    }

    private async Task<int> ContarOcorrenciasAsync(Guid contaOrigemId)
    {
        await using var scope = _factory.Services.CreateWorkspaceAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var regraId = await db.ContasPagar.Where(c => c.Id == contaOrigemId).Select(c => c.RegraRecorrenciaId).SingleAsync();
        return await db.ContasPagar.CountAsync(c => c.RegraRecorrenciaId == regraId && c.Id != contaOrigemId);
    }

    [Fact]
    public async Task AtualizacaoStatusContasWorker_NaoRodaAntesDasMigrationsConcluirem()
    {
        await _factory.ResetDatabaseAsync();
        await RegistrarWorkspaceAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var resposta = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2020-01-01",
            recebedorId = fixture.RecebedorId,
            dataVencimento = DatasNegocio.Hoje.AddDays(-3).ToString("yyyy-MM-dd"),
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 70m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Worker aguardando migrations",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 70m } }
        });
        resposta.EnsureSuccessStatusCode();
        var id = (await resposta.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var estadoMigracoes = new EstadoMigracoes();
        var worker = new AtualizacaoStatusContasWorker(
            _factory.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AtualizacaoStatusContasWorker>.Instance,
            estadoMigracoes);

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(1500);
            (await ObterStatusAsync(client, id)).Should().NotBe("VENCIDA");

            estadoMigracoes.Liberar();
            await PollUntilAsync(async () => await ObterStatusAsync(client, id) == "VENCIDA");
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        (await ObterStatusAsync(client, id)).Should().Be("VENCIDA");
    }

    [Fact]
    public async Task Worker_ComMigrationsPendentes_ParaSemErroAoSerCancelado()
    {
        var worker = new TransicaoStatusFuturoWorker(
            _factory.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<TransicaoStatusFuturoWorker>.Instance,
            new EstadoMigracoes());

        await worker.StartAsync(CancellationToken.None);
        var parar = async () => await worker.StopAsync(CancellationToken.None);

        await parar.Should().NotThrowAsync();
        worker.ExecuteTask!.IsCompleted.Should().BeTrue();
    }

    [Fact]
    public async Task EstadoMigracoes_SoLiberaAposSinal()
    {
        var estado = new EstadoMigracoes();
        var espera = estado.AguardarAsync(CancellationToken.None);

        espera.IsCompleted.Should().BeFalse();
        estado.Liberar();
        await espera.WaitAsync(TimeSpan.FromSeconds(5));

        EstadoMigracoes.JaConcluidas().AguardarAsync(CancellationToken.None).IsCompletedSuccessfully.Should().BeTrue();
    }

    private async Task RegistrarWorkspaceAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControleFinanceiro.Infrastructure.Persistence.AppDbContext>();
        var workspaceId = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<ControleFinanceiro.Api.Configuration.AuthOptions>>().Value.DevelopmentFamiliaId;
        var familia = ControleFinanceiro.Domain.Identidade.Familia.Criar("Workspace de teste");
        db.Familias.Add(familia);
        db.Entry(familia).Property(f => f.Id).CurrentValue = workspaceId;
        await db.SaveChangesAsync();
    }

    private async Task<string?> ObterStatusAsync(HttpClient client, Guid id)
    {
        var detalhe = await client.GetFromJsonAsync<JsonElement>($"/api/v1/contas-pagar/{id}", JsonOptions);
        return detalhe.GetProperty("statusCodigo").GetString();
    }

    private static async Task PollUntilAsync(Func<Task<bool>> condicao)
    {
        for (var tentativa = 0; tentativa < 50; tentativa++)
        {
            if (await condicao())
            {
                return;
            }

            await Task.Delay(200);
        }
    }
}
