using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Identidade;

/// <summary>
/// R2-BE-40: o e-mail é único entre usuários. Quando o Google confirma o mesmo endereço para outra
/// conta (subject novo), o cadastro antigo perde o e-mail e nada é herdado.
/// </summary>
public sealed class EmailUnicoDeUsuarioTests
{
    [Fact]
    public async Task Login_ComMesmoEmailEmOutraContaGoogle_LiberaOEmailDoCadastroAntigoENaoHerdaAFamilia()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (_, antiga) = await host.EntrarAsync("bia");

        var (_, nova) = await host.EntrarAsync("recriada-bia");

        nova.Usuario.Id.Should().NotBe(antiga.Usuario.Id);
        nova.Usuario.Email.Should().Be("bia@example.com");
        nova.Usuario.Familia.Id.Should().NotBe(antiga.Usuario.Familia.Id, "a conta nova não herda a família da antiga");

        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var usuarios = await db.Usuarios.AsNoTracking().ToListAsync();
        usuarios.Should().HaveCount(2);
        usuarios.Single(u => u.Id == antiga.Usuario.Id).Email
            .Should().Be($"email-reatribuido-{antiga.Usuario.Id:N}@anonimizado.local");
        usuarios.Select(u => u.Email).Should().OnlyHaveUniqueItems();
    }
}
