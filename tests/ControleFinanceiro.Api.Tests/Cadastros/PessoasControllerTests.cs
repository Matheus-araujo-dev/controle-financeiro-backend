using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using FluentAssertions;
using ControleFinanceiro.Infrastructure.Migrations;
using ControleFinanceiro.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Cadastros;

public sealed class PessoasControllerTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory = factory;

    [Fact]
    public async Task Post_DeveCriarPessoaEListarRegistro()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var createResponse = await client.PostAsJsonAsync("/api/v1/pessoas", new
        {
            nome = "Fornecedor Exemplo",
            tipoPessoa = "Juridica",
            cpfCnpj = "12.345.678/0001-90",
            email = "financeiro@example.com",
            telefone = "11999999999",
            observacao = "Cadastro inicial",
            chavesPix = new[]
            {
                new
                {
                    tipo = "Email",
                    chave = "pix@example.com",
                    padrao = true
                },
                new
                {
                    tipo = "Telefone",
                    chave = "(11) 98889-1273",
                    padrao = false
                }
            }
        });

        var created = await createResponse.Content.ReadFromJsonAsync<PessoaDetalheResponse>();
        var listResponse = await client.GetFromJsonAsync<PagedResponse<PessoaResumoResponse>>("/api/v1/pessoas?search=fornecedor");

        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        created.Should().NotBeNull();
        created!.CpfCnpj.Should().Be("12345678000190");
        created.ChavesPix.Should().ContainSingle(item => item.Tipo == "Email" && item.Chave == "pix@example.com");
        created.ChavesPix.Should().ContainSingle(item => item.Tipo == "Telefone" && item.Chave == "11988891273");
        listResponse.Should().NotBeNull();
        listResponse!.Items.Should().ContainSingle(item =>
            item.Nome == "Fornecedor Exemplo" &&
            item.CpfCnpj == "12345678000190");
    }

    [Fact]
    public async Task PatchInativar_DeveMarcarPessoaComoInativa()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var createResponse = await client.PostAsJsonAsync("/api/v1/pessoas", new
        {
            nome = "Cliente Exemplo",
            tipoPessoa = "Fisica"
        });

        var created = await createResponse.Content.ReadFromJsonAsync<PessoaDetalheResponse>();

        var patchResponse = await client.PatchAsync($"/api/v1/pessoas/{created!.Id}/inativar", null);
        var updated = await patchResponse.Content.ReadFromJsonAsync<PessoaDetalheResponse>();

        patchResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        updated.Should().NotBeNull();
        updated!.Ativo.Should().BeFalse();
    }

    [Fact]
    public async Task Put_DeveAtualizarChavesPixDaPessoa()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var createResponse = await client.PostAsJsonAsync("/api/v1/pessoas", new
        {
            nome = "Cliente Exemplo",
            tipoPessoa = "Fisica",
            chavesPix = new[]
            {
                new
                {
                    tipo = "Email",
                    chave = "pix@example.com"
                }
            }
        });

        var created = await createResponse.Content.ReadFromJsonAsync<PessoaDetalheResponse>();

        var updateResponse = await client.PutAsJsonAsync($"/api/v1/pessoas/{created!.Id}", new
        {
            nome = "Cliente Exemplo",
            tipoPessoa = "Fisica",
            cpfCnpj = (string?)null,
            email = (string?)null,
            telefone = (string?)null,
            observacao = "Atualizada",
            chavesPix = new[]
            {
                new
                {
                    tipo = "CpfCnpj",
                    chave = "437.782.098-25",
                    padrao = false
                },
                new
                {
                    tipo = "Aleatoria",
                    chave = "550e8400-e29b-41d4-a716-446655440000",
                    padrao = true
                }
            }
        });

        var updated = await updateResponse.Content.ReadFromJsonAsync<PessoaDetalheResponse>();

        updateResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        updated.Should().NotBeNull();
        updated!.Observacao.Should().Be("Atualizada");
        updated.ChavesPix.Should().HaveCount(2);
        updated.ChavesPix.Should().ContainSingle(item => item.Tipo == "CpfCnpj" && item.Chave == "43778209825");
        updated.ChavesPix.Should().ContainSingle(item => item.Tipo == "Aleatoria" && item.Chave == "550e8400-e29b-41d4-a716-446655440000");
    }

    [Fact]
    public async Task Post_ComVariasChavesSemPadrao_Retorna400ComMensagemClara()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/pessoas", new
        {
            nome = "Sem Padrao",
            tipoPessoa = "Fisica",
            chavesPix = new[]
            {
                new { tipo = "Email", chave = "a@example.com", padrao = false },
                new { tipo = "Telefone", chave = "11999998888", padrao = false }
            }
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("marque qual");
    }

    [Fact]
    public async Task Put_RemovendoAChavePadrao_ComOutrasRestantes_Retorna400_EUnicaChaveViraPadrao()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var createResponse = await client.PostAsJsonAsync("/api/v1/pessoas", new
        {
            nome = "Com Padrao",
            tipoPessoa = "Fisica",
            chavesPix = new[]
            {
                new { tipo = "Email", chave = "a@example.com", padrao = true },
                new { tipo = "Telefone", chave = "11999998888", padrao = false },
                new { tipo = "Aleatoria", chave = "550e8400-e29b-41d4-a716-446655440000", padrao = false }
            }
        });
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await createResponse.Content.ReadFromJsonAsync<PessoaDetalheResponse>();

        var semPadrao = await client.PutAsJsonAsync($"/api/v1/pessoas/{created!.Id}", new
        {
            nome = "Com Padrao",
            tipoPessoa = "Fisica",
            chavesPix = new[]
            {
                new { tipo = "Telefone", chave = "11999998888", padrao = false },
                new { tipo = "Aleatoria", chave = "550e8400-e29b-41d4-a716-446655440000", padrao = false }
            }
        });
        semPadrao.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await semPadrao.Content.ReadAsStringAsync()).Should().Contain("marque qual");

        var umaSo = await client.PutAsJsonAsync($"/api/v1/pessoas/{created.Id}", new
        {
            nome = "Com Padrao",
            tipoPessoa = "Fisica",
            chavesPix = new[] { new { tipo = "Telefone", chave = "11999998888", padrao = false } }
        });
        umaSo.StatusCode.Should().Be(HttpStatusCode.OK);
        var atualizada = await umaSo.Content.ReadFromJsonAsync<PessoaDetalheResponse>();
        atualizada!.ChavesPix.Single().Padrao.Should().BeTrue();
    }

    [Fact]
    public async Task MigracaoChavePixUnicaPadrao_MarcaSoAChaveUnica_ENaoEscolhePorQuemTemVarias_EIdempotente()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();

        var uma = await (await client.PostAsJsonAsync("/api/v1/pessoas", new
        {
            nome = "Uma Chave", tipoPessoa = "Fisica",
            chavesPix = new[] { new { tipo = "Email", chave = "uma@example.com", padrao = true } }
        })).Content.ReadFromJsonAsync<PessoaDetalheResponse>();
        var varias = await (await client.PostAsJsonAsync("/api/v1/pessoas", new
        {
            nome = "Varias Chaves", tipoPessoa = "Fisica",
            chavesPix = new[]
            {
                new { tipo = "Email", chave = "varias@example.com", padrao = true },
                new { tipo = "Telefone", chave = "11977776666", padrao = false }
            }
        })).Content.ReadFromJsonAsync<PessoaDetalheResponse>();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Simula o legado: ninguém marcado como padrão.
        await db.Database.ExecuteSqlRawAsync("UPDATE pessoas_chaves_pix SET \"Padrao\" = FALSE");

        await db.Database.ExecuteSqlRawAsync(ChavePixUnicaPadrao.Sql);
        await db.Database.ExecuteSqlRawAsync(ChavePixUnicaPadrao.Sql);

        var chaves = await db.PessoasChavesPix.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        chaves.Single(c => c.PessoaId == uma!.Id).Padrao.Should().BeTrue();
        chaves.Where(c => c.PessoaId == varias!.Id).Should().HaveCount(2).And.OnlyContain(c => !c.Padrao);
    }

    private sealed record PagedResponse<T>(IReadOnlyCollection<T> Items, int Page, int PageSize, int TotalItems, int TotalPages);

    private sealed record PessoaResumoResponse(Guid Id, string Nome, string TipoPessoa, string? CpfCnpj, string? Email, string? Telefone, bool Ativo);

    private sealed record PessoaDetalheResponse(
        Guid Id,
        string Nome,
        string TipoPessoa,
        string? CpfCnpj,
        string? Email,
        string? Telefone,
        string? Observacao,
        bool Ativo,
        IReadOnlyCollection<PessoaChavePixResponse> ChavesPix);

    private sealed record PessoaChavePixResponse(string Tipo, string Chave, bool Padrao);
}
