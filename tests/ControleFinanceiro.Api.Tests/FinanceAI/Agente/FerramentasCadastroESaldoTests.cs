using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

public sealed class FerramentasCadastroESaldoTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    [Fact]
    public async Task GerenciarPessoa_CriarSemTipo_DeveSerSoRecebedorENaoMembro()
    {
        // PRD-04: "cadastra a Padaria do Zé" não pode virar membro da família (pagador e recebedor).
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var resumo = await ChamarAsync(scope.ServiceProvider, "gerenciar_pessoa", new { acao = "criar", nome = "Padaria do Zé" });
            await ChamarAsync(scope.ServiceProvider, "gerenciar_pessoa",
                new { acao = "criar", nome = "Padaria do Zé", confirmacao = resumo["confirmacao"]!.GetValue<string>() });

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var pessoa = await db.Pessoas.AsNoTracking().SingleAsync(p => p.Nome == "Padaria do Zé");
            pessoa.EhRecebedor.Should().BeTrue();
            pessoa.EhPagador.Should().BeFalse();
        }
    }

    [Fact]
    public async Task BuscarSaldoAtual_ComContaPorNome_DeveFiltrar()
    {
        // PRD-05: o filtro anunciado funciona, com ID ou nome (resolvido pelo executor).
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            using (var client = Factory.CreateClient())
            {
                var resp = await client.PostAsJsonAsync("/api/v1/contas-bancarias", new
                {
                    nome = "Carteira digital", banco = "Banco Dois", agencia = "0002", numeroConta = "222-1",
                    tipoConta = "Corrente", saldoInicial = 10m, dataSaldoInicial = "2026-04-01", ativo = true
                });
                resp.EnsureSuccessStatusCode();
            }

            var porNome = await ChamarAsync(scope.ServiceProvider, "buscar_saldo_atual", new { contaBancariaId = "Conta operacional" });
            porNome["contas"]!.AsArray().Should().ContainSingle()
                .Which!["id"]!.GetValue<string>().Should().Be(fixture.ContaBancariaId.ToString());

            var todas = await ChamarAsync(scope.ServiceProvider, "buscar_saldo_atual", new { });
            todas["contas"]!.AsArray().Count.Should().Be(2);
        }
    }
}
