using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.FinanceAI.Agente;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Cadastros.Pessoas;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Auditoria;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.Infrastructure.Persistence.Pessoas;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Cadastros;

/// <summary>
/// Junção de cadastro duplicado (origem cadastrada): contas em fatura fechada e mês fechado só
/// trocam de pessoa, todas as FKs e JSONs são movidos, chave Pix repetida fica a do destino, memória
/// sem duplicar, origem na lixeira sem referências, auditoria, prévia = execução e paridade MCP.
/// </summary>
public sealed class JuncaoPessoaCadastradaTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private static readonly JsonSerializerOptions JsonApi = CriarJsonApi();

    private static JsonSerializerOptions CriarJsonApi()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        o.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        return o;
    }

    private static async Task<Guid> CriarPessoaAsync(HttpClient client, string nome, string chavePix)
    {
        var resposta = await client.PostAsJsonAsync("/api/v1/pessoas", new
        {
            nome,
            tipoPessoa = "Juridica",
            chavesPix = new[] { new { tipo = "Email", chave = chavePix, padrao = true } }
        });
        resposta.StatusCode.Should().Be(HttpStatusCode.Created, await resposta.Content.ReadAsStringAsync());
        return (await resposta.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
    }

    private async Task ConfigurarCartaoAsync(FinancialFixtureSeed.FixtureIds f, Guid pagadorPadraoId)
    {
        await using var escopo = NovoEscopo();
        var db = escopo.ServiceProvider.GetRequiredService<AppDbContext>();
        var cartao = await db.Cartoes.SingleAsync(c => c.Id == f.CartaoId);
        cartao.Atualizar(cartao.Nome, cartao.Bandeira, cartao.NumeroFinal, 29, 10,
            f.ContaBancariaId, 5000m, true,
            recebedorPadraoFaturaId: f.RecebedorId,
            formaPagamentoPadraoFaturaId: f.FormaPagamentoManualId);
        db.Entry(cartao).Property(nameof(cartao.PagadorPadraoId)).CurrentValue = pagadorPadraoId;
        await db.SaveChangesAsync();
    }

    [Fact]
    public void Modelo_TodaFkParaPessoaEColunaJsonEstaoTratadasNaJuncao()
    {
        using var escopo = Factory.Services.CreateWorkspaceScope();
        var db = escopo.ServiceProvider.GetRequiredService<AppDbContext>();

        MesclagemPessoas.ChavesNaoTratadas(db.Model).Should().BeEmpty(
            "toda FK nova para Pessoa precisa ser movida pela junção (MesclagemPessoas.ChavesEstrangeiras)");

        var revisadas = MesclagemPessoas.ColunasJson.Select(x => $"{x.Entidade.Name}.{x.Campo}")
            .Concat(MesclagemPessoas.ColunasJsonSemPessoa.Select(x => $"{x.Entidade}.{x.Campo}"))
            .ToHashSet();
        var colunasJson = db.Model.GetEntityTypes()
            .SelectMany(t => t.GetProperties().Select(p => (t, p)))
            .Where(x => x.p.ClrType == typeof(string) && x.p.Name.EndsWith("Json", StringComparison.Ordinal))
            .Select(x => $"{x.t.ClrType.Name}.{x.p.Name}")
            .Where(nome => !nome.StartsWith(nameof(AuditTrailEntry), StringComparison.Ordinal) &&
                           !nome.StartsWith(nameof(RegistroDesfazer), StringComparison.Ordinal))
            .ToList();
        colunasJson.Should().OnlyContain(c => revisadas.Contains(c),
            "coluna JSON nova precisa ser classificada: guarda id de pessoa (ColunasJson) ou não (ColunasJsonSemPessoa)");
    }

    [Fact]
    public void TrocarNoJson_TrocaIdsEDeduplicaListas()
    {
        var o = Guid.NewGuid().ToString();
        var d = Guid.NewGuid().ToString();
        var json = $$"""{"recebedorId":"{{o}}","pagadoresAdicionaisIds":["{{d}}","{{o}}"],"descricao":"Ração"}""";

        var (dedup, duplicou) = MesclagemPessoas.TrocarNoJson(json, o, d, deduplicar: true);
        duplicou.Should().BeTrue();
        var no = JsonNode.Parse(dedup)!;
        no["recebedorId"]!.GetValue<string>().Should().Be(d);
        no["pagadoresAdicionaisIds"]!.AsArray().Select(x => x!.GetValue<string>()).Should().Equal(d);
        no["descricao"]!.GetValue<string>().Should().Be("Ração");

        MesclagemPessoas.TrocarNoJson("{\"a\":1}", o, d, deduplicar: false).Duplicou.Should().BeFalse();
        MesclagemPessoas.TrocarNoJson($"texto {o}", o, d, deduplicar: false).Json.Should().Be($"texto {d}");
    }

    [Fact]
    public async Task Juntar_CadastradaComContasEmFaturaFechadaEMesFechado_SoTrocaAPessoa()
    {
        var (_, f) = await PrepararAsync();
        using var client = Factory.CreateClient();
        var destinoId = await CriarPessoaAsync(client, "Clínica veterinaria Amigo Bicho", "contato@amigobicho.com.br");
        var origemId = await CriarPessoaAsync(client, "Clin Vet Amigo Bicho", "contato@amigobicho.com.br");
        await ConfigurarCartaoAsync(f, origemId);

        // Compra no cartão (fatura 2027-02, que será fechada) com a origem como recebedor.
        (await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2027-01-15",
            dataVencimento = "2027-02-10",
            recebedorId = origemId,
            formaPagamentoId = f.FormaPagamentoCartaoId,
            cartaoId = f.CartaoId,
            valorOriginal = 250m,
            quantidadeParcelas = 1,
            descricao = "Consulta veterinária",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 250m } }
        })).EnsureSuccessStatusCode();

        // Conta avulsa em mês que será fechado e conta a receber com a origem como pagadora.
        var vacina = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = "2020-01-05",
            dataVencimento = "2020-01-15",
            recebedorId = origemId,
            pagadorId = f.PagadorId,
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = 80m,
            quantidadeParcelas = 1,
            descricao = "Vacina",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 80m } }
        });
        vacina.EnsureSuccessStatusCode();
        var vacinaId = (await vacina.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
        (await client.PostAsJsonAsync($"/api/v1/contas-pagar/{vacinaId}/liquidar", new
        {
            dataLiquidacao = "2020-01-15",
            contaBancariaId = f.ContaBancariaId,
            valorLiquidacao = 80m
        })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = "2027-01-05",
            pagadorId = origemId,
            dataVencimento = "2027-01-20",
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = 30m,
            quantidadeParcelas = 1,
            descricao = "Estorno clínica",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 30m } }
        })).EnsureSuccessStatusCode();

        List<ContaPagar> antes;
        Guid memoriaId;
        await using (var escopo = NovoEscopo())
        {
            var db = escopo.ServiceProvider.GetRequiredService<AppDbContext>();
            var fatura = await db.FaturasCartao.SingleAsync(x => x.CartaoId == f.CartaoId);
            (await client.PostAsync($"/api/v1/faturas/{fatura.Id}/fechar", null)).EnsureSuccessStatusCode();

            var contaBancaria = await db.ContasBancarias.SingleAsync(x => x.Id == f.ContaBancariaId);
            db.Entry(contaBancaria).Property(nameof(contaBancaria.ResponsavelPessoaId)).CurrentValue = origemId;
            var categoria = await db.ContasGerenciais.SingleAsync(x => x.Id == f.ContaGerencialDespesaId);
            db.Entry(categoria).Property(nameof(categoria.MembroPadraoId)).CurrentValue = origemId;

            var memoria = MemoriaEstabelecimento.Criar(f.CartaoId, "CLIN VET AMIGO BICHO");
            memoria.AplicarDecisao(new Dictionary<string, string>
            {
                ["recebedorId"] = $"\"{origemId}\"",
                ["pagadoresAdicionaisIds"] = $"[\"{destinoId}\",\"{origemId}\"]"
            });
            db.MemoriasEstabelecimento.Add(memoria);
            await db.SaveChangesAsync();
            memoriaId = memoria.Id;
        }

        var fechar = await client.PostAsync("/api/v1/fechamentos/2020-01/fechar", null);
        fechar.StatusCode.Should().Be(HttpStatusCode.OK, await fechar.Content.ReadAsStringAsync());

        await using (var escopo = NovoEscopo())
        {
            var db = escopo.ServiceProvider.GetRequiredService<AppDbContext>();
            antes = await db.ContasPagar.AsNoTracking().Where(c => c.RecebedorId == origemId).ToListAsync();
            antes.Should().HaveCount(2);
        }

        // Prévia: referências por tabela e o conflito de chave Pix; nada gravado.
        var simulado = await client.PostAsJsonAsync($"/api/v1/pessoas/{origemId}/mesclar?simular=true", new { destinoId });
        simulado.StatusCode.Should().Be(HttpStatusCode.OK, await simulado.Content.ReadAsStringAsync());
        var previa = (await simulado.Content.ReadFromJsonAsync<MesclagemPessoaResponse>(JsonApi))!;
        previa.Simulado.Should().BeTrue();
        previa.OrigemStatus.Should().Be(PessoaStatus.Cadastrada);
        previa.ContasPagar.Should().Be(2);
        previa.ContasReceber.Should().Be(1);
        previa.ContasBancarias.Should().Be(1);
        previa.CartoesPadrao.Should().Be(1);
        previa.CategoriasMembroPadrao.Should().Be(1);
        previa.MemoriasEstabelecimento.Should().Be(1);
        previa.ChavesPix.Should().Be(1);
        previa.Referencias.Should().Contain(r => r.Tabela == "ContaPagar" && r.Campo == "RecebedorId" && r.Quantidade == 2)
            .And.Contain(r => r.Tabela == "ContaBancaria" && r.Campo == "ResponsavelPessoaId")
            .And.Contain(r => r.Tabela == "MemoriaEstabelecimento");
        previa.Conflitos.Should().Contain(c => c.Tipo == "chave_pix" && !c.Bloqueia)
            .And.Contain(c => c.Tipo == "memoria_estabelecimento");
        previa.Conflitos.Should().NotContain(c => c.Bloqueia);

        var executado = await client.PostAsJsonAsync($"/api/v1/pessoas/{origemId}/mesclar", new { destinoId });
        executado.StatusCode.Should().Be(HttpStatusCode.OK, await executado.Content.ReadAsStringAsync());
        var resultado = (await executado.Content.ReadFromJsonAsync<MesclagemPessoaResponse>(JsonApi))!;
        resultado.Simulado.Should().BeFalse();
        resultado.Total.Should().Be(previa.Total, "a prévia mostra exatamente o que a execução move");
        resultado.Referencias.Should().BeEquivalentTo(previa.Referencias);
        resultado.Conflitos.Should().BeEquivalentTo(previa.Conflitos);

        await using (var escopo = NovoEscopo())
        {
            var db = escopo.ServiceProvider.GetRequiredService<AppDbContext>();
            var depois = await db.ContasPagar.AsNoTracking().Where(c => antes.Select(a => a.Id).Contains(c.Id)).ToListAsync();
            foreach (var conta in depois)
            {
                var original = antes.Single(a => a.Id == conta.Id);
                conta.RecebedorId.Should().Be(destinoId);
                conta.ValorOriginal.Should().Be(original.ValorOriginal);
                conta.ValorLiquido.Should().Be(original.ValorLiquido);
                conta.DataVencimento.Should().Be(original.DataVencimento);
                conta.StatusContaId.Should().Be(original.StatusContaId);
                conta.FaturaCartaoId.Should().Be(original.FaturaCartaoId);
                conta.Descricao.Should().Be(original.Descricao);
            }

            (await db.FaturasCartao.AsNoTracking().SingleAsync(x => x.CartaoId == f.CartaoId)).Status
                .Should().Be(StatusFaturaCartao.Fechada);
            (await db.ContasReceber.AsNoTracking().CountAsync(c => c.PagadorId == destinoId)).Should().Be(1);
            (await db.ContasBancarias.AsNoTracking().SingleAsync(x => x.Id == f.ContaBancariaId)).ResponsavelPessoaId.Should().Be(destinoId);
            (await db.ContasGerenciais.AsNoTracking().SingleAsync(x => x.Id == f.ContaGerencialDespesaId)).MembroPadraoId.Should().Be(destinoId);
            (await db.Cartoes.AsNoTracking().SingleAsync(x => x.Id == f.CartaoId)).PagadorPadraoId.Should().Be(destinoId);

            var chaves = await db.PessoasChavesPix.AsNoTracking().Where(x => x.PessoaId == destinoId || x.PessoaId == origemId).ToListAsync();
            chaves.Should().ContainSingle("a chave repetida fica só no destino").Which.PessoaId.Should().Be(destinoId);

            var memoria = JsonNode.Parse((await db.MemoriasEstabelecimento.AsNoTracking().SingleAsync(m => m.Id == memoriaId)).PreferenciasJson)!;
            memoria["recebedorId"]!.GetValue<string>().Should().Be(destinoId.ToString());
            memoria["pagadoresAdicionaisIds"]!.AsArray().Select(x => x!.GetValue<string>()).Should().Equal(destinoId.ToString());

            (await db.Pessoas.AsNoTracking().AnyAsync(p => p.Id == origemId)).Should().BeFalse("a origem vai para a lixeira");
            (await db.Pessoas.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira).AsNoTracking().AnyAsync(p => p.Id == origemId))
                .Should().BeTrue("restaurável pela lixeira");
            var mesclagem = escopo.ServiceProvider.GetRequiredService<IMesclagemPessoas>();
            (await mesclagem.ContarReferenciasRestantesAsync(origemId, CancellationToken.None)).Should().Be(0);
        }

        var historico = (await client.GetFromJsonAsync<List<AuditoriaEntradaResponse>>($"/api/v1/auditoria/pessoas/{destinoId}"))!;
        historico.Should().Contain(h => h.Acao == "Junção de cadastro duplicado");
        await using (var escopo = NovoEscopo())
        {
            var db = escopo.ServiceProvider.GetRequiredService<AppDbContext>();
            var evento = await db.AuditTrailEntries.AsNoTracking()
                .SingleAsync(e => e.EntityId == destinoId && e.Action == MesclagemPessoas.AcaoAuditoria);
            evento.AfterJson.Should().Contain(origemId.ToString()).And.Contain(destinoId.ToString())
                .And.Contain("Clin Vet Amigo Bicho").And.Contain("2 conta(s) a pagar");
        }

        // Edição comum de conta em mês fechado continua recusada (a liberação é só da junção).
        var contaMesFechado = antes.Single(a => a.DataVencimento.Year == 2020).Id;
        (await client.DeleteAsync($"/api/v1/contas-pagar/{contaMesFechado}"))
            .IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task Juntar_PeloMcp_CadastradaMostraPreviaComContagensEConflitos()
    {
        var (scope, f) = await PrepararAsync();
        await using var _s = scope;
        using var client = Factory.CreateClient();
        var destinoId = await CriarPessoaAsync(client, "Clínica veterinaria Amigo Bicho", "pix@amigobicho.com.br");
        var origemId = await CriarPessoaAsync(client, "Clin Vet Amigo Bicho", "pix@amigobicho.com.br");
        (await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = DateOnly.FromDateTime(DateTime.UtcNow),
            dataVencimento = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(5),
            recebedorId = origemId,
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = 10m,
            quantidadeParcelas = 1,
            descricao = "Banho e tosa",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 10m } }
        })).EnsureSuccessStatusCode();

        var previaTela = (await (await client.PostAsJsonAsync($"/api/v1/pessoas/{origemId}/mesclar?simular=true", new { destinoId }))
            .Content.ReadFromJsonAsync<MesclagemPessoaResponse>(JsonApi))!;

        var argumentos = new { acao = "mesclar", pessoaId = origemId.ToString(), destinoPessoaId = destinoId.ToString() };
        var resumo = await ChamarAsync(scope.ServiceProvider, "gerenciar_pessoa", argumentos);
        Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
        var textoPrevia = resumo["previa"]!.GetValue<string>();
        textoPrevia.Should().Contain("1 conta(s) a pagar").And.Contain("cadastro duplicado")
            .And.Contain("Chave Pix pix@amigobicho.com.br já existe no destino");
        textoPrevia.Should().Contain(GerenciarPessoaToolDescricao(previaTela));

        var comCodigo = JsonSerializer.SerializeToNode(argumentos)!.AsObject();
        comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
        var feito = await ChamarAsync(scope.ServiceProvider, "gerenciar_pessoa", comCodigo.ToJsonString());
        feito["sucesso"]!.GetValue<bool>().Should().BeTrue(feito.ToJsonString());

        await using var escopo = NovoEscopo();
        var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ContasPagar.AsNoTracking().CountAsync(c => c.RecebedorId == destinoId)).Should().Be(1);
        (await db.Pessoas.AsNoTracking().AnyAsync(p => p.Id == origemId)).Should().BeFalse();
    }

    private static string GerenciarPessoaToolDescricao(MesclagemPessoaResponse r) =>
        new ContagemVinculosPessoa(r.ContasPagar, r.ContasReceber, r.Participacoes, r.Recorrencias, r.Planos, r.ComprasPlanejadas,
            r.ItensWhatsapp, r.CategoriasMembroPadrao, r.CartoesPadrao, r.ItensConciliacao, r.MemoriasEstabelecimento, r.ChavesPix,
            r.ContasBancarias, r.ReembolsosRecorrentes).Descrever();
}
