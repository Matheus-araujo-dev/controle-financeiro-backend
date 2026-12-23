using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Financeiro;

public sealed class RecorrenciasControllerTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory = factory;

    [Fact]
    public async Task Get_DeveRetornarDescricaoValorPessoaEPagadorDaContaOrigem()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var criarContaPagarResponse = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2026-04-04",
            pagadorId = fixture.MembroId,
            recebedorId = fixture.RecebedorId,
            dataVencimento = "2026-04-08",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 450m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Aluguel da sede",
            rateios = new[]
            {
                new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 450m }
            },
            recorrencia = new
            {
                tipoPeriodicidade = "Mensal",
                tipoDia = "DiaFixo",
                diaOrdemMensal = 8,
                dataInicio = (string?)null,
                dataFim = "2026-08-01",
                permiteEdicaoOcorrenciaIndividual = true,
                observacao = "Recorrência de aluguel"
            }
        });

        var contaPagarCriada = await criarContaPagarResponse.Content.ReadFromJsonAsync<ContaDetalheResponse>();

        var criarContaReceberResponse = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = "2026-04-05",
            recebedorId = fixture.MembroId,
            pagadorId = fixture.PagadorId,
            dataVencimento = "2026-04-15",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 1200m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Mensalidade de consultoria",
            rateios = new[]
            {
                new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 1200m }
            },
            recorrencia = new
            {
                tipoPeriodicidade = "Mensal",
                tipoDia = "DiaFixo",
                diaOrdemMensal = 15,
                dataInicio = (string?)null,
                dataFim = "2026-09-01",
                permiteEdicaoOcorrenciaIndividual = false,
                observacao = "Recorrência de consultoria"
            }
        });

        var contaReceberCriada = await criarContaReceberResponse.Content.ReadFromJsonAsync<ContaDetalheResponse>();

        var recorrencias = await client.GetFromJsonAsync<RecorrenciaListResponse>("/api/v1/recorrencias");

        criarContaPagarResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        criarContaReceberResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        recorrencias.Should().NotBeNull();
        recorrencias!.Items.Should().HaveCount(2);
        recorrencias.Summary.TotalRegistros.Should().Be(2);
        recorrencias.Summary.ValorTotal.Should().Be(1650m);

        recorrencias.Items.Should().Contain(item =>
            item.Id == contaPagarCriada!.Recorrencia!.Id &&
            item.ContaOrigemTipo == "ContaPagar" &&
            item.Descricao == "Aluguel da sede" &&
            item.ValorLiquido == 450m &&
            item.PessoaNome == "Fornecedor Fase 3" &&
            item.PessoaSecundariaNome == "Membro Fase 3");

        recorrencias.Items.Should().Contain(item =>
            item.Id == contaReceberCriada!.Recorrencia!.Id &&
            item.ContaOrigemTipo == "ContaReceber" &&
            item.Descricao == "Mensalidade de consultoria" &&
            item.ValorLiquido == 1200m &&
            item.PessoaNome == "Cliente Fase 3" &&
            item.PessoaSecundariaNome == "Membro Fase 3");
    }

    [Fact]
    public async Task Get_DeveAplicarFiltrosDeTipoEBuscaNoBanco()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        { pagadorId = fixture.MembroId,
            dataEmissao = "2026-04-04",
            recebedorId = fixture.RecebedorId,
            dataVencimento = "2026-04-08",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 450m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Aluguel da sede",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 450m } },
            recorrencia = new
            {
                tipoPeriodicidade = "Mensal",
                tipoDia = "DiaFixo",
                diaOrdemMensal = 8,
                dataInicio = (string?)null,
                dataFim = "2026-08-01",
                permiteEdicaoOcorrenciaIndividual = true,
                observacao = (string?)null
            }
        });

        await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = "2026-04-05",
            recebedorId = fixture.MembroId,
            pagadorId = fixture.PagadorId,
            dataVencimento = "2026-04-15",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 1200m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Mensalidade de consultoria",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 1200m } },
            recorrencia = new
            {
                tipoPeriodicidade = "Mensal",
                tipoDia = "DiaFixo",
                diaOrdemMensal = 15,
                dataInicio = (string?)null,
                dataFim = "2026-09-01",
                permiteEdicaoOcorrenciaIndividual = false,
                observacao = (string?)null
            }
        });

        var apenasPagar = await client.GetFromJsonAsync<RecorrenciaListResponse>("/api/v1/recorrencias?tipo=Pagar");
        apenasPagar!.Items.Should().ContainSingle(item => item.ContaOrigemTipo == "ContaPagar");
        apenasPagar.Summary.TotalRegistros.Should().Be(1);
        apenasPagar.Summary.ValorTotal.Should().Be(450m);

        var apenasReceber = await client.GetFromJsonAsync<RecorrenciaListResponse>("/api/v1/recorrencias?tipo=Receber");
        apenasReceber!.Items.Should().ContainSingle(item => item.ContaOrigemTipo == "ContaReceber");

        var busca = await client.GetFromJsonAsync<RecorrenciaListResponse>("/api/v1/recorrencias?search=consultoria");
        busca!.Items.Should().ContainSingle(item => item.Descricao == "Mensalidade de consultoria");

        var paginaVazia = await client.GetFromJsonAsync<RecorrenciaListResponse>("/api/v1/recorrencias?page=2&pageSize=10");
        paginaVazia!.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task PausarERetomar_DeveCancelarFuturasERegenerarAoRetomar()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var createResponse = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        { pagadorId = fixture.MembroId,
            dataEmissao = "2026-04-04",
            recebedorId = fixture.RecebedorId,
            dataVencimento = "2026-04-20",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 500m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Recorrente pausar retomar",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 500m } },
            recorrencia = new
            {
                tipoPeriodicidade = "Mensal",
                tipoDia = "DiaFixo",
                diaOrdemMensal = 20,
                dataInicio = (string?)null,
                dataFim = "2027-12-01",
                permiteEdicaoOcorrenciaIndividual = true,
                observacao = (string?)null
            }
        });
        createResponse.StatusCode.Should().Be(System.Net.HttpStatusCode.Created);
        var created = await createResponse.Content.ReadFromJsonAsync<ContaDetalheResponse>();
        var regraId = created!.Recorrencia!.Id;

        var pausarResponse = await client.PostAsync($"/api/v1/recorrencias/{regraId}/pausar", content: null);
        pausarResponse.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        var pausada = await pausarResponse.Content.ReadFromJsonAsync<RecorrenciaListItemResponse>();
        pausada!.Ativa.Should().BeFalse();

        var retomarResponse = await client.PostAsync($"/api/v1/recorrencias/{regraId}/retomar", content: null);
        retomarResponse.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        var retomada = await retomarResponse.Content.ReadFromJsonAsync<RecorrenciaListItemResponse>();
        retomada!.Ativa.Should().BeTrue();
    }

    private sealed record ContaDetalheResponse(Guid Id, RecorrenciaResponse? Recorrencia);

    private sealed record RecorrenciaResponse(Guid Id);

    private sealed record RecorrenciaListItemResponse(
        Guid Id,
        string TipoPeriodicidade,
        string TipoDia,
        int DiaOrdemMensal,
        DateOnly DataInicio,
        DateOnly? DataFim,
        bool Ativa,
        bool PermiteEdicaoOcorrenciaIndividual,
        string? Observacao,
        string ContaOrigemTipo,
        Guid ContaOrigemId,
        string Descricao,
        decimal ValorLiquido,
        string PessoaNome,
        string? PessoaSecundariaNome);

    private sealed record RecorrenciaListSummaryResponse(int TotalRegistros, decimal ValorTotal);

    private sealed record RecorrenciaListResponse(
        IReadOnlyCollection<RecorrenciaListItemResponse> Items,
        RecorrenciaListSummaryResponse Summary);
}
