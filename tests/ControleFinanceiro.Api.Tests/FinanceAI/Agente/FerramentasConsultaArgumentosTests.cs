using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.FinanceAI.Agente;
using System.Net.Http.Json;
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

    [Fact]
    public async Task SaldoAtual_FiltraPelaContaInformada()
    {
        var (scope, ids) = await PrepararAsync();
        using (var client = Factory.CreateClient())
        {
            var outra = await client.PostAsJsonAsync("/api/v1/contas-bancarias", new
            {
                nome = "Conta reserva",
                banco = "Banco Exemplo",
                agencia = "0001",
                numeroConta = "99999-9",
                tipoConta = "Corrente",
                saldoInicial = 500m,
                dataSaldoInicial = "2026-04-01",
                ativo = true
            });
            outra.EnsureSuccessStatusCode();
        }

        await using (scope)
        {
            var saida = await ChamarAsync(scope.ServiceProvider, "buscar_saldo_atual", new { contaBancariaId = ids.ContaBancariaId });

            var contas = saida["contas"]!.AsArray();
            contas.Should().ContainSingle(saida.ToJsonString());
            contas[0]!["id"]!.GetValue<Guid>().Should().Be(ids.ContaBancariaId);
        }
    }

    [Fact]
    public async Task SaldoAtual_ContaInexistente_RetornaReferenciaNaoEncontrada()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var saida = await ChamarAsync(scope.ServiceProvider, "buscar_saldo_atual", new { contaBancariaId = "nubank" });

            saida["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.ReferenciaNaoEncontrada, saida.ToJsonString());
            saida["campo"]!.GetValue<string>().Should().Be("contaBancariaId");
        }
    }
}
