using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Cadastros.ContasBancarias;
using ControleFinanceiro.Contracts.Financeiro.Movimentacoes;
using ControleFinanceiro.Contracts.Financeiro.Transferencias;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>Responsável da conta bancária, vínculo entre pernas de transferência e responsável no extrato.</summary>
public sealed class TransferenciaResponsavelTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private sealed record IdResp(Guid Id);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static async Task<T> GetAsync<T>(HttpClient client, string url)
    {
        var resp = await client.GetAsync(url);
        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        return (await resp.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private static async Task<Guid> CriarPessoaAsync(HttpClient client, string nome)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/pessoas", new { nome, tipoPessoa = "Fisica" });
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<IdResp>())!.Id;
    }

    private static async Task<ContaBancariaDetalheResponse> CriarContaAsync(HttpClient client, string nome, Guid? responsavel)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/contas-bancarias", new CriarContaBancariaRequest(
            nome, "Banco", null, null, null, 1000m, new DateOnly(2026, 1, 1), null, true, ResponsavelPessoaId: responsavel));
        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
        return (await resp.Content.ReadFromJsonAsync<ContaBancariaDetalheResponse>(Json))!;
    }

    private async Task<(Guid Saida, Guid Entrada, Guid TransferenciaId)> TransferirAsync(HttpClient client, Guid origem, Guid destino)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/transferencias", new
        {
            contaBancariaOrigemId = origem,
            contaBancariaDestinoId = destino,
            valor = 50m,
            dataTransferencia = "2026-06-10",
            descricao = "Tf"
        });
        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
        var tf = (await resp.Content.ReadFromJsonAsync<TransferenciaResumoResponse>(Json))!;
        await using var scope = factory.Services.CreateWorkspaceAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var pernas = await db.MovimentacoesFinanceiras.AsNoTracking().Where(m => m.TransferenciaId == tf.Id).ToListAsync();
        return (pernas.Single(p => p.Tipo == TipoMovimentacao.Saida).Id, pernas.Single(p => p.Tipo == TipoMovimentacao.Entrada).Id, tf.Id);
    }

    [Fact]
    public async Task ContaBancaria_Responsavel_DeveSerGravadoValidadoELimpo()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var ana = await CriarPessoaAsync(client, "Ana");
        var bruno = await CriarPessoaAsync(client, "Bruno");

        var conta = await CriarContaAsync(client, "Conta Ana", ana);
        conta.ResponsavelPessoaId.Should().Be(ana);
        conta.ResponsavelNome.Should().Be("Ana");

        var lista = await GetAsync<ContaBancariaListResponse>(client, "/api/v1/contas-bancarias");
        lista!.Items.Single(x => x.Id == conta.Id).ResponsavelNome.Should().Be("Ana");

        var invalida = await client.PostAsJsonAsync("/api/v1/contas-bancarias", new CriarContaBancariaRequest(
            "Outra", "Banco", null, null, null, 0m, new DateOnly(2026, 1, 1), null, true, ResponsavelPessoaId: Guid.NewGuid()));
        invalida.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var atualizar = await client.PutAsJsonAsync($"/api/v1/contas-bancarias/{conta.Id}", new AtualizarContaBancariaRequest(
            "Conta Ana", "Banco", null, null, null, 1000m, new DateOnly(2026, 1, 1), null, true, ResponsavelPessoaId: bruno));
        atualizar.StatusCode.Should().Be(HttpStatusCode.OK, await atualizar.Content.ReadAsStringAsync());
        (await atualizar.Content.ReadFromJsonAsync<ContaBancariaDetalheResponse>(Json))!.ResponsavelNome.Should().Be("Bruno");

        var invalidaUpd = await client.PutAsJsonAsync($"/api/v1/contas-bancarias/{conta.Id}", new AtualizarContaBancariaRequest(
            "Conta Ana", "Banco", null, null, null, 1000m, new DateOnly(2026, 1, 1), null, true, ResponsavelPessoaId: Guid.NewGuid()));
        invalidaUpd.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var limpar = await client.PutAsJsonAsync($"/api/v1/contas-bancarias/{conta.Id}", new AtualizarContaBancariaRequest(
            "Conta Ana", "Banco", null, null, null, 1000m, new DateOnly(2026, 1, 1), null, true, ResponsavelPessoaId: null));
        var limpa = (await limpar.Content.ReadFromJsonAsync<ContaBancariaDetalheResponse>(Json))!;
        limpa.ResponsavelPessoaId.Should().BeNull();
        limpa.ResponsavelNome.Should().BeNull();
    }

    [Fact]
    public async Task Transferencia_DetalheEExtrato_DevemTrazerVinculoEResponsavelDaConta()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var ana = await CriarPessoaAsync(client, "Ana");
        var bruno = await CriarPessoaAsync(client, "Bruno");
        var origem = await CriarContaAsync(client, "Conta Ana", ana);
        var destino = await CriarContaAsync(client, "Conta Bruno", bruno);
        var (saida, entrada, tfId) = await TransferirAsync(client, origem.Id, destino.Id);

        var detSaida = await GetAsync<MovimentacaoDetalheResponse>(client, $"/api/v1/movimentacoes/{saida}");
        detSaida.TransferenciaId.Should().Be(tfId);
        detSaida.ContaBancariaOrigemId.Should().Be(origem.Id);
        detSaida.ContaBancariaOrigemNome.Should().Be("Conta Ana");
        detSaida.ContaBancariaDestinoId.Should().Be(destino.Id);
        detSaida.ContaBancariaDestinoNome.Should().Be("Conta Bruno");
        detSaida.MovimentacaoVinculadaId.Should().Be(entrada);
        detSaida.MovimentacaoVinculadaTipo.Should().Be(TipoMovimentacaoResponse.Entrada);
        detSaida.MovimentacaoVinculadaContaBancariaNome.Should().Be("Conta Bruno");
        detSaida.ResponsavelId.Should().Be(ana);
        detSaida.ResponsavelNome.Should().Be("Ana");

        var detEntrada = await GetAsync<MovimentacaoDetalheResponse>(client, $"/api/v1/movimentacoes/{entrada}");
        detEntrada.MovimentacaoVinculadaId.Should().Be(saida);
        detEntrada.ResponsavelNome.Should().Be("Bruno");

        var lista = await GetAsync<MovimentacaoListResponse>(client, "/api/v1/movimentacoes?pageSize=50");
        var itemSaida = lista.Items.Single(x => x.Id == saida);
        itemSaida.ResponsavelNome.Should().Be("Ana");
        itemSaida.ResponsavelId.Should().Be(ana);
        itemSaida.TransferenciaId.Should().Be(tfId);
        lista.Items.Single(x => x.Id == entrada).ResponsavelNome.Should().Be("Bruno");

        var filtrada = await GetAsync<MovimentacaoListResponse>(client, $"/api/v1/movimentacoes?responsavelIds={bruno}");
        filtrada.Items.Select(x => x.Id).Should().BeEquivalentTo([entrada]);
        filtrada.Summary.TotalRegistros.Should().Be(1);

        var ordenada = await GetAsync<MovimentacaoListResponse>(client, "/api/v1/movimentacoes?sortBy=responsavelNome&sortDirection=Desc");
        ordenada.Items.First().ResponsavelNome.Should().Be("Bruno");
    }

    [Fact]
    public async Task Movimentacao_SemTransferencia_DeveTrazerResponsavelDoLancamentoESemVinculo()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var cp = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2026-04-04", recebedorId = fixture.RecebedorId, pagadorId = fixture.MembroId,
            dataVencimento = "2026-04-20", formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 81m, valorDesconto = 0m, valorJuros = 0m, valorMulta = 0m, quantidadeParcelas = 1,
            descricao = "Saída", rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 81m } }
        });
        cp.EnsureSuccessStatusCode();
        var cpId = (await cp.Content.ReadFromJsonAsync<IdResp>())!.Id;
        (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{cpId}/liquidar", new
        {
            dataLiquidacao = "2026-04-07", contaBancariaId = fixture.ContaBancariaId, valorLiquidacao = 81m, atualizarValorConta = true
        })).EnsureSuccessStatusCode();

        var cr = await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = "2026-04-04", pagadorId = fixture.PagadorId, recebedorId = fixture.MembroId,
            dataVencimento = "2026-04-25", formaPagamentoId = fixture.FormaPagamentoManualId,
            valorOriginal = 200m, valorDesconto = 0m, valorJuros = 0m, valorMulta = 0m, quantidadeParcelas = 1,
            descricao = "Entrada", rateios = new[] { new { contaGerencialId = fixture.ContaGerencialReceitaId, valor = 200m } }
        });
        cr.EnsureSuccessStatusCode();
        var crId = (await cr.Content.ReadFromJsonAsync<IdResp>())!.Id;
        (await client.PostAsJsonAsync($"/api/v1/contas-receber/{crId}/liquidar", new
        {
            dataLiquidacao = "2026-04-08", contaBancariaId = fixture.ContaBancariaId, valorLiquidacao = 200m, atualizarValorConta = true
        })).EnsureSuccessStatusCode();

        var lista = await GetAsync<MovimentacaoListResponse>(client, "/api/v1/movimentacoes?pageSize=50");
        lista.Items.Should().HaveCount(2);
        lista.Items.Should().OnlyContain(x => x.ResponsavelId == fixture.MembroId && x.TransferenciaId == null);

        foreach (var item in lista.Items)
        {
            var det = await GetAsync<MovimentacaoDetalheResponse>(client, $"/api/v1/movimentacoes/{item.Id}");
            det.ResponsavelId.Should().Be(fixture.MembroId);
            det.ResponsavelNome.Should().Be("Membro Fase 3");
            det.MovimentacaoVinculadaId.Should().BeNull();
            det.ContaBancariaOrigemId.Should().BeNull();
        }

        var semResp = await CriarContaAsync(client, "Conta Sem Resp", null);
        var dest = await CriarContaAsync(client, "Conta Dest", null);
        var (saida, _, _) = await TransferirAsync(client, semResp.Id, dest.Id);
        var detTf = await GetAsync<MovimentacaoDetalheResponse>(client, $"/api/v1/movimentacoes/{saida}");
        detTf.ResponsavelNome.Should().BeNull();
        detTf.ContaBancariaOrigemNome.Should().Be("Conta Sem Resp");
    }
}
