using ControleFinanceiro.Application.Cadastros.ContasGerenciais;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Application.Financeiro.Status;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ControleFinanceiro.Api.Tests.Identidade;

/// <summary>
/// TST-01: serviços que escrevem com ExecuteUpdate ou leem com IgnoreQueryFilters, rodando no workspace de
/// uma família, não podem tocar nos dados da outra.
/// </summary>
public sealed class TenantIsolationServicosTests(TenantIsolationRotasTests.CenarioDuasFamilias cenario)
    : IClassFixture<TenantIsolationRotasTests.CenarioDuasFamilias>
{
    private AsyncServiceScope EscopoDaFamilia(Guid familiaId)
    {
        var scope = cenario.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().DefinirWorkspaceCorrente(familiaId);
        return scope;
    }

    private async Task<Guid> StatusAsync(Guid contaPagarId)
    {
        await using var scope = cenario.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.ContasPagar.IgnoreQueryFilters().Where(c => c.Id == contaPagarId)
            .Select(c => c.StatusContaId).SingleAsync();
    }

    [Fact]
    public async Task MarcarContasVencidas_ComExecuteUpdate_SoAtingeAFamiliaDoWorkspace()
    {
        var ontem = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-3);
        var vencidaA = await TenantIsolationRotasTests.CenarioDuasFamilias.CriarContaPagarAsync(
            cenario.Maria, cenario.CadastrosA, "Vencida da família A", ontem);
        var vencidaB = await TenantIsolationRotasTests.CenarioDuasFamilias.CriarContaPagarAsync(
            cenario.Pedro, cenario.CadastrosB, "Vencida da família B", ontem);

        await using (var scope = EscopoDaFamilia(cenario.A.FamiliaId))
        {
            var atualizadas = await scope.ServiceProvider.GetRequiredService<AtualizacaoStatusContasService>()
                .MarcarContasVencidasAsync(CancellationToken.None);
            atualizadas.Should().Be(1);
        }

        (await StatusAsync(vencidaA)).Should().Be(StatusConta.VencidaId);
        (await StatusAsync(vencidaB)).Should().Be(StatusConta.PendenteId, "o ExecuteUpdate respeita o filtro de família");
    }

    [Fact]
    public async Task RegistrarConsumoLlm_ComIgnoreQueryFilters_SoSomaNaFamiliaInformada()
    {
        await using (var scope = EscopoDaFamilia(cenario.B.FamiliaId))
        {
            await scope.ServiceProvider.GetRequiredService<IOrcamentoAgenteService>()
                .RegistrarAsync(cenario.B.FamiliaId, new LlmUsage(10, 5), CancellationToken.None);
        }

        await using (var scope = EscopoDaFamilia(cenario.A.FamiliaId))
        {
            var orcamento = scope.ServiceProvider.GetRequiredService<IOrcamentoAgenteService>();
            await orcamento.RegistrarAsync(cenario.A.FamiliaId, new LlmUsage(100, 50), CancellationToken.None);
            await orcamento.RegistrarAsync(cenario.A.FamiliaId, new LlmUsage(100, 50), CancellationToken.None);
        }

        await using var leitura = cenario.Services.CreateAsyncScope();
        var db = leitura.ServiceProvider.GetRequiredService<AppDbContext>();
        var consumos = await db.ConsumosLlmDiarios.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.FamiliaId == cenario.A.FamiliaId || c.FamiliaId == cenario.B.FamiliaId)
            .ToDictionaryAsync(c => c.FamiliaId, c => (c.TokensEntrada, c.TokensSaida, c.Chamadas));

        consumos[cenario.A.FamiliaId].Should().Be((200L, 100L, 2));
        consumos[cenario.B.FamiliaId].Should().Be((10L, 5L, 1));
    }

    [Fact]
    public async Task SeedDeContasGerenciais_ComIgnoreQueryFilters_NaoReaproveitaNemAlteraContasDeOutraFamilia()
    {
        await using var leituraAntes = cenario.Services.CreateAsyncScope();
        var dbAntes = leituraAntes.ServiceProvider.GetRequiredService<AppDbContext>();
        var contasDeBAntes = await dbAntes.ContasGerenciais.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.FamiliaId == cenario.B.FamiliaId).Select(c => c.Id).OrderBy(id => id).ToArrayAsync();

        await using (var scope = EscopoDaFamilia(cenario.B.FamiliaId))
        {
            await scope.ServiceProvider.GetRequiredService<ContasGerenciaisPadraoSeedService>()
                .SeedAsync(cenario.B.FamiliaId, CancellationToken.None);
        }

        await using (var scope = EscopoDaFamilia(cenario.A.FamiliaId))
        {
            await scope.ServiceProvider.GetRequiredService<ContasGerenciaisPadraoSeedService>()
                .SeedAsync(cenario.A.FamiliaId, CancellationToken.None);
        }

        await using var leitura = cenario.Services.CreateAsyncScope();
        var db = leitura.ServiceProvider.GetRequiredService<AppDbContext>();
        var paisDeA = await db.ContasGerenciais.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.FamiliaId == cenario.A.FamiliaId && c.ContaPaiId != null)
            .Select(c => c.ContaPaiId!.Value).Distinct().ToArrayAsync();
        var idsDeB = await db.ContasGerenciais.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.FamiliaId == cenario.B.FamiliaId).Select(c => c.Id).ToArrayAsync();

        var codigosDeA = await db.ContasGerenciais.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.FamiliaId == cenario.A.FamiliaId && c.Codigo != null).Select(c => c.Codigo!).ToArrayAsync();
        var codigosDeB = await db.ContasGerenciais.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.FamiliaId == cenario.B.FamiliaId && c.Codigo != null).Select(c => c.Codigo!).ToArrayAsync();
        codigosDeA.Should().BeEquivalentTo(codigosDeB, "cada família tem o plano padrão completo e próprio");
        codigosDeA.Should().OnlyHaveUniqueItems();

        paisDeA.Should().NotIntersectWith(idsDeB, "a hierarquia de A não pode apontar para contas de B");
        idsDeB.Should().Contain(contasDeBAntes);
    }
}
