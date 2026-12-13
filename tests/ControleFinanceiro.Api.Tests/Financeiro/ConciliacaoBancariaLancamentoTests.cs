using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// UX-W-22: a sugestão de vínculo traz os dados da movimentação sugerida, e um item do extrato sem
/// lançamento pode virar uma conta liquidada na conta do extrato, já conciliada, numa transação.
/// </summary>
public sealed class ConciliacaoBancariaLancamentoTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    [Fact]
    public async Task Detalhe_DeveTrazerDadosDaMovimentacaoSugeridaEVinculada()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var movimentacaoId = await LiquidarDespesaAsync(client, fixture, 10.50m, "Mercado do bairro");

        var sessao = await ImportarAsync(client, fixture.ContaBancariaId,
            "Data;Descricao;Valor;Documento\n07/04/2026;Mercado;-10,50;1\n08/04/2026;Sem par;-3,00;2");
        var item = sessao.Itens.Single(i => i.Documento == "1");

        item.SugestaoMovimentacaoId.Should().Be(movimentacaoId);
        var sugestao = item.SugestaoMovimentacao!;
        sugestao.Id.Should().Be(movimentacaoId);
        sugestao.Data.Should().Be(new DateOnly(2026, 4, 7));
        sugestao.Valor.Should().Be(10.50m);
        sugestao.Tipo.Should().Be("Saida");
        sugestao.Descricao.Should().Be("Mercado do bairro");
        sugestao.StatusCodigo.Should().NotBeNullOrWhiteSpace();
        sessao.Itens.Single(i => i.Documento == "2").SugestaoMovimentacao.Should().BeNull();

        (await client.PostAsJsonAsync($"/api/v1/conciliacoes/{sessao.Id}/itens/{item.Id}/conciliar", new { movimentacaoId }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var detalhe = (await client.GetFromJsonAsync<ConciliacaoDetalheResponse>($"/api/v1/conciliacoes/{sessao.Id}"))!;
        var conciliado = detalhe.Itens.Single(i => i.Id == item.Id);
        conciliado.SugestaoMovimentacao!.Descricao.Should().Be("Mercado do bairro");
        conciliado.MovimentacaoVinculada!.Id.Should().Be(movimentacaoId);
        conciliado.MovimentacaoVinculada.Valor.Should().Be(10.50m);
    }

    [Fact]
    public async Task CriarLancamento_ItemDeDebito_DeveCriarContaPagarLiquidadaEConciliarOItem()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var sessao = await ImportarAsync(client, fixture.ContaBancariaId,
            "Data;Descricao;Valor;Documento\n09/04/2026;Tarifa pacote;-12,90;T1\n10/04/2026;Outro;-1,00;T2");
        var item = sessao.Itens.Single(i => i.Documento == "T1");

        var resposta = await CriarLancamentoAsync(client, sessao.Id, item.Id, new
        {
            descricao = "Tarifa bancária",
            contraparteId = fixture.RecebedorId,
            formaPagamentoId = fixture.FormaPagamentoManualId,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 12.90m } }
        });

        resposta.StatusCode.Should().Be(HttpStatusCode.Created, await resposta.Content.ReadAsStringAsync());
        var criado = (await resposta.Content.ReadFromJsonAsync<LancamentoItemExtratoResponse>())!;
        criado.ItemId.Should().Be(item.Id);
        criado.ContaPagarId.Should().NotBeNull();
        criado.ContaReceberId.Should().BeNull();

        await using (var scope = factory.Services.CreateWorkspaceAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var movimentacao = await db.MovimentacoesFinanceiras.AsNoTracking().SingleAsync(m => m.Id == criado.MovimentacaoId);
            movimentacao.ContaPagarId.Should().Be(criado.ContaPagarId);
            movimentacao.ContaBancariaId.Should().Be(fixture.ContaBancariaId);
            movimentacao.Valor.Should().Be(12.90m);
            movimentacao.Tipo.Should().Be(TipoMovimentacao.Saida);
            movimentacao.DataMovimentacao.Should().Be(new DateOnly(2026, 4, 9));
            movimentacao.StatusMovimentacaoId.Should().Be(StatusMovimentacao.EfetivadaId);
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == criado.ContaPagarId);
            conta.Descricao.Should().Be("Tarifa bancária");
            conta.StatusContaId.Should().Be(StatusConta.LiquidadaId);
        }

        var detalhe = (await client.GetFromJsonAsync<ConciliacaoDetalheResponse>($"/api/v1/conciliacoes/{sessao.Id}"))!;
        var conciliado = detalhe.Itens.Single(i => i.Id == item.Id);
        conciliado.Status.Should().Be("Conciliado");
        conciliado.MovimentacaoVinculadaId.Should().Be(criado.MovimentacaoId);
        conciliado.MovimentacaoVinculada!.Descricao.Should().Be("Tarifa bancária");
        detalhe.ItensConciliados.Should().Be(1);

        // Item já conciliado não gera outro lançamento.
        var repetido = await CriarLancamentoAsync(client, sessao.Id, item.Id, new
        {
            descricao = "Tarifa bancária",
            contraparteId = fixture.RecebedorId,
            formaPagamentoId = fixture.FormaPagamentoManualId,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 12.90m } }
        });
        repetido.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await using (var scope = factory.Services.CreateWorkspaceAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.CountAsync(c => c.Descricao == "Tarifa bancária")).Should().Be(1);
        }
    }

    [Fact]
    public async Task CriarLancamento_ItemDeCredito_DeveCriarContaReceberLiquidada()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var sessao = await ImportarAsync(client, fixture.ContaBancariaId,
            "Data;Descricao;Valor;Documento\n11/04/2026;Pix recebido;250,00;P1");
        var item = sessao.Itens.Single();

        var resposta = await CriarLancamentoAsync(client, sessao.Id, item.Id, new
        {
            descricao = "Serviço prestado",
            contraparteId = fixture.PagadorId,
            formaPagamentoId = fixture.FormaPagamentoManualId,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 250m } }
        });

        resposta.StatusCode.Should().Be(HttpStatusCode.Created, await resposta.Content.ReadAsStringAsync());
        var criado = (await resposta.Content.ReadFromJsonAsync<LancamentoItemExtratoResponse>())!;
        criado.ContaReceberId.Should().NotBeNull();
        criado.ContaPagarId.Should().BeNull();

        await using var scope = factory.Services.CreateWorkspaceAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var movimentacao = await db.MovimentacoesFinanceiras.AsNoTracking().SingleAsync(m => m.Id == criado.MovimentacaoId);
        movimentacao.ContaReceberId.Should().Be(criado.ContaReceberId);
        movimentacao.Tipo.Should().Be(TipoMovimentacao.Entrada);
        movimentacao.Valor.Should().Be(250m);
        movimentacao.ContaBancariaId.Should().Be(fixture.ContaBancariaId);
        var itemGravado = await db.ItensConciliacao.AsNoTracking().SingleAsync(i => i.Id == item.Id);
        itemGravado.StatusItem.Should().Be(StatusItemConciliacao.Conciliado);
        itemGravado.MovimentacaoVinculadaId.Should().Be(criado.MovimentacaoId);
    }

    [Fact]
    public async Task CriarLancamento_ComDadosInvalidos_DeveRetornar400ENaoGravarNada()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var sessao = await ImportarAsync(client, fixture.ContaBancariaId,
            "Data;Descricao;Valor;Documento\n09/04/2026;Tarifa;-12,90;T1\n09/04/2026;Ignorar;-1,00;T2");
        var item = sessao.Itens.Single(i => i.Documento == "T1");
        var ignorado = sessao.Itens.Single(i => i.Documento == "T2");

        var rateioErrado = await CriarLancamentoAsync(client, sessao.Id, item.Id, new
        {
            descricao = "Tarifa",
            contraparteId = fixture.RecebedorId,
            formaPagamentoId = fixture.FormaPagamentoManualId,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 10m } }
        });
        rateioErrado.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var semDescricao = await CriarLancamentoAsync(client, sessao.Id, item.Id, new
        {
            descricao = " ",
            contraparteId = fixture.RecebedorId,
            formaPagamentoId = fixture.FormaPagamentoManualId,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 12.90m } }
        });
        semDescricao.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var contraparteInexistente = await CriarLancamentoAsync(client, sessao.Id, item.Id, new
        {
            descricao = "Tarifa",
            contraparteId = Guid.NewGuid(),
            formaPagamentoId = fixture.FormaPagamentoManualId,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 12.90m } }
        });
        contraparteInexistente.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await client.PostAsync($"/api/v1/conciliacoes/{sessao.Id}/itens/{ignorado.Id}/ignorar", null))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        var itemIgnorado = await CriarLancamentoAsync(client, sessao.Id, ignorado.Id, new
        {
            descricao = "Ignorado",
            contraparteId = fixture.RecebedorId,
            formaPagamentoId = fixture.FormaPagamentoManualId,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 1m } }
        });
        itemIgnorado.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var corpoValido = new
        {
            descricao = "Tarifa",
            contraparteId = fixture.RecebedorId,
            formaPagamentoId = fixture.FormaPagamentoManualId,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 12.90m } }
        };
        (await CriarLancamentoAsync(client, sessao.Id, Guid.NewGuid(), corpoValido)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await CriarLancamentoAsync(client, Guid.NewGuid(), item.Id, corpoValido)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await using var scope = factory.Services.CreateWorkspaceAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ContasPagar.AnyAsync()).Should().BeFalse("nenhuma tentativa inválida pode deixar conta gravada");
        (await db.MovimentacoesFinanceiras.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task CriarLancamento_ConciliacaoDeOutraFamilia_DeveRetornar404()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        Guid conciliacaoId, itemId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var outra = Domain.Identidade.Familia.Criar("Outra família");
            db.Familias.Add(outra);
            await db.SaveChangesAsync();
            db.DefinirWorkspaceCorrente(outra.Id);

            var item = ItemConciliacao.Criar(new DateOnly(2026, 4, 9), "Tarifa", -12.90m, "X");
            var conciliacao = Domain.Conciliacao.Conciliacao.Criar(
                "extrato.csv", FormatoArquivo.Csv, Guid.NewGuid(), new DateOnly(2026, 4, 9), new DateOnly(2026, 4, 9), [item]);
            db.Conciliacoes.Add(conciliacao);
            await db.SaveChangesAsync();
            conciliacaoId = conciliacao.Id;
            itemId = item.Id;
        }

        var resposta = await CriarLancamentoAsync(client, conciliacaoId, itemId, new
        {
            descricao = "Tarifa",
            contraparteId = fixture.RecebedorId,
            formaPagamentoId = fixture.FormaPagamentoManualId,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 12.90m } }
        });

        resposta.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static Task<HttpResponseMessage> CriarLancamentoAsync(HttpClient client, Guid sessao, Guid item, object corpo) =>
        client.PostAsJsonAsync($"/api/v1/conciliacoes/{sessao}/itens/{item}/criar-lancamento", corpo);

    private static async Task<ConciliacaoDetalheResponse> ImportarAsync(HttpClient client, Guid contaBancariaId, string csv)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(contaBancariaId.ToString()), "contaBancariaId");
        form.Add(new StringContent(csv), "arquivo", "extrato.csv");
        var result = await client.PostAsync("/api/v1/conciliacoes", form);
        result.StatusCode.Should().Be(HttpStatusCode.Created, await result.Content.ReadAsStringAsync());
        return (await result.Content.ReadFromJsonAsync<ConciliacaoDetalheResponse>())!;
    }

    private async Task<Guid> LiquidarDespesaAsync(HttpClient client, FinancialFixtureSeed.FixtureIds fixture, decimal valor, string descricao)
    {
        var conta = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2026-04-04",
            recebedorId = fixture.RecebedorId,
            dataVencimento = "2026-04-20",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = valor,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor } }
        });
        conta.EnsureSuccessStatusCode();
        var contaId = (await conta.Content.ReadFromJsonAsync<IdDto>())!.Id;

        var liquidacao = await client.PostAsJsonAsync($"/api/v1/contas-pagar/{contaId}/liquidar", new
        {
            dataLiquidacao = "2026-04-07",
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = valor,
            atualizarValorConta = true
        });
        liquidacao.StatusCode.Should().Be(HttpStatusCode.OK, await liquidacao.Content.ReadAsStringAsync());

        await using var scope = factory.Services.CreateWorkspaceAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        return await db.MovimentacoesFinanceiras.AsNoTracking()
            .Where(m => m.ContaPagarId == contaId)
            .Select(m => m.Id)
            .SingleAsync();
    }

    private sealed record IdDto(Guid Id);
}
