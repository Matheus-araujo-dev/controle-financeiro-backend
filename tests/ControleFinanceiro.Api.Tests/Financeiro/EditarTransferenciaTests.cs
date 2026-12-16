using System.Text.Json.Nodes;
using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Contracts.Financeiro.Transferencias;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>Edição de transferência entre contas pela movimentação (PUT /movimentacoes/{id}/transferencia).</summary>
public sealed class EditarTransferenciaTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private sealed record Detalhe(Guid Id, DateOnly DataMovimentacao, string Tipo, decimal Valor, Guid? ContaBancariaId, string? Observacao, Guid? TransferenciaId, bool PodeEditar);

    private sealed record Pernas(Guid TransferenciaId, Guid SaidaId, Guid EntradaId);

    private async Task<Pernas> CriarTransferenciaAsync(HttpClient client, Guid origem, Guid destino, decimal valor, string data)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/transferencias", new
        {
            contaBancariaOrigemId = origem,
            contaBancariaDestinoId = destino,
            valor,
            dataTransferencia = data,
            descricao = "Original"
        });
        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
        var tf = (await resp.Content.ReadFromJsonAsync<TransferenciaResumoResponse>())!;

        await using var scope = factory.Services.CreateWorkspaceAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var pernas = await db.MovimentacoesFinanceiras.AsNoTracking().Where(m => m.TransferenciaId == tf.Id).ToListAsync();
        return new Pernas(tf.Id,
            pernas.Single(p => p.Tipo == TipoMovimentacao.Saida).Id,
            pernas.Single(p => p.Tipo == TipoMovimentacao.Entrada).Id);
    }

    private static Task<HttpResponseMessage> EditarAsync(HttpClient client, Guid movimentacaoId, object body) =>
        client.PutAsJsonAsync($"/api/v1/movimentacoes/{movimentacaoId}/transferencia", body);

    [Fact]
    public async Task Editar_PelaEntrada_DeveAtualizarAsDuasPernasEATransferencia()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var a = await client.CriarContaBancariaAsync("Conta A", saldoInicial: 1000m);
        var b = await client.CriarContaBancariaAsync("Conta B", saldoInicial: 1000m);
        var c = await client.CriarContaBancariaAsync("Conta C", saldoInicial: 1000m);
        var pernas = await CriarTransferenciaAsync(client, a, b, 100m, "2026-06-10");

        var antes = await client.GetFromJsonAsync<Detalhe>($"/api/v1/movimentacoes/{pernas.SaidaId}");
        antes!.PodeEditar.Should().BeTrue();
        antes.TransferenciaId.Should().Be(pernas.TransferenciaId);

        var resp = await EditarAsync(client, pernas.EntradaId, new
        {
            data = "2026-06-12",
            valor = 250.555m,
            contaBancariaOrigemId = c,
            contaBancariaDestinoId = a,
            observacao = "  Corrigida  "
        });
        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        var detalhe = (await resp.Content.ReadFromJsonAsync<Detalhe>())!;
        detalhe.Id.Should().Be(pernas.EntradaId);
        detalhe.Valor.Should().Be(250.56m);
        detalhe.DataMovimentacao.Should().Be(new DateOnly(2026, 6, 12));
        detalhe.ContaBancariaId.Should().Be(a);
        detalhe.Observacao.Should().Be("Corrigida");
        detalhe.PodeEditar.Should().BeTrue();

        await using var scope = factory.Services.CreateWorkspaceAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var saida = await db.MovimentacoesFinanceiras.AsNoTracking().SingleAsync(m => m.Id == pernas.SaidaId);
        saida.ContaBancariaId.Should().Be(c);
        saida.Valor.Should().Be(250.56m);
        saida.DataMovimentacao.Should().Be(new DateOnly(2026, 6, 12));
        var tf = await db.Transferencias.AsNoTracking().SingleAsync(t => t.Id == pernas.TransferenciaId);
        tf.ContaBancariaOrigemId.Should().Be(c);
        tf.ContaBancariaDestinoId.Should().Be(a);
        tf.Valor.Should().Be(250.56m);
        tf.DataTransferencia.Should().Be(new DateOnly(2026, 6, 12));
        tf.Descricao.Should().Be("Corrigida");
    }

    [Fact]
    public async Task Editar_ComDadosInvalidos_DeveRetornar400Ou404()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var a = await client.CriarContaBancariaAsync("Conta A", saldoInicial: 1000m);
        var b = await client.CriarContaBancariaAsync("Conta B", saldoInicial: 1000m);
        var pernas = await CriarTransferenciaAsync(client, a, b, 100m, "2026-06-10");

        (await EditarAsync(client, pernas.SaidaId, new { data = "2026-06-10", valor = 10m, contaBancariaOrigemId = a, contaBancariaDestinoId = a }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await EditarAsync(client, pernas.SaidaId, new { data = "2026-06-10", valor = 0m, contaBancariaOrigemId = a, contaBancariaDestinoId = b }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await EditarAsync(client, pernas.SaidaId, new { data = "2026-06-10", valor = 10m, contaBancariaOrigemId = Guid.NewGuid(), contaBancariaDestinoId = b }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await EditarAsync(client, pernas.SaidaId, new { data = "2026-06-10", valor = 10m, contaBancariaOrigemId = a, contaBancariaDestinoId = Guid.NewGuid() }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await EditarAsync(client, Guid.NewGuid(), new { data = "2026-06-10", valor = 10m, contaBancariaOrigemId = a, contaBancariaDestinoId = b }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Editar_TransferenciaCancelada_DeveSerRecusada()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var a = await client.CriarContaBancariaAsync("Conta A", saldoInicial: 1000m);
        var b = await client.CriarContaBancariaAsync("Conta B", saldoInicial: 1000m);
        var pernas = await CriarTransferenciaAsync(client, a, b, 100m, "2026-06-10");
        (await client.PostAsync($"/api/v1/transferencias/{pernas.TransferenciaId}/cancelar", null)).EnsureSuccessStatusCode();

        var detalhe = await client.GetFromJsonAsync<Detalhe>($"/api/v1/movimentacoes/{pernas.SaidaId}");
        detalhe!.PodeEditar.Should().BeFalse();

        var resp = await EditarAsync(client, pernas.SaidaId, new { data = "2026-06-10", valor = 10m, contaBancariaOrigemId = a, contaBancariaDestinoId = b });
        resp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await resp.Content.ReadAsStringAsync()).Should().Contain("cancelada");
    }

    [Fact]
    public async Task Editar_MovimentacaoDeContaAPagar_DeveSerRecusadaComMensagemDeEstorno()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var movimentacaoId = await LiquidarDespesaAsync(client, fixture, 50m);
        var outra = await client.CriarContaBancariaAsync("Outra", saldoInicial: 0m);

        var detalhe = await client.GetFromJsonAsync<Detalhe>($"/api/v1/movimentacoes/{movimentacaoId}");
        detalhe!.PodeEditar.Should().BeFalse();
        detalhe.TransferenciaId.Should().BeNull();

        var resp = await EditarAsync(client, movimentacaoId,
            new { data = "2026-04-07", valor = 10m, contaBancariaOrigemId = fixture.ContaBancariaId, contaBancariaDestinoId = outra });
        resp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await resp.Content.ReadAsStringAsync()).Should().Contain("use o estorno");
    }

    [Fact]
    public async Task Editar_ComMesFechado_NaDataAntigaOuNaNova_DeveSerRecusada()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var a = await client.CriarContaBancariaAsync("Conta A", saldoInicial: 1000m);
        var b = await client.CriarContaBancariaAsync("Conta B", saldoInicial: 1000m);
        var naoFechada = await CriarTransferenciaAsync(client, a, b, 100m, "2020-03-10");

        var fechar = await client.PostAsync("/api/v1/fechamentos/2020-02/fechar", null);
        fechar.StatusCode.Should().Be(HttpStatusCode.OK, await fechar.Content.ReadAsStringAsync());

        // Data nova em mês fechado.
        var paraFechado = await EditarAsync(client, naoFechada.SaidaId,
            new { data = "2020-02-15", valor = 100m, contaBancariaOrigemId = a, contaBancariaDestinoId = b });
        paraFechado.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await paraFechado.Content.ReadAsStringAsync()).Should().Contain("2020-02");

        // Data antiga em mês fechado.
        var fechar3 = await client.PostAsync("/api/v1/fechamentos/2020-03/fechar", null);
        fechar3.StatusCode.Should().Be(HttpStatusCode.OK, await fechar3.Content.ReadAsStringAsync());
        (await client.GetFromJsonAsync<Detalhe>($"/api/v1/movimentacoes/{naoFechada.EntradaId}"))!
            .PodeEditar.Should().BeFalse();
        var deFechado = await EditarAsync(client, naoFechada.SaidaId,
            new { data = "2026-06-15", valor = 100m, contaBancariaOrigemId = a, contaBancariaDestinoId = b });
        deFechado.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await deFechado.Content.ReadAsStringAsync()).Should().Contain("2020-03");
    }

    [Fact]
    public async Task Editar_TransferenciaConciliada_DeveSerRecusada()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var a = await client.CriarContaBancariaAsync("Conta A", saldoInicial: 1000m);
        var b = await client.CriarContaBancariaAsync("Conta B", saldoInicial: 1000m);
        var pernas = await CriarTransferenciaAsync(client, a, b, 10.50m, "2026-04-07");

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(a.ToString()), "contaBancariaId");
        form.Add(new StringContent("Data;Descricao;Valor;Documento\n07/04/2026;Transf;-10,50;1\n"), "arquivo", "extrato.csv");
        var importar = await client.PostAsync("/api/v1/conciliacoes", form);
        importar.StatusCode.Should().Be(HttpStatusCode.Created, await importar.Content.ReadAsStringAsync());
        var sessao = (await importar.Content.ReadFromJsonAsync<ConciliacaoDetalheResponse>())!;
        var item = sessao.Itens.Single();
        (await client.PatchAsJsonAsync($"/api/v1/conciliacoes/{sessao.Id}/itens/{item.Id}/conciliar", new { movimentacaoId = pernas.SaidaId }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await client.GetFromJsonAsync<Detalhe>($"/api/v1/movimentacoes/{pernas.EntradaId}"))!
            .PodeEditar.Should().BeFalse();
        var resp = await EditarAsync(client, pernas.EntradaId,
            new { data = "2026-04-07", valor = 20m, contaBancariaOrigemId = a, contaBancariaDestinoId = b });
        resp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await resp.Content.ReadAsStringAsync()).Should().Contain("conciliada");
    }

    [Fact]
    public async Task CriarECancelar_ComMesFechado_DevemSerRecusados()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var a = await client.CriarContaBancariaAsync("Conta A", saldoInicial: 1000m);
        var b = await client.CriarContaBancariaAsync("Conta B", saldoInicial: 1000m);
        var existente = await CriarTransferenciaAsync(client, a, b, 50m, "2020-05-10");
        (await client.PostAsync("/api/v1/fechamentos/2020-05/fechar", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var nova = await client.PostAsJsonAsync("/api/v1/transferencias", new
        {
            contaBancariaOrigemId = a, contaBancariaDestinoId = b, valor = 10m, dataTransferencia = "2020-05-20"
        });
        nova.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await nova.Content.ReadAsStringAsync()).Should().Contain("2020-05");

        var cancelar = await client.PostAsync($"/api/v1/transferencias/{existente.TransferenciaId}/cancelar", null);
        cancelar.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await cancelar.Content.ReadAsStringAsync()).Should().Contain("2020-05");
    }

    [Fact]
    public async Task Cancelar_TransferenciaConciliada_DeveSerRecusado_EConciliacaoEmContaInativaTambem()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var a = await client.CriarContaBancariaAsync("Conta A", saldoInicial: 1000m);
        var b = await client.CriarContaBancariaAsync("Conta B", saldoInicial: 1000m);
        var pernas = await CriarTransferenciaAsync(client, a, b, 10.50m, "2026-04-07");

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(a.ToString()), "contaBancariaId");
        form.Add(new StringContent("Data;Descricao;Valor;Documento\n07/04/2026;Transf;-10,50;1\n"), "arquivo", "extrato.csv");
        var importar = await client.PostAsync("/api/v1/conciliacoes", form);
        importar.StatusCode.Should().Be(HttpStatusCode.Created, await importar.Content.ReadAsStringAsync());
        var sessao = (await importar.Content.ReadFromJsonAsync<ConciliacaoDetalheResponse>())!;
        (await client.PatchAsJsonAsync($"/api/v1/conciliacoes/{sessao.Id}/itens/{sessao.Itens.Single().Id}/conciliar", new { movimentacaoId = pernas.SaidaId }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var cancelar = await client.PostAsync($"/api/v1/transferencias/{pernas.TransferenciaId}/cancelar", null);
        cancelar.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await cancelar.Content.ReadAsStringAsync()).Should().Contain("conciliada");

        // Conta inativa não inicia conciliação (a tela só oferece ativas; API e MCP seguem a mesma regra).
        var detalhe = await client.GetFromJsonAsync<JsonObject>($"/api/v1/contas-bancarias/{b}");
        detalhe!["ativo"] = false;
        (await client.PutAsJsonAsync($"/api/v1/contas-bancarias/{b}", detalhe)).EnsureSuccessStatusCode();
        using var form2 = new MultipartFormDataContent();
        form2.Add(new StringContent(b.ToString()), "contaBancariaId");
        form2.Add(new StringContent("Data;Descricao;Valor;Documento\n07/04/2026;X;10,50;1\n"), "arquivo", "extrato.csv");
        var inativa = await client.PostAsync("/api/v1/conciliacoes", form2);
        inativa.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await inativa.Content.ReadAsStringAsync()).Should().Contain("inativa");
    }

    private async Task<Guid> LiquidarDespesaAsync(HttpClient client, FinancialFixtureSeed.FixtureIds fixture, decimal valor)
    {
        var conta = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2026-04-01",
            recebedorId = fixture.RecebedorId,
            dataVencimento = "2026-04-20",
            formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = valor,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Despesa editar transf",
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor } }
        });
        conta.EnsureSuccessStatusCode();
        var contaId = (await conta.Content.ReadFromJsonAsync<IdDto>())!.Id;
        (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{contaId}/liquidar", new
        {
            dataLiquidacao = "2026-04-07",
            contaBancariaId = fixture.ContaBancariaId,
            valorLiquidacao = valor,
            atualizarValorConta = true
        })).EnsureSuccessStatusCode();

        await using var scope = factory.Services.CreateWorkspaceAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        return await db.MovimentacoesFinanceiras.AsNoTracking().Where(m => m.ContaPagarId == contaId).Select(m => m.Id).SingleAsync();
    }

    private sealed record IdDto(Guid Id);
}
