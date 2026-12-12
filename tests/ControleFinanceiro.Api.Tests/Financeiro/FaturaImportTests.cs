using ControleFinanceiro.Application.Common.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Financeiro.ImportacaoFatura;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Financeiro;

public sealed class FaturaImportTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory = factory;

    [Fact]
    public async Task PreviewEConfirmar_CsvDeFatura_DeveCriarContas()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        const string csv = "data,descricao,valor\n" +
                           "2026-04-05,Mercado,\"150,50\"\n" +
                           "2026-04-08,Posto,\"89,90\"\n" +
                           "2026-04-10,Farmacia,\"45,00\"";

        using var form = new MultipartFormDataContent();
        var arquivo = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        arquivo.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(arquivo, "arquivo", "fatura.csv");

        var previewResp = await client.PostAsync(
            $"/api/v1/faturas/importar/preview?cartaoId={fixture.CartaoId}", form);
        previewResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var preview = await previewResp.Content.ReadFromJsonAsync<ImportacaoFaturaPreviewResponse>();
        preview!.TotalItens.Should().Be(3);
        preview.ValorTotal.Should().Be(285.40m);

        var itens = preview.Itens
            .Where(i => !i.JaImportado)
            .Select(i => new ImportacaoFaturaItemConfirmar(i.DataTransacao, i.Descricao, i.Valor, i.ChaveImportacao))
            .ToList();

        var confirmarResp = await client.PostAsJsonAsync("/api/v1/faturas/importar/confirmar",
            new ConfirmarImportacaoFaturaRequest(
                CartaoId: fixture.CartaoId,
                FormaPagamentoId: fixture.FormaPagamentoCartaoId,
                RecebedorPadraoId: fixture.RecebedorId,
                ContaGerencialPadraoId: fixture.ContaGerencialDespesaId,
                Itens: itens));

        confirmarResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var resultado = await confirmarResp.Content.ReadFromJsonAsync<ConfirmarImportacaoFaturaResponse>();
        resultado!.ContasCriadas.Should().Be(3);

        // Reimportar o mesmo CSV deve detectar itens já importados
        using var form2 = new MultipartFormDataContent();
        var arquivo2 = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        arquivo2.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form2.Add(arquivo2, "arquivo", "fatura.csv");
        var preview2Resp = await client.PostAsync(
            $"/api/v1/faturas/importar/preview?cartaoId={fixture.CartaoId}", form2);
        var preview2 = await preview2Resp.Content.ReadFromJsonAsync<ImportacaoFaturaPreviewResponse>();
        preview2!.Itens.Should().OnlyContain(i => i.JaImportado);
    }

    [Fact]
    public async Task PreviewEConfirmar_ItemQueJaFoiLancadoManualmente_NaoDeveDuplicar()
    {
        // INT-07: compra lançada à mão durante o mês não pode ser importada de novo pela fatura.
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var manual = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            numeroDocumento = (string?)null,
            dataEmissao = "2026-04-04",
            dataCompra = "2026-04-04",
            pagadorId = fixture.PagadorId,
            recebedorId = fixture.RecebedorId,
            dataVencimento = "2026-04-20",
            formaPagamentoId = fixture.FormaPagamentoCartaoId,
            cartaoId = fixture.CartaoId,
            contaBancariaId = (string?)null,
            valorOriginal = 150.50m,
            valorDesconto = 0m,
            valorJuros = 0m,
            valorMulta = 0m,
            quantidadeParcelas = 1,
            descricao = "Supermercado do bairro",
            observacao = (string?)null,
            rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 150.50m } }
        });
        manual.StatusCode.Should().Be(HttpStatusCode.Created, await manual.Content.ReadAsStringAsync());

        const string csv = "data,descricao,valor\n" +
                           "2026-04-05,MERCADO XYZ,\"150,50\"\n" +
                           "2026-04-08,Posto,\"89,90\"";

        using var form = new MultipartFormDataContent();
        var arquivo = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        arquivo.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(arquivo, "arquivo", "fatura.csv");

        var previewResp = await client.PostAsync(
            $"/api/v1/faturas/importar/preview?cartaoId={fixture.CartaoId}", form);
        previewResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var preview = (await previewResp.Content.ReadFromJsonAsync<ImportacaoFaturaPreviewResponse>())!;
        preview.Itens.Single(i => i.Valor == 150.50m).PossivelDuplicata.Should().BeTrue();
        preview.Itens.Single(i => i.Valor == 89.90m).PossivelDuplicata.Should().BeFalse();
        preview.TotalItens.Should().Be(1);
        preview.ValorTotal.Should().Be(89.90m);

        // Cliente que envia todos os itens: a possível duplicata não é importada por padrão.
        var itens = preview.Itens
            .Select(i => new ImportacaoFaturaItemConfirmar(i.DataTransacao, i.Descricao, i.Valor, i.ChaveImportacao))
            .ToList();
        var confirmarResp = await client.PostAsJsonAsync("/api/v1/faturas/importar/confirmar",
            new ConfirmarImportacaoFaturaRequest(fixture.CartaoId, fixture.RecebedorId, itens,
                fixture.FormaPagamentoCartaoId, fixture.ContaGerencialDespesaId));
        confirmarResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var resultado = (await confirmarResp.Content.ReadFromJsonAsync<ConfirmarImportacaoFaturaResponse>())!;
        resultado.ContasCriadas.Should().Be(1);
        resultado.ContasPossivelmenteDuplicadas.Should().Be(1);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.IgnoreQueryFilters().AsNoTracking()
                    .CountAsync(c => c.CartaoId == fixture.CartaoId && c.ValorOriginal == 150.50m))
                .Should().Be(1);
        }

        // Confirmação explícita do usuário importa mesmo assim.
        var forcar = await client.PostAsJsonAsync("/api/v1/faturas/importar/confirmar",
            new ConfirmarImportacaoFaturaRequest(fixture.CartaoId, fixture.RecebedorId,
                [itens.Single(i => i.Valor == 150.50m) with { ImportarMesmoSeDuplicata = true }],
                fixture.FormaPagamentoCartaoId, fixture.ContaGerencialDespesaId));
        (await forcar.Content.ReadFromJsonAsync<ConfirmarImportacaoFaturaResponse>())!.ContasCriadas.Should().Be(1);
    }

    [Fact]
    public async Task Confirmar_ItemEmFaturaFechada_NaoDeveSerImportado()
    {
        // INT-07: a importação não pode alterar fatura já fechada/paga.
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var primeiro = await client.PostAsJsonAsync("/api/v1/faturas/importar/confirmar",
            new ConfirmarImportacaoFaturaRequest(fixture.CartaoId, fixture.RecebedorId,
                [new ImportacaoFaturaItemConfirmar(new DateOnly(2026, 4, 5), "Mercado", 80m, "2026-04-05|mercado|80")],
                fixture.FormaPagamentoCartaoId, fixture.ContaGerencialDespesaId));
        primeiro.StatusCode.Should().Be(HttpStatusCode.OK);

        var faturas = await client.GetStringAsync("/api/v1/faturas");
        using var faturasJson = System.Text.Json.JsonDocument.Parse(faturas);
        var faturaId = faturasJson.RootElement.GetProperty("items").EnumerateArray()
            .Single(f => f.GetProperty("competencia").GetString() == "2026-04").GetProperty("id").GetGuid();
        (await client.PostAsync($"/api/v1/faturas/{faturaId}/fechar", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        const string csv = "data,descricao,valor\n2026-04-06,Padaria,\"12,00\"";
        using var form = new MultipartFormDataContent();
        var arquivo = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        arquivo.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(arquivo, "arquivo", "fatura.csv");
        var preview = (await (await client.PostAsync(
            $"/api/v1/faturas/importar/preview?cartaoId={fixture.CartaoId}", form))
            .Content.ReadFromJsonAsync<ImportacaoFaturaPreviewResponse>())!;
        preview.Itens.Single().FaturaFechada.Should().BeTrue();
        preview.TotalItens.Should().Be(0);

        var item = preview.Itens.Single();
        var segundo = await client.PostAsJsonAsync("/api/v1/faturas/importar/confirmar",
            new ConfirmarImportacaoFaturaRequest(fixture.CartaoId, fixture.RecebedorId,
                [new ImportacaoFaturaItemConfirmar(item.DataTransacao, item.Descricao, item.Valor, item.ChaveImportacao)],
                fixture.FormaPagamentoCartaoId, fixture.ContaGerencialDespesaId));
        segundo.StatusCode.Should().Be(HttpStatusCode.OK);
        var resultado = (await segundo.Content.ReadFromJsonAsync<ConfirmarImportacaoFaturaResponse>())!;
        resultado.ContasCriadas.Should().Be(0);
        resultado.ItensEmFaturaFechada.Should().Be(1);
    }

    [Theory]
    [InlineData("valor-zero")]
    [InlineData("forma-nao-cartao")]
    [InlineData("conta-receita")]
    [InlineData("conta-inexistente")]
    public async Task Confirmar_ComItemInvalido_DeveRetornar400SemCriarContas(string caso)
    {
        // SEG-17: os itens vêm do cliente; ids e valores precisam ser conferidos no servidor.
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        var item = new ImportacaoFaturaItemConfirmar(new DateOnly(2026, 4, 5), "Mercado", 80m, "2026-04-05|mercado|80");
        var request = new ConfirmarImportacaoFaturaRequest(fixture.CartaoId, fixture.RecebedorId, [item],
            fixture.FormaPagamentoCartaoId, fixture.ContaGerencialDespesaId);
        request = caso switch
        {
            "valor-zero" => request with { Itens = [item with { Valor = 0m }] },
            "forma-nao-cartao" => request with { FormaPagamentoId = fixture.FormaPagamentoManualId },
            "conta-receita" => request with { Itens = [item with { ContaGerencialId = fixture.ContaGerencialReceitaId }] },
            _ => request with { Itens = [item with { ContaGerencialId = Guid.NewGuid() }] }
        };

        var resposta = await client.PostAsJsonAsync("/api/v1/faturas/importar/confirmar", request);

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest, await resposta.Content.ReadAsStringAsync());
        await using var scope = _factory.Services.CreateWorkspaceAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ContasPagar.CountAsync(c => c.CartaoId == fixture.CartaoId)).Should().Be(0);
    }

    [Fact]
    public async Task Preview_SemArquivo_DeveRetornar400()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        using var form = new MultipartFormDataContent();
        var vazio = new ByteArrayContent([]);
        vazio.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(vazio, "arquivo", "vazio.csv");

        var resp = await client.PostAsync($"/api/v1/faturas/importar/preview?cartaoId={fixture.CartaoId}", form);

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task BradescoPdf_PreservaVencimentoParcelaEstornoEReimportacao()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(PageSize.A4);
        string[] lines = ["Aplicativo Bradesco Cartoes", "Data: 03/04/2026 - 07:54", "Vencimento", "13/04/2026",
            "CLIENTE EXEMPLO - VISA", "XXXX.XXXX.XXXX.1111", "05/03", "MERCADO", "150,00", "05/03", "MERCADO", "150,00",
            "12/12", "LOJA TENIS", "4/6", "100,00", "20/03", "ESTORNO MERCADO", "-20,00",
            "13/03", "PAGTO. POR DEB EM C/C", "-230,00"];
        for (var n = 0; n < lines.Length; n++) page.AddText(lines[n], 10, new PdfPoint(40, 800 - n * 15), font);
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(builder.Build());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "arquivo", "bradesco.pdf");
        var response = await client.PostAsync($"/api/v1/faturas/importar/preview?cartaoId={fixture.CartaoId}", form);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var preview = (await response.Content.ReadFromJsonAsync<ImportacaoFaturaPreviewResponse>())!;
        preview.Itens.Should().HaveCount(4, preview.AvisoFormato);
        preview.Itens.Select(i => i.ChaveImportacao).Should().OnlyHaveUniqueItems();
        preview.ValorTotal.Should().Be(380m);
        preview.Itens.Should().OnlyContain(i => i.DataVencimentoFatura == new DateOnly(2026, 4, 13));
        preview.Itens.Should().Contain(i => i.NumeroParcela == 4 && i.QuantidadeParcelas == 6 && i.DataTransacao == new DateOnly(2025, 12, 12));
        preview.Itens.Should().Contain(i => i.Valor == -20m);
        var request = new ConfirmarImportacaoFaturaRequest(fixture.CartaoId, fixture.RecebedorId,
            preview.Itens.Select(i => new ImportacaoFaturaItemConfirmar(i.DataTransacao, i.Descricao, i.Valor,
                i.ChaveImportacao, null, i.DataVencimentoFatura, i.NumeroParcela, i.QuantidadeParcelas)).ToArray(),
            fixture.FormaPagamentoCartaoId, fixture.ContaGerencialDespesaId);
        var confirmed = await client.PostAsJsonAsync("/api/v1/faturas/importar/confirmar", request);
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync());
        (await confirmed.Content.ReadFromJsonAsync<ConfirmarImportacaoFaturaResponse>())!.ContasCriadas.Should().Be(4);
        var repeated = await client.PostAsJsonAsync("/api/v1/faturas/importar/confirmar", request);
        (await repeated.Content.ReadFromJsonAsync<ConfirmarImportacaoFaturaResponse>())!.ContasDuplicadas.Should().Be(4);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var items = await db.ContasPagar.IgnoreQueryFilters().AsNoTracking().Where(i => i.CartaoId == fixture.CartaoId).ToListAsync();
        items.Should().HaveCount(4);
        items.Should().OnlyContain(i => i.DataVencimento == new DateOnly(2026, 4, 13));
        items.Sum(i => i.ValorLiquido).Should().Be(380m);
        items.Should().OnlyContain(i => i.StatusContaId == ControleFinanceiro.Domain.Financeiro.StatusConta.EmFaturaId);
        items.Should().Contain(i => i.NumeroParcela == 4 && i.QuantidadeParcelas == 6);

    }

    [Fact]
    public async Task Swagger_ExpoeMetadadosDaImportacaoBradesco()
    {
        using var client = _factory.CreateClient();
        var json = await client.GetStringAsync("/swagger/v1/swagger.json");
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        foreach (var name in new[] { "ImportacaoFaturaItemPreview", "ImportacaoFaturaItemConfirmar" })
        {
            var properties = schemas.GetProperty(name).GetProperty("properties");
            properties.TryGetProperty("dataVencimentoFatura", out _).Should().BeTrue();
            properties.TryGetProperty("numeroParcela", out _).Should().BeTrue();
            properties.TryGetProperty("quantidadeParcelas", out _).Should().BeTrue();
        }
        if (Environment.GetEnvironmentVariable("CF_EXPORT_OPENAPI") is { Length: > 0 } destination)
            await File.WriteAllTextAsync(destination, json);
    }

    [Fact]
    public async Task PreviewEConfirmar_CsvComDuasComprasIdenticas_ImportaAsDuasSemErro()
    {
        // INT-27: duas corridas de R$ 12,00 no mesmo dia recebiam a mesma chave e violavam o índice único.
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);

        const string csv = "data,descricao,valor\n" +
                           "2026-04-05,Uber,\"12,00\"\n" +
                           "2026-04-05,Uber,\"12,00\"";

        async Task<ImportacaoFaturaPreviewResponse> PreviewAsync()
        {
            using var form = new MultipartFormDataContent();
            var arquivo = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
            arquivo.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
            form.Add(arquivo, "arquivo", "fatura.csv");
            var resposta = await client.PostAsync($"/api/v1/faturas/importar/preview?cartaoId={fixture.CartaoId}", form);
            resposta.StatusCode.Should().Be(HttpStatusCode.OK);
            return (await resposta.Content.ReadFromJsonAsync<ImportacaoFaturaPreviewResponse>())!;
        }

        var preview = await PreviewAsync();
        preview.Itens.Select(i => i.ChaveImportacao).Should().OnlyHaveUniqueItems();

        var confirmarResp = await client.PostAsJsonAsync("/api/v1/faturas/importar/confirmar",
            new ConfirmarImportacaoFaturaRequest(
                CartaoId: fixture.CartaoId,
                FormaPagamentoId: fixture.FormaPagamentoCartaoId,
                RecebedorPadraoId: fixture.RecebedorId,
                ContaGerencialPadraoId: fixture.ContaGerencialDespesaId,
                Itens: preview.Itens
                    .Select(i => new ImportacaoFaturaItemConfirmar(i.DataTransacao, i.Descricao, i.Valor, i.ChaveImportacao))
                    .ToList()));

        confirmarResp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await confirmarResp.Content.ReadFromJsonAsync<ConfirmarImportacaoFaturaResponse>())!.ContasCriadas.Should().Be(2);
        (await PreviewAsync()).Itens.Should().OnlyContain(i => i.JaImportado);
    }
}
