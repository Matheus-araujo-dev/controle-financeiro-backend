using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Lixeira;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Lote;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Lote;

public sealed class LoteLixeiraDesfazerTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private static ItemLoteRequest CriarPessoa(string nome, string? cpf = null) =>
        new("criar", null, JsonSerializer.SerializeToElement(
            new CriarPessoaRequest(nome, PessoaTipo.Fisica, cpf, null, null, null, []), ApiTestClient.Json));

    private static async Task<LoteResponse> LoteAsync(HttpClient client, string recurso, LoteRequest request, bool simular = false) =>
        await (await client.EnviarAsync($"/api/v1/{recurso}/lote{(simular ? "?simular=true" : string.Empty)}", request)).LerAsync<LoteResponse>();

    private async Task<int> ContarPessoasAsync(string nome)
    {
        using var scope = factory.Services.CreateWorkspaceScope();
        return await scope.ServiceProvider.GetRequiredService<IAppDbContext>().Pessoas.CountAsync(p => p.Nome == nome);
    }

    [Fact]
    public async Task Lote_Simulacao_MostraPreviaPorItemSemGravar()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();

        var previa = await LoteAsync(client, "pessoas", new LoteRequest([CriarPessoa("Lote Ok"), CriarPessoa("")]), simular: true);

        previa.Simulado.Should().BeTrue();
        previa.Ok.Should().Be(1);
        previa.Recusados.Should().Be(1);
        previa.Itens[1].Status.Should().Be("recusado");
        previa.Itens[1].Motivo.Should().NotBeNullOrWhiteSpace();
        previa.OperacaoId.Should().BeNull();
        (await ContarPessoasAsync("Lote Ok")).Should().Be(0);
    }

    [Fact]
    public async Task Lote_Execucao_PulaRecusadosEDevolveOperacaoQueDesfazOLoteInteiro()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();

        var resultado = await LoteAsync(client, "pessoas",
            new LoteRequest([CriarPessoa("Lote A"), CriarPessoa(""), CriarPessoa("Lote B"), new ItemLoteRequest("voar", Guid.NewGuid())]));

        resultado.Simulado.Should().BeFalse();
        resultado.Ok.Should().Be(2);
        resultado.Recusados.Should().Be(2);
        resultado.Itens[0].Id.Should().NotBeNull();
        resultado.OperacaoId.Should().NotBeNull();
        (await ContarPessoasAsync("Lote A")).Should().Be(1);

        var desfazer = await client.PostAsync($"/api/v1/operacoes/{resultado.OperacaoId}/desfazer", null);
        desfazer.StatusCode.Should().Be(HttpStatusCode.OK, await desfazer.Content.ReadAsStringAsync());
        (await ContarPessoasAsync("Lote A")).Should().Be(0);
        (await ContarPessoasAsync("Lote B")).Should().Be(0);

        var deNovo = await client.PostAsync($"/api/v1/operacoes/{resultado.OperacaoId}/desfazer", null);
        deNovo.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Lote_Atomico_ComItemRecusado_NaoGravaNada()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();

        var resultado = await LoteAsync(client, "pessoas", new LoteRequest([CriarPessoa("Atomico A"), CriarPessoa("")], Atomico: true));

        resultado.Ok.Should().Be(0);
        resultado.Itens.Should().OnlyContain(i => i.Status == "recusado");
        resultado.OperacaoId.Should().BeNull();
        (await ContarPessoasAsync("Atomico A")).Should().Be(0);
    }

    [Fact]
    public async Task Lote_AcimaDoLimite_Recusa400()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var itens = Enumerable.Range(0, 501).Select(i => CriarPessoa($"P{i}")).ToList();

        var resposta = await client.EnviarAsync("/api/v1/pessoas/lote", new LoteRequest(itens));

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Edicao_DevolveOperacaoId_EDesfazerVoltaOsValores_RecusaSeMudouDepois()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var criada = await (await client.EnviarAsync("/api/v1/pessoas",
            new CriarPessoaRequest("Original", PessoaTipo.Fisica, null, null, null, null, []))).LerAsync<PessoaDetalheResponse>();

        var editar = await client.PutAsJsonAsync($"/api/v1/pessoas/{criada.Id}",
            new AtualizarPessoaRequest("Editada", PessoaTipo.Fisica, null, null, null, null, []), ApiTestClient.Json);
        editar.EnsureSuccessStatusCode();
        var operacao = editar.Headers.GetValues("X-Operacao-Id").Single();

        (await client.PostAsync($"/api/v1/operacoes/{operacao}/desfazer", null)).EnsureSuccessStatusCode();
        (await client.ObterAsync<PessoaDetalheResponse>($"/api/v1/pessoas/{criada.Id}")).Nome.Should().Be("Original");

        var editar2 = await client.PutAsJsonAsync($"/api/v1/pessoas/{criada.Id}",
            new AtualizarPessoaRequest("Segunda", PessoaTipo.Fisica, null, null, null, null, []), ApiTestClient.Json);
        var operacao2 = editar2.Headers.GetValues("X-Operacao-Id").Single();
        (await client.PutAsJsonAsync($"/api/v1/pessoas/{criada.Id}",
            new AtualizarPessoaRequest("Terceira", PessoaTipo.Fisica, null, null, null, null, []), ApiTestClient.Json)).EnsureSuccessStatusCode();

        var recusa = await client.PostAsync($"/api/v1/operacoes/{operacao2}/desfazer", null);
        recusa.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await recusa.Content.ReadAsStringAsync()).Should().Contain("alterado depois");
    }

    [Fact]
    public async Task ExcluirContaPagar_VaiParaLixeira_SomeDasConsultas_ERestaura()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var hoje = DatasNegocio.Hoje;
        var conta = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(fixture, 80m, hoje, hoje.AddDays(5), "Conta Lixeira"));

        (await client.DeleteAsync($"/api/v1/contas-pagar/{conta.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await client.GetAsync($"/api/v1/contas-pagar/{conta.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var lixeira = await client.ObterAsync<LixeiraListResponse>("/api/v1/lixeira?tipo=conta_pagar");
        var item = lixeira.Itens.Single(i => i.Id == conta.Id);
        item.DiasRestantes.Should().BeInRange(29, 30);
        item.Descricao.Should().Be("Conta Lixeira");

        var restaurar = await (await client.EnviarAsync("/api/v1/lixeira/restaurar",
            new RestaurarLixeiraRequest([new ItemRestaurarRequest("conta_pagar", conta.Id)]))).LerAsync<LoteResponse>();
        restaurar.Ok.Should().Be(1);
        (await client.GetAsync($"/api/v1/contas-pagar/{conta.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.ObterAsync<LixeiraListResponse>("/api/v1/lixeira")).Itens.Should().NotContain(i => i.Id == conta.Id);
    }

    [Fact]
    public async Task ExcluirPeloLote_DesfazerRestauraDaLixeira()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var hoje = DatasNegocio.Hoje;
        var a = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(fixture, 10m, hoje, hoje.AddDays(5), "A"));
        var b = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(fixture, 20m, hoje, hoje.AddDays(5), "B"));

        var lote = await LoteAsync(client, "contas-pagar", new LoteRequest([new("excluir", a.Id), new("excluir", b.Id)]));
        lote.Ok.Should().Be(2);
        (await client.GetAsync($"/api/v1/contas-pagar/{a.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var desfazer = await client.PostAsync($"/api/v1/operacoes/{lote.OperacaoId}/desfazer", null);
        desfazer.StatusCode.Should().Be(HttpStatusCode.OK, await desfazer.Content.ReadAsStringAsync());
        (await client.GetAsync($"/api/v1/contas-pagar/{a.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync($"/api/v1/contas-pagar/{b.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AlterarCategoriaEmLote_TrocaORateio()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var hoje = DatasNegocio.Hoje;
        var conta = await client.CriarContaPagarAsync(ApiTestClient.NovaContaPagar(fixture, 30m, hoje, hoje.AddDays(5), "Recategorizar"));

        var lote = await LoteAsync(client, "contas-pagar", new LoteRequest([new("alterar_categoria", conta.Id,
            JsonSerializer.SerializeToElement(new { contaGerencialId = fixture.ContaGerencialAdministrativaId }))]));

        lote.Ok.Should().Be(1, string.Join(" | ", lote.Itens.Select(i => i.Motivo)));
        var detalhe = await client.ObterAsync<ControleFinanceiro.Contracts.Financeiro.ContasPagar.ContaPagarDetalheResponse>($"/api/v1/contas-pagar/{conta.Id}");
        detalhe.Rateios.Single().ContaGerencialId.Should().Be(fixture.ContaGerencialAdministrativaId);
    }

    [Fact]
    public async Task ItemDeFatura_ExcluirRecalculaFatura_ERestaurarDevolve()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var hoje = DatasNegocio.Hoje;
        var compra1 = await client.CriarCompraCartaoAsync(fixture, hoje, hoje.AddDays(30), 100m, "Compra 1", fixture.PagadorId);
        await client.CriarCompraCartaoAsync(fixture, hoje, hoje.AddDays(30), 50m, "Compra 2", fixture.PagadorId);

        async Task<decimal> TotalAsync()
        {
            using var scope = factory.Services.CreateWorkspaceScope();
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            return await db.FaturasCartao.Where(f => f.CartaoId == fixture.CartaoId).SumAsync(f => f.ValorTotal);
        }

        (await TotalAsync()).Should().Be(150m);
        (await client.DeleteAsync($"/api/v1/contas-pagar/{compra1}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await TotalAsync()).Should().Be(50m);

        var restaurar = await (await client.EnviarAsync("/api/v1/lixeira/restaurar",
            new RestaurarLixeiraRequest([new ItemRestaurarRequest("item_fatura", compra1)]))).LerAsync<LoteResponse>();
        restaurar.Ok.Should().Be(1, restaurar.Itens[0].Motivo);
        (await TotalAsync()).Should().Be(150m);
    }

    [Fact]
    public async Task ExcluirRecorrencia_LevaOcorrenciasFuturas_ERestaurarDevolveTodas()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var hoje = DatasNegocio.Hoje;
        var recorrencia = new RecorrenciaConfigRequest(ControleFinanceiro.Contracts.Financeiro.Common.TipoPeriodicidadeRecorrencia.Mensal, ControleFinanceiro.Contracts.Financeiro.Common.TipoDiaRecorrencia.DiaFixo,
            Math.Min(28, hoje.AddDays(1).Day), hoje, hoje.AddMonths(3), true, null);
        var conta = await client.CriarContaPagarAsync(
            ApiTestClient.NovaContaPagar(fixture, 40m, hoje, hoje.AddDays(1), "Assinatura", recorrencia: recorrencia));

        Guid regraId;
        int ocorrencias;
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            regraId = (await db.ContasPagar.Where(c => c.Id == conta.Id).Select(c => c.RegraRecorrenciaId).SingleAsync())!.Value;
            ocorrencias = await db.ContasPagar.CountAsync(c => c.RegraRecorrenciaId == regraId);
        }

        (await client.DeleteAsync($"/api/v1/recorrencias/{regraId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.RegrasRecorrencia.AnyAsync(r => r.Id == regraId)).Should().BeFalse();
        }

        var lixeira = await client.ObterAsync<LixeiraListResponse>("/api/v1/lixeira");
        lixeira.Itens.Should().ContainSingle(i => i.Tipo == "recorrencia" && i.Id == regraId);
        lixeira.Itens.Should().NotContain(i => i.Tipo == "conta_pagar", "ocorrências aparecem como dependentes da recorrência");

        var restaurar = await (await client.EnviarAsync("/api/v1/lixeira/restaurar",
            new RestaurarLixeiraRequest([new ItemRestaurarRequest("recorrencia", regraId)]))).LerAsync<LoteResponse>();
        restaurar.Ok.Should().Be(1, restaurar.Itens[0].Motivo);
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.CountAsync(c => c.RegraRecorrenciaId == regraId)).Should().Be(ocorrencias);
        }
    }

    [Fact]
    public async Task ExcluirPessoa_ComMemoriaDeEstabelecimento_NaoBloqueia_ERestaurarDevolveAMemoria()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var pessoa = await (await client.EnviarAsync("/api/v1/pessoas",
            new CriarPessoaRequest("Leroy Merlin", PessoaTipo.Juridica, null, null, null, null, [], false, true))).LerAsync<PessoaDetalheResponse>();
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var memoria = MemoriaEstabelecimento.Criar(fixture.CartaoId, "LEROY MERLIN");
            memoria.AplicarDecisao(new Dictionary<string, string> { ["recebedorId"] = $"\"{pessoa.Id}\"" });
            db.MemoriasEstabelecimento.Add(memoria);
            await db.SaveChangesAsync();
        }

        var previa = await LoteAsync(client, "pessoas", new LoteRequest([new("excluir", pessoa.Id)]), simular: true);
        previa.Ok.Should().Be(1, previa.Itens[0].Motivo);
        previa.Itens[0].Detalhe.Should().Be("memória de estabelecimento removida (1)");

        var lote = await LoteAsync(client, "pessoas", new LoteRequest([new("excluir", pessoa.Id)]));
        lote.Ok.Should().Be(1);
        lote.Itens[0].Detalhe.Should().Be("memória de estabelecimento removida (1)");

        async Task<int> MemoriasAsync()
        {
            using var scope = factory.Services.CreateWorkspaceScope();
            return await scope.ServiceProvider.GetRequiredService<IAppDbContext>().MemoriasEstabelecimento.CountAsync();
        }

        (await MemoriasAsync()).Should().Be(0);
        var restaurar = await (await client.EnviarAsync("/api/v1/lixeira/restaurar",
            new RestaurarLixeiraRequest([new ItemRestaurarRequest("pessoa", pessoa.Id)]))).LerAsync<LoteResponse>();
        restaurar.Ok.Should().Be(1, restaurar.Itens[0].Motivo);
        (await MemoriasAsync()).Should().Be(1);
    }

    [Fact]
    public async Task PessoaNaLixeira_NaoBloqueiaRecriarComMesmoCpf_ERestaurarRecusaDuplicidade()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var cpf = "529.982.247-25";
        var primeira = await (await client.EnviarAsync("/api/v1/pessoas",
            new CriarPessoaRequest("Primeira", PessoaTipo.Fisica, cpf, null, null, null, []))).LerAsync<PessoaDetalheResponse>();
        (await client.DeleteAsync($"/api/v1/pessoas/{primeira.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await client.EnviarAsync("/api/v1/pessoas",
            new CriarPessoaRequest("Segunda", PessoaTipo.Fisica, cpf, null, null, null, []))).StatusCode.Should().Be(HttpStatusCode.Created);

        var restaurar = await (await client.EnviarAsync("/api/v1/lixeira/restaurar",
            new RestaurarLixeiraRequest([new ItemRestaurarRequest("pessoa", primeira.Id)]))).LerAsync<LoteResponse>();
        restaurar.Itens[0].Status.Should().Be("recusado");
        restaurar.Itens[0].Motivo.Should().Contain("CPF/CNPJ");
    }

    [Fact]
    public async Task Expurgo_RemoveDeVezOQuePassouDe30Dias()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var velha = await (await client.EnviarAsync("/api/v1/pessoas",
            new CriarPessoaRequest("Velha", PessoaTipo.Fisica, null, null, null, null, []))).LerAsync<PessoaDetalheResponse>();
        var recente = await (await client.EnviarAsync("/api/v1/pessoas",
            new CriarPessoaRequest("Recente", PessoaTipo.Fisica, null, null, null, null, []))).LerAsync<PessoaDetalheResponse>();
        (await client.DeleteAsync($"/api/v1/pessoas/{velha.Id}")).EnsureSuccessStatusCode();
        (await client.DeleteAsync($"/api/v1/pessoas/{recente.Id}")).EnsureSuccessStatusCode();

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        await db.Pessoas.IgnoreQueryFilters().Where(p => p.Id == velha.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.ExcluidoEmUtc, DateTime.UtcNow.AddDays(-31)));

        var expurgados = await scope.ServiceProvider.GetRequiredService<LixeiraAppService>().ExpurgarAsync(CancellationToken.None);

        expurgados.Should().BeGreaterThanOrEqualTo(1);
        (await db.Pessoas.IgnoreQueryFilters().AnyAsync(p => p.Id == velha.Id)).Should().BeFalse();
        (await db.Pessoas.IgnoreQueryFilters().AnyAsync(p => p.Id == recente.Id)).Should().BeTrue();
    }
}
