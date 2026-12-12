using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.FinanceAI.Agente;
using FluentAssertions;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// CC-01: argumentos das consultas com tipo ou faixa errados voltam como VALIDACAO com o campo,
/// não como REGRA_NEGOCIO com mensagem do .NET; "6" (texto) é aceito como número.
/// </summary>
public sealed class FerramentasConsultaArgumentosTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    [Theory]
    [InlineData("buscar_contas_a_pagar")]
    [InlineData("buscar_contas_a_receber")]
    [InlineData("buscar_gastos_por_categoria")]
    [InlineData("buscar_gastos_por_membro")]
    [InlineData("buscar_movimentacoes")]
    [InlineData("buscar_resumo_mensal")]
    [InlineData("buscar_faturas_cartao")]
    public async Task MesForaDaFaixa_RetornaValidacaoNoCampo(string ferramenta)
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var saida = await ChamarAsync(scope.ServiceProvider, ferramenta, new { mes = 13, ano = 2026 });

            saida["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.Validacao, saida.ToJsonString());
            saida["campo"]!.GetValue<string>().Should().Be("mes");
        }
    }

    [Fact]
    public async Task MesComoTexto_EhAceito()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var saida = await ChamarAsync(scope.ServiceProvider, "buscar_contas_a_pagar", """{"mes":"6","ano":"2026"}""");

            saida["codigo"].Should().BeNull(saida.ToJsonString());
        }
    }

    [Fact]
    public async Task SemMesEAno_UsaMesAtual()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var saida = await ChamarAsync(scope.ServiceProvider, "buscar_resumo_mensal", "{}");

            saida["codigo"].Should().BeNull(saida.ToJsonString());
        }
    }

    [Fact]
    public async Task LimiteZero_RetornaValidacao()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var saida = await ChamarAsync(scope.ServiceProvider, "buscar_movimentacoes", new { limite = 0 });

            saida["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.Validacao, saida.ToJsonString());
            saida["campo"]!.GetValue<string>().Should().Be("limite");
        }
    }

    [Fact]
    public async Task CompararMeses_MesInvalido_RetornaValidacao()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var saida = await ChamarAsync(scope.ServiceProvider, "comparar_meses", new { mes1 = 0, mes2 = 5 });

            saida["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.Validacao, saida.ToJsonString());
            saida["campo"]!.GetValue<string>().Should().Be("mes1");
        }
    }
}
