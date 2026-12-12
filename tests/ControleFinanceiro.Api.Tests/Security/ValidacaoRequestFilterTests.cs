using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.Security;

/// <summary>
/// SEG-10: os validators FluentValidation registrados precisam rodar antes do controller
/// e devolver 400 com o erro de cada campo.
/// </summary>
public sealed class ValidacaoRequestFilterTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private static object ContaPagar(int parcelas, decimal desconto, string descricao) => new
    {
        dataEmissao = "2026-01-10",
        recebedorId = Guid.NewGuid(),
        dataVencimento = "2026-01-20",
        formaPagamentoId = Guid.NewGuid(),
        valorOriginal = 100m,
        valorDesconto = desconto,
        valorJuros = 0m,
        valorMulta = 0m,
        quantidadeParcelas = parcelas,
        descricao,
        rateios = new[] { new { contaGerencialId = Guid.NewGuid(), valor = 100m - desconto } }
    };

    [Fact]
    public async Task CriarContaPagar_ComRegrasDoValidator_DeveRetornar400ComErrosPorCampo()
    {
        using var client = factory.CreateClient();

        var resposta = await client.PostAsJsonAsync(
            "/api/v1/contas-pagar",
            ContaPagar(parcelas: 361, desconto: -1m, descricao: new string('x', 201)));

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var erro = await resposta.Content.ReadFromJsonAsync<JsonElement>();
        erro.GetProperty("code").GetString().Should().Be("VALIDATION_ERROR");
        var erros = erro.GetProperty("errors");
        erros.TryGetProperty("QuantidadeParcelas", out _).Should().BeTrue();
        erros.TryGetProperty("ValorDesconto", out _).Should().BeTrue();
        erros.TryGetProperty("Descricao", out _).Should().BeTrue();
    }

    [Fact]
    public async Task AtualizarContaPagar_SemIdNoCorpo_NaoRejeitaPeloValidator()
    {
        // O id vem da rota; o frontend não manda "id" no corpo do PUT.
        using var client = factory.CreateClient();

        var resposta = await client.PutAsJsonAsync(
            $"/api/v1/contas-pagar/{Guid.NewGuid()}",
            ContaPagar(parcelas: 1, desconto: 0m, descricao: "Conta"));

        var corpo = await resposta.Content.ReadAsStringAsync();
        corpo.Should().NotContain("\"Id\"");
    }

    [Fact]
    public async Task LiquidarContaReceber_ValorZero_DeveRetornar400DoValidator()
    {
        using var client = factory.CreateClient();

        var resposta = await client.PostAsJsonAsync(
            $"/api/v1/contas-receber/{Guid.NewGuid()}/liquidar",
            new { valorLiquidacao = 0m, dataLiquidacao = "2026-01-10", contaBancariaId = Guid.NewGuid() });

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var erro = await resposta.Content.ReadFromJsonAsync<JsonElement>();
        erro.GetProperty("errors").TryGetProperty("ValorLiquidacao", out _).Should().BeTrue();
    }
}
