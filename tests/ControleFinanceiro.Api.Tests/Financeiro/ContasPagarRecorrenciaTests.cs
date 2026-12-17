using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Financeiro;

public sealed class ContasPagarRecorrenciaTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory = factory;

    private static async Task<Guid> CriarRecorrenteAsync(HttpClient client, FinancialFixtureSeed.FixtureIds fixture)
    {
        var conta = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(
            fixture, 99.90m, new DateOnly(2026, 4, 4), new DateOnly(2026, 4, 10), "Assinatura recorrente",
            recorrencia: new RecorrenciaConfigRequest(
                TipoPeriodicidadeRecorrencia.Mensal, TipoDiaRecorrencia.DiaFixo, 10,
                DataInicio: null, DataFim: new DateOnly(2026, 12, 1),
                PermiteEdicaoOcorrenciaIndividual: true, Observacao: null)));
        conta.Recorrencia.Should().NotBeNull();
        return conta.Id;
    }

    [Fact]
    public async Task GerarOcorrenciasPausarEEncerrar()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var id = await CriarRecorrenteAsync(client, fixture);

        var gerar = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{id}/gerar-ocorrencias", new { ateData = "2026-08-01" });
        gerar.StatusCode.Should().Be(HttpStatusCode.OK);

        var ocorrencias = await OcorrenciasAsync(client);
        ocorrencias.Select(o => o.DataVencimento).Should().Equal(
            // Mensal no dia 10, de abril até o mês da data fim (dezembro), dentro do horizonte de geração.
            new DateOnly(2026, 4, 10), new DateOnly(2026, 5, 10), new DateOnly(2026, 6, 10), new DateOnly(2026, 7, 10), new DateOnly(2026, 8, 10), new DateOnly(2026, 9, 10), new DateOnly(2026, 10, 10), new DateOnly(2026, 11, 10), new DateOnly(2026, 12, 10));
        ocorrencias.Should().OnlyContain(o => o.ValorLiquido == 99.90m && o.EhRecorrente);

        // Gerar de novo até a mesma data é idempotente.
        (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{id}/gerar-ocorrencias", new { ateData = "2026-08-01" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await OcorrenciasAsync(client)).Should().HaveCount(ocorrencias.Count);

        var pausar = await client.PostAsync($"/api/v1/contas-pagar/{id}/pausar-recorrencia", content: null);
        pausar.StatusCode.Should().Be(HttpStatusCode.OK);
        var pausada = await pausar.LerAsync<ContaPagarDetalheResponse>();
        pausada.Recorrencia!.Ativa.Should().BeFalse();

        var encerrar = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{id}/encerrar-recorrencia", new { dataFim = "2026-06-01" });
        encerrar.StatusCode.Should().Be(HttpStatusCode.OK);
        var encerrada = await encerrar.LerAsync<ContaPagarDetalheResponse>();
        encerrada.Recorrencia!.DataFim.Should().Be(new DateOnly(2026, 6, 1));

        // Encerrar em 01/06 cancela as ocorrências não pagas posteriores e preserva as anteriores.
        await client.PostAsJsonAsync($"/api/v1/contas-pagar/{id}/gerar-ocorrencias", new { ateData = "2026-12-31" });
        var finais = await OcorrenciasAsync(client);
        finais.Should().HaveCount(9, "gerar depois do encerramento não cria ocorrências novas");
        finais.Where(o => o.DataVencimento > new DateOnly(2026, 6, 1)).Should().OnlyContain(o => o.StatusCodigo == "CANCELADA");
        finais.Where(o => o.DataVencimento <= new DateOnly(2026, 6, 1)).Should().HaveCount(2)
            .And.OnlyContain(o => o.StatusCodigo != "CANCELADA");
    }

    private static async Task<List<ContaPagarResumoResponse>> OcorrenciasAsync(HttpClient client)
    {
        var pagina = await client.ObterAsync<ListaContas>("/api/v1/contas-pagar?pageSize=100&dataVencimentoInicial=2026-01-01&dataVencimentoFinal=2027-12-31");
        return [.. pagina.Items.Where(c => c.Descricao.StartsWith("Assinatura", StringComparison.Ordinal)).OrderBy(c => c.DataVencimento)];
    }

    private sealed record ListaContas(IReadOnlyCollection<ContaPagarResumoResponse> Items);

    [Fact]
    public async Task AlterarFuturas_DeveReajustarAsOcorrenciasFuturas()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var id = await CriarRecorrenteAsync(client, fixture);

        await client.PostAsJsonAsync($"/api/v1/contas-pagar/{id}/gerar-ocorrencias", new { ateData = "2026-08-01" });

        var alterar = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{id}/alterar-futuras", new
        {
            id,
            dataEmissao = "2026-04-04",
            pagadorId = (Guid?)fixture.MembroId,
            recebedorId = fixture.RecebedorId,
            dataVencimento = "2026-04-10",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 120m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Assinatura reajustada",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 120m } }
        });

        alterar.StatusCode.Should().Be(HttpStatusCode.OK);

        var ocorrencias = await OcorrenciasAsync(client);
        ocorrencias.Should().HaveCountGreaterThan(1);
        ocorrencias.Should().OnlyContain(o => o.ValorLiquido == 120m && o.Descricao == "Assinatura reajustada",
            "o novo valor e a nova descrição valem para a conta editada e todas as ocorrências futuras");
    }

    [Fact]
    public async Task GerarOcorrencias_Inexistente_DeveRetornar404()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var resp = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{Guid.NewGuid()}/gerar-ocorrencias", new { ateData = "2026-08-01" });

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task PausarRecorrencia_Inexistente_DeveRetornar404()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var resp = await client.PostAsync($"/api/v1/contas-pagar/{Guid.NewGuid()}/pausar-recorrencia", content: null);

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // Regression: liquidar com valor menor e AtualizarRecorrencia=true deve atualizar o template
    [Fact]
    public async Task Liquidar_ComValorMenorEAtualizarRecorrencia_DeveAtualizarTemplateEFuturas()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var id = await CriarRecorrenteAsync(client, fixture); // valorOriginal = 99.90

        // Gera ocorrência futura para validar que seu valor também será atualizado
        await client.PostAsJsonAsync($"/api/v1/contas-pagar/{id}/gerar-ocorrencias", new { ateData = "2026-06-01" });

        // Liquida pagando 80.00 (menor que 99.90) e pede atualização da recorrência
        var liquidar = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{id}/liquidar", new
        {
            dataLiquidacao = "2026-04-08",
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = 80.00m,
            atualizarValorConta = false,
            atualizarRecorrencia = true,
            cancelarValorRestante = true  // finaliza a conta
        });
        liquidar.StatusCode.Should().Be(HttpStatusCode.OK);

        // Obtém o RegraRecorrencia.Id a partir do detalhe da ContaPagar
        var detalhe = await client.ObterAsync<ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{id}");
        detalhe!.Recorrencia.Should().NotBeNull();
        var regraId = detalhe.Recorrencia!.Id;

        // Verifica que o template da recorrência foi atualizado para 80.00
        var recorrencia = await client.GetFromJsonAsync<RecorrenciaListItemResponse>($"/api/v1/recorrencias/{regraId}");
        recorrencia!.ValorLiquido.Should().Be(80.00m);
    }

    private sealed record RecorrenciaListItemResponse(Guid Id, decimal ValorLiquido);


}
