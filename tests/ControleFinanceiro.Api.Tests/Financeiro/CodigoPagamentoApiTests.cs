using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>Código de pagamento (Pix/boleto) das contas a pagar e das recorrências.</summary>
public sealed class CodigoPagamentoApiTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private const string Pix =
        "00020126580014br.gov.bcb.pix0136123e4567-e12b-12d1-a456-4266554400005204000053039865802BR5913Fulano de Tal6008BRASILIA62070503***63041D3D";
    private const string Boleto = "00190500954014481606906809350314337370000000100";
    private const string BoletoFormatado = "00190.50095 40144.816069 06809.350314 3 37370000000100";

    private static DateOnly MesAtual => new(DatasNegocio.Hoje.Year, DatasNegocio.Hoje.Month, 1);

    private IServiceScope Scope()
    {
        var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IAppDbContext>().DefinirFamiliaCorrente(
            scope.ServiceProvider.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId);
        return scope;
    }

    private static object Conta(FinancialFixtureSeed.FixtureIds f, DateOnly data, string? codigo, object? recorrencia = null) => new
    {
        dataEmissao = data, dataVencimento = data, recebedorId = f.RecebedorId,
        pagadorId = f.MembroId, formaPagamentoId = f.FormaPagamentoManualId,
        valorOriginal = 100m, quantidadeParcelas = 1, descricao = "Conta com código",
        rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 100m } },
        recorrencia,
        codigoPagamento = codigo
    };

    private static async Task<JsonElement> LerAsync(HttpResponseMessage response)
    {
        var corpo = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(corpo);
        return JsonDocument.Parse(corpo).RootElement;
    }

    [Fact]
    public async Task ContaPagar_CriaEditaERemoveCodigo_EListagemMostra()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);

        var criada = await LerAsync(await client.PostAsJsonAsync("/api/v1/contas-pagar", Conta(f, MesAtual.AddDays(3), "  " + Pix)));
        var id = criada.GetProperty("id").GetGuid();
        var pagamento = criada.GetProperty("pagamento");
        pagamento.GetProperty("codigo").GetString().Should().Be(Pix);
        pagamento.GetProperty("tipo").GetString().Should().Be("PIX_COPIA_E_COLA");
        pagamento.GetProperty("origemEfetivo").GetString().Should().Be("CONTA");

        var lista = await LerAsync(await client.GetAsync("/api/v1/contas-pagar?page=1&pageSize=50"));
        lista.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == id)
            .GetProperty("pagamento").GetProperty("codigoEfetivo").GetString().Should().Be(Pix);

        using (var scope = Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(x => x.Id == id);
            conta.TipoCodigoPagamento.Should().Be(TipoCodigoPagamento.PixCopiaECola);
        }

        var atualizar = JsonSerializer.SerializeToNode(Conta(f, MesAtual.AddDays(3), BoletoFormatado))!.AsObject();
        atualizar["id"] = id;
        var editada = await LerAsync(await client.PutAsJsonAsync($"/api/v1/contas-pagar/{id}", atualizar));
        editada.GetProperty("pagamento").GetProperty("codigo").GetString().Should().Be(Boleto);
        editada.GetProperty("pagamento").GetProperty("tipo").GetString().Should().Be("BOLETO_BANCARIO");

        atualizar["codigoPagamento"] = null;
        var mantida = await LerAsync(await client.PutAsJsonAsync($"/api/v1/contas-pagar/{id}", atualizar));
        mantida.GetProperty("pagamento").GetProperty("codigo").GetString().Should().Be(Boleto);

        atualizar["codigoPagamento"] = "";
        var limpa = await LerAsync(await client.PutAsJsonAsync($"/api/v1/contas-pagar/{id}", atualizar));
        limpa.GetProperty("pagamento").GetProperty("codigo").ValueKind.Should().Be(JsonValueKind.Null);
        limpa.GetProperty("pagamento").GetProperty("codigoEfetivo").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task ContaPagar_CodigoInvalido_Retorna400NoCampo()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);

        var response = await client.PostAsJsonAsync("/api/v1/contas-pagar", Conta(f, MesAtual.AddDays(3), "00190500944014481606906809350314337370000000100"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().ContainEquivalentOf("codigoPagamento").And.Contain("dígito verificador");
    }

    [Fact]
    public async Task ContaPagar_SemCodigo_UsaChavePixPadraoDoRecebedor()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        var pessoaAtualizada = await client.PutAsJsonAsync($"/api/v1/pessoas/{f.RecebedorId}", new
        {
            nome = "Fornecedor Fase 3",
            tipoPessoa = "Juridica",
            ehPagador = false,
            ehRecebedor = true,
            chavesPix = new object[]
            {
                new { tipo = "Email", chave = "outra@loja.com" },
                new { tipo = "CpfCnpj", chave = "11.444.777/0001-61", padrao = true }
            }
        });
        await LerAsync(pessoaAtualizada);

        var criada = await LerAsync(await client.PostAsJsonAsync("/api/v1/contas-pagar", Conta(f, MesAtual.AddDays(3), null)));

        var pagamento = criada.GetProperty("pagamento");
        pagamento.GetProperty("codigo").ValueKind.Should().Be(JsonValueKind.Null);
        pagamento.GetProperty("codigoEfetivo").GetString().Should().Be("11444777000161");
        pagamento.GetProperty("origemEfetivo").GetString().Should().Be("PESSOA");

        var pessoa = await LerAsync(await client.GetAsync($"/api/v1/pessoas/{f.RecebedorId}"));
        pessoa.GetProperty("chavesPix").EnumerateArray().Count(x => x.GetProperty("padrao").GetBoolean()).Should().Be(1);
    }

    [Fact]
    public async Task Recorrencia_CodigosPorCompetencia_AtualizaAbertasEGeraFuturasComCodigo()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        var data = MesAtual.AddDays(4);
        var recorrencia = new
        {
            tipoPeriodicidade = "Mensal", tipoDia = "DiaFixo", diaOrdemMensal = 5,
            dataInicio = data, permiteEdicaoOcorrenciaIndividual = true
        };
        var criada = await LerAsync(await client.PostAsJsonAsync("/api/v1/contas-pagar", Conta(f, data, null, recorrencia)));
        var regraId = criada.GetProperty("recorrencia").GetProperty("id").GetGuid();

        var proximo = MesAtual.AddMonths(1);
        var distante = MesAtual.AddMonths(9);
        var compProximo = $"{proximo:yyyy-MM}";
        var compDistante = $"{distante:yyyy-MM}";
        var salvo = await LerAsync(await client.PutAsJsonAsync($"/api/v1/recorrencias/{regraId}/codigos-pagamento", new
        {
            itens = new object[]
            {
                new { competencia = $"{MesAtual:yyyy-MM}", codigo = Pix },
                new { competencia = compProximo, codigo = BoletoFormatado },
                new { competencia = compDistante, codigo = "11.444.777/0001-61" }
            }
        }));
        salvo.GetProperty("ocorrenciasAtualizadas").GetInt32().Should().Be(2);
        var itens = salvo.GetProperty("itens").EnumerateArray().ToArray();
        itens.Single(x => x.GetProperty("competencia").GetString() == compProximo)
            .GetProperty("codigoConta").GetString().Should().Be(Boleto);
        itens.Single(x => x.GetProperty("competencia").GetString() == compDistante)
            .GetProperty("contaId").ValueKind.Should().Be(JsonValueKind.Null);

        using (var scope = Scope())
        {
            await scope.ServiceProvider.GetRequiredService<RecorrenciaAppService>()
                .GerarOcorrenciasAsync(regraId, distante.AddDays(10), default);
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var gerada = await db.ContasPagar.AsNoTracking()
                .SingleAsync(x => x.RegraRecorrenciaId == regraId && x.CompetenciaRecorrencia == distante);
            gerada.CodigoPagamento.Should().Be("11444777000161");
            gerada.TipoCodigoPagamento.Should().Be(TipoCodigoPagamento.ChavePix);
            var semCodigo = await db.ContasPagar.AsNoTracking()
                .SingleAsync(x => x.RegraRecorrenciaId == regraId && x.CompetenciaRecorrencia == MesAtual.AddMonths(2));
            semCodigo.CodigoPagamento.Should().BeNull();
            var original = await db.ContasPagar.AsNoTracking().SingleAsync(x => x.Id == criada.GetProperty("id").GetGuid());
            original.CodigoPagamento.Should().Be(Pix);
        }

        var lido = await LerAsync(await client.GetAsync($"/api/v1/recorrencias/{regraId}/codigos-pagamento"));
        lido.GetProperty("itens").EnumerateArray()
            .Single(x => x.GetProperty("competencia").GetString() == compDistante)
            .GetProperty("contaId").ValueKind.Should().Be(JsonValueKind.String);

        var removido = await LerAsync(await client.PutAsJsonAsync($"/api/v1/recorrencias/{regraId}/codigos-pagamento", new
        {
            itens = new object[] { new { competencia = compProximo, codigo = "" } }
        }));
        removido.GetProperty("itens").EnumerateArray()
            .Single(x => x.GetProperty("competencia").GetString() == compProximo)
            .GetProperty("codigoConta").ValueKind.Should().Be(JsonValueKind.Null);

        var invalido = await client.PutAsJsonAsync($"/api/v1/recorrencias/{regraId}/codigos-pagamento", new
        {
            itens = new object[] { new { competencia = "2026-13", codigo = Pix } }
        });
        invalido.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var codigoRuim = await client.PutAsJsonAsync($"/api/v1/recorrencias/{regraId}/codigos-pagamento", new
        {
            itens = new object[] { new { competencia = compProximo, codigo = "abc" } }
        });
        codigoRuim.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await codigoRuim.Content.ReadAsStringAsync()).Should().Contain(compProximo);
    }

    [Fact]
    public async Task Recorrencia_DeContaAReceber_RecusaCodigos()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        var data = MesAtual.AddDays(4);
        var criada = await LerAsync(await client.PostAsJsonAsync("/api/v1/contas-receber", new
        {
            dataEmissao = data, dataVencimento = data, recebedorId = f.MembroId, pagadorId = f.PagadorId,
            formaPagamentoId = f.FormaPagamentoManualId, valorOriginal = 100m, quantidadeParcelas = 1,
            descricao = "Receita recorrente",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 100m } },
            recorrencia = new
            {
                tipoPeriodicidade = "Mensal", tipoDia = "DiaFixo", diaOrdemMensal = 5,
                dataInicio = data, permiteEdicaoOcorrenciaIndividual = true
            }
        }));
        var regraId = criada.GetProperty("recorrencia").GetProperty("id").GetGuid();

        (await client.GetAsync($"/api/v1/recorrencias/{regraId}/codigos-pagamento")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetAsync($"/api/v1/recorrencias/{Guid.NewGuid()}/codigos-pagamento")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Endpoints_AnalisarEExtrair()
    {
        using var client = factory.CreateClient();

        var analise = await LerAsync(await client.PostAsJsonAsync("/api/v1/codigos-pagamento/analisar", new { codigo = BoletoFormatado }));
        analise.GetProperty("valido").GetBoolean().Should().BeTrue();
        analise.GetProperty("valor").GetDecimal().Should().Be(1m);

        var builder = new PdfDocumentBuilder();
        var fonte = builder.AddStandard14Font(Standard14Font.Helvetica);
        builder.AddPage(PageSize.A4).AddText(BoletoFormatado, 9, new PdfPoint(20, 800), fonte);
        using var form = new MultipartFormDataContent();
        var arquivo = new ByteArrayContent(builder.Build());
        arquivo.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
        form.Add(arquivo, "arquivo", "boleto.pdf");
        form.Add(new StringContent(Pix), "textos");
        var extraido = await LerAsync(await client.PostAsync("/api/v1/codigos-pagamento/extrair", form));
        extraido.GetProperty("candidatos").EnumerateArray().Select(x => x.GetProperty("codigo").GetString())
            .Should().BeEquivalentTo([Pix, Boleto]);

        using var vazio = new MultipartFormDataContent { { new StringContent(""), "nada" } };
        (await client.PostAsync("/api/v1/codigos-pagamento/extrair", vazio)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var imagem = new MultipartFormDataContent();
        var png = new ByteArrayContent([1, 2, 3]);
        png.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        imagem.Add(png, "arquivo", "boleto.png");
        (await client.PostAsync("/api/v1/codigos-pagamento/extrair", imagem)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var corrompido = new MultipartFormDataContent();
        var ruim = new ByteArrayContent("nao e pdf"u8.ToArray());
        ruim.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
        corrompido.Add(ruim, "arquivo", "x.pdf");
        (await client.PostAsync("/api/v1/codigos-pagamento/extrair", corrompido)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
