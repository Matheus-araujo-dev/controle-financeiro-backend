using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Dashboard;
using ControleFinanceiro.Contracts.Financeiro.Faturas;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Dashboard;

/// <summary>
/// Card "A pagar" do dashboard (com a contagem, o bloco "Pendências" e o projetado): saldo em aberto
/// das obrigações que vencem até o fim do mês (vencidas inclusive), compras no cartão contadas só pela
/// fatura, cada fatura uma vez. Reproduz o caso em que o card somava as compras "Em fatura" e mostrava
/// valor com "0 contas pendentes" enquanto as pendências estavam vazias.
/// </summary>
public sealed class DashboardResumoAPagarTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private const string Mes = "2027-03";

    [Fact]
    public async Task Resumo_DeveSomarSaldoEmAbertoDoMesComFaturaUmaVez()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await ConfigurarCartaoAsync(fixture, fixture.ContaBancariaId);

        await CriarPagarAsync(client, fixture, "2027-03-10", 100m, "Luz");
        await CriarPagarAsync(client, fixture, "2027-04-10", 999m, "Conta do mês seguinte");
        var parcial = await CriarPagarAsync(client, fixture, "2027-03-15", 500m, "Aluguel pago em parte");
        (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{parcial}/liquidar", new
        {
            dataLiquidacao = "2026-12-01", contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = 200m, atualizarValorConta = false
        })).EnsureSuccessStatusCode();
        var cancelada = await CriarPagarAsync(client, fixture, "2027-03-20", 400m, "Cancelada");
        (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{cancelada}/cancelar", new { })).EnsureSuccessStatusCode();

        // Compras no cartão: a fatura de março soma 200, mas o PDF importado diz 250.
        await client.CriarCompraCartaoAsync(fixture, new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 20), 120m, "Mercado", fixture.MembroId);
        await client.CriarCompraCartaoAsync(fixture, new DateOnly(2027, 3, 2), new DateOnly(2027, 3, 20), 80m, "Farmácia", fixture.MembroId);
        await client.CriarCompraCartaoAsync(fixture, new DateOnly(2027, 3, 15), new DateOnly(2027, 4, 20), 70m, "Compra da fatura seguinte", fixture.MembroId);
        var faturaId = await ObterFaturaAsync(client, "2027-03");
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var fatura = await db.FaturasCartao.SingleAsync(f => f.Id == faturaId);
            fatura.InformarValorDocumento(250m);
            await db.SaveChangesAsync(CancellationToken.None);
        }

        var resumo = await ObterResumoAsync(client);
        resumo.TotalAPagar.Should().Be(650m, "100 da luz + 300 em aberto do aluguel + 250 da fatura; nem compras soltas, nem o mês seguinte, nem a cancelada");
        resumo.QuantidadeAPagar.Should().Be(3);
        var itens = resumo.ContasAVencer.Concat(resumo.ContasVencidas).ToList();
        itens.Should().HaveCount(3);
        itens.Should().ContainSingle(c => c.Descricao == "Luz" && c.Valor == 100m);
        itens.Should().ContainSingle(c => c.Descricao == "Aluguel pago em parte" && c.Valor == 300m, "o item mostra o saldo em aberto");
        resumo.ContasAVencer.Should().ContainSingle(c => c.TipoLancamento == "FaturaCartao" && c.Id == faturaId && c.Valor == 250m);
        resumo.SaldoProjetado.Should().Be(resumo.SaldoAtual + resumo.TotalAReceber - 650m);

        // Fechar a fatura cria a conta consolidada: a fatura passa a contar por ela, sem duplicar.
        (await client.PostAsync($"/api/v1/faturas/{faturaId}/fechar", null)).EnsureSuccessStatusCode();
        resumo = await ObterResumoAsync(client);
        resumo.TotalAPagar.Should().Be(650m);
        resumo.QuantidadeAPagar.Should().Be(3);
        resumo.ContasAVencer.Should().NotContain(c => c.TipoLancamento == "FaturaCartao");

        (await client.PostAsJsonAsync($"/api/v1/faturas/{faturaId}/pagar", new
        {
            dataPagamento = "2026-12-01", contaBancariaPagamentoId = fixture.ContaBancariaId
        })).EnsureSuccessStatusCode();
        resumo = await ObterResumoAsync(client);
        resumo.TotalAPagar.Should().Be(400m, "fatura paga sai do a pagar");
        resumo.QuantidadeAPagar.Should().Be(2);
    }

    [Fact]
    public async Task Resumo_SoComComprasNoCartao_DeveMostrarAFaturaNaContagemENasPendencias()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await ConfigurarCartaoAsync(fixture, fixture.ContaBancariaId, consolidar: false);
        await client.CriarCompraCartaoAsync(fixture, new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 20), 120m, "Mercado", fixture.MembroId);
        await client.CriarCompraCartaoAsync(fixture, new DateOnly(2027, 3, 2), new DateOnly(2027, 3, 20), 80m, "Farmácia", fixture.MembroId);

        var resumo = await ObterResumoAsync(client);

        resumo.TotalAPagar.Should().Be(200m);
        resumo.QuantidadeAPagar.Should().Be(1, "o card não pode mostrar valor com \"0 contas pendentes\"");
        resumo.ContasAVencer.Should().ContainSingle(c => c.TipoLancamento == "FaturaCartao" && c.Valor == 200m);
        resumo.ContasAVencer.Should().NotContain(c => c.TipoLancamento == "ContaPagar");
    }

    [Fact]
    public async Task Resumo_FiltroDeConta_DeveValerParaContasEFaturaSemConta()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var outraConta = await client.CriarContaBancariaAsync("Outra conta");
        await ConfigurarCartaoAsync(fixture, outraConta, consolidar: false);
        await client.CriarCompraCartaoAsync(fixture, new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 20), 120m, "Mercado", fixture.MembroId);
        await CriarPagarAsync(client, fixture, "2027-03-10", 100m, "Sem conta definida");

        var todas = await ObterResumoAsync(client);
        var filtrado = await ObterResumoAsync(client, fixture.ContaBancariaId);
        var outra = await ObterResumoAsync(client, outraConta);

        todas.TotalAPagar.Should().Be(220m);
        filtrado.TotalAPagar.Should().Be(100m, "a fatura é paga pela outra conta (conta padrão do cartão)");
        filtrado.QuantidadeAPagar.Should().Be(1);
        filtrado.ContasAVencer.Should().NotContain(c => c.TipoLancamento == "FaturaCartao");
        outra.TotalAPagar.Should().Be(220m);
        outra.QuantidadeAPagar.Should().Be(2);
    }

    [Fact]
    public async Task Resumo_AReceber_DeveUsarSaldoEmAbertoDoMesEContagem()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        await CriarReceberAsync(client, fixture, "2027-03-05", 300m, "Salário");
        await CriarReceberAsync(client, fixture, "2027-05-05", 900m, "Receita futura");
        var parcial = await CriarReceberAsync(client, fixture, "2027-03-08", 200m, "Reembolso parcial");
        (await client.PostAsJsonAsync($"/api/v1/contas-receber/{parcial}/liquidar", new
        {
            dataLiquidacao = "2026-12-01", contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = 50m, atualizarValorConta = false
        })).EnsureSuccessStatusCode();
        var cancelada = await CriarReceberAsync(client, fixture, "2027-03-09", 70m, "Cancelada");
        (await client.PostAsJsonAsync($"/api/v1/contas-receber/{cancelada}/cancelar", new { })).EnsureSuccessStatusCode();

        var resumo = await ObterResumoAsync(client);

        resumo.TotalAReceber.Should().Be(450m);
        resumo.QuantidadeAReceber.Should().Be(2);
        resumo.ContasAVencer.Should().ContainSingle(c => c.Descricao == "Reembolso parcial" && c.Valor == 150m);
        resumo.TotalAPagar.Should().Be(0m);
        resumo.QuantidadeAPagar.Should().Be(0);
    }

    [Fact]
    public async Task Resumo_VencidaDeMesAnterior_EntraNoTotalENoVencido()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        await CriarPagarAsync(client, fixture, "2026-06-10", 80m, "Atrasada");
        await CriarPagarAsync(client, fixture, "2027-03-10", 100m, "Do mês");

        var resumo = await ObterResumoAsync(client);

        resumo.TotalAPagar.Should().Be(180m, "a vencida continua devida");
        resumo.TotalAPagarVencido.Should().Be(80m);
        resumo.QuantidadeVencidas.Should().Be(1);
        resumo.QuantidadeAPagarVencidas.Should().Be(1);
        resumo.QuantidadeAReceberVencidas.Should().Be(0);
        resumo.QuantidadeAVencer.Should().Be(1);
        resumo.ContasVencidas.Should().ContainSingle(c => c.Descricao == "Atrasada" && c.StatusCodigo == "VENCIDA");
        resumo.ContasAVencer.Should().ContainSingle(c => c.Descricao == "Do mês");
    }

    private async Task ConfigurarCartaoAsync(FinancialFixtureSeed.FixtureIds fixture, Guid contaPagamento, bool consolidar = true)
    {
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var cartao = await db.Cartoes.SingleAsync(c => c.Id == fixture.CartaoId);
        cartao.Atualizar(cartao.Nome, cartao.Bandeira, cartao.NumeroFinal, 10, 20,
            contaPagamento, 5000m, true,
            recebedorPadraoFaturaId: consolidar ? fixture.RecebedorId : null,
            formaPagamentoPadraoFaturaId: consolidar ? fixture.FormaPagamentoManualId : null);
        await db.SaveChangesAsync(CancellationToken.None);
    }

    private static async Task<Guid> ObterFaturaAsync(HttpClient client, string competencia)
    {
        var faturas = await client.GetFromJsonAsync<FaturaListResponse>("/api/v1/faturas");
        return faturas!.Items.Single(f => f.Competencia == competencia).Id;
    }

    private static async Task<DashboardResumoResponse> ObterResumoAsync(HttpClient client, Guid? contaBancariaId = null)
    {
        var url = $"/api/v1/dashboard/resumo?mesReferencia={Mes}" +
                  (contaBancariaId.HasValue ? $"&contaBancariaIds={contaBancariaId}" : string.Empty);
        return await client.ObterAsync<DashboardResumoResponse>(url);
    }

    private static async Task<Guid> CriarPagarAsync(
        HttpClient client, FinancialFixtureSeed.FixtureIds fixture, string vencimento, decimal valor, string descricao)
    {
        var data = DateOnly.Parse(vencimento);
        return (await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(
            fixture, valor, data.AddDays(-5), data, descricao))).Id;
    }

    private static async Task<Guid> CriarReceberAsync(
        HttpClient client, FinancialFixtureSeed.FixtureIds fixture, string vencimento, decimal valor, string descricao)
    {
        var data = DateOnly.Parse(vencimento);
        var resposta = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = data.AddDays(-5).ToString("yyyy-MM-dd"),
            pagadorId = fixture.PagadorId,
            dataVencimento = vencimento,
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = valor,
            valorDesconto = 0m, valorJuros = 0m, valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor } }
        });
        return (await resposta.LerAsync<IdResposta>()).Id;
    }

    private sealed record IdResposta(Guid Id);
}
