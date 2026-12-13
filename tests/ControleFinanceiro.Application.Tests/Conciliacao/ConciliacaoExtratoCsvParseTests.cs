using System.Text;
using ControleFinanceiro.Application.Conciliacao;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Conciliacao;

public sealed class ConciliacaoExtratoCsvParseTests
{
    [Theory]
    [InlineData("1234.56", "1234.56")]
    [InlineData("-35.90", "-35.90")]
    [InlineData("1.234,56", "1234.56")]
    [InlineData("-35,90", "-35.90")]
    public void ParseCsv_DeveLerValorEmPtBrOuEnUs(string bruto, string esperado)
    {
        var csv = $"data;descricao;valor;documento\n01/06/2026;Mercado;{bruto};123";
        using var buffer = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        var transacoes = ConciliacaoAppService.ParseCsv(buffer);

        transacoes.Transacoes.Should().ContainSingle()
            .Which.Valor.Should().Be(decimal.Parse(esperado, System.Globalization.CultureInfo.InvariantCulture));
    }
}
