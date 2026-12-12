using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Infrastructure;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.Configuration;

/// <summary>
/// LOG-03: as chaves do Data Protection ficavam no disco do container e a chave de LLM da
/// família ficava ilegível a cada deploy. Elas precisam ficar no banco.
/// </summary>
public sealed class DataProtectionPersistenciaTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    [Fact]
    public async Task ChavesDoDataProtection_SaoGravadasNoBancoELidasPorOutroContainer()
    {
        await factory.ResetDatabaseAsync();

        var opcoes = factory.Services.GetRequiredService<IOptions<KeyManagementOptions>>().Value;
        opcoes.XmlRepository.Should().NotBeNull();
        opcoes.XmlRepository!.GetType().Name.Should().StartWith("EntityFrameworkCoreXmlRepository");

        var protegido = factory.Services.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("teste-persistencia").Protect("sk-da-familia");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.DataProtectionKeys.CountAsync()).Should().BeGreaterThan(0);

        if (!CustomWebApplicationFactory.UsesPostgres)
        {
            return;
        }

        // Um container novo (sem nada em disco) lê as mesmas chaves do banco.
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(db.Database.GetConnectionString()));
        services.AddDataProtection()
            .SetApplicationName(DependencyInjection.NomeAplicacaoDataProtection)
            .PersistKeysToDbContext<AppDbContext>();
        using var outroContainer = services.BuildServiceProvider();

        outroContainer.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("teste-persistencia").Unprotect(protegido)
            .Should().Be("sk-da-familia");
    }
}
