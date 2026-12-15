using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Pessoa/categoria inativa não aparece nas opções nem é aceita em lançamento (nome ou ID,
/// tela/REST e MCP), e pessoa sem vínculos pode ser excluída de verdade — com vínculos, não.
/// Caso concreto: a duplicada "Pet love" inativada, com a "Petlove" ativa.
/// </summary>
public sealed class InativosEExclusaoPessoaTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private async Task<Guid> CriarPessoaAsync(HttpClient client, string nome, bool inativar = false)
    {
        var response = await client.PostAsJsonAsync("/api/v1/pessoas", new { nome, tipoPessoa = "Juridica" });
        response.EnsureSuccessStatusCode();
        var criada = await response.Content.ReadFromJsonAsync<IdResponse>();
        if (inativar)
        {
            var patch = await client.PatchAsync($"/api/v1/pessoas/{criada!.Id}/inativar", null);
            patch.EnsureSuccessStatusCode();
        }

        return criada!.Id;
    }

    private sealed record IdResponse(Guid Id);

    [Fact]
    public async Task Lancamento_ParaPessoaInativaPorNome_DevePedirOutraPessoaSemCriarNemCadastrarDuplicada()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            await CriarPessoaAsync(client, "Petlove");
            var inativaId = await CriarPessoaAsync(client, "Pet love", inativar: true);

            // Inativa não aparece nas opções de pessoas.
            var lista = await ChamarAsync(scope.ServiceProvider, "listar_pessoas", new { nome = "Pet" });
            lista["pessoas"]!.AsArray().Select(p => p!["nome"]!.GetValue<string>())
                .Should().Contain("Petlove").And.NotContain("Pet love");

            var resposta = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Ração",
                valor = 100,
                recebedor = "Pet love",
                categoria = "Despesa Operacional",
                formaPagamento = "pix"
            });

            Status(resposta).Should().Be("incompleto", resposta.ToJsonString());
            resposta["faltando"]!.AsArray()
                .Select(p => p!["mensagem"]!.GetValue<string>())
                .Should().Contain(m => m.Contains("Pet love") && m.Contains("inativa"));

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().CountAsync(c => c.RecebedorId == inativaId)).Should().Be(0);
            (await db.Pessoas.AsNoTracking().CountAsync(p => p.Nome == "Pet love")).Should().Be(1);
        }
    }

    [Fact]
    public async Task Lancamento_ParaPessoaInativaPorId_DeveSerRecusadoNoMcpENaApi()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var inativaId = await CriarPessoaAsync(client, "Fornecedor Inativo", inativar: true);

            var resposta = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Serviço",
                valor = 50,
                recebedor = inativaId.ToString(),
                categoria = "Despesa Operacional",
                formaPagamento = "pix"
            });
            Status(resposta).Should().Be("incompleto", resposta.ToJsonString());
            resposta["faltando"]!.AsArray()
                .Select(p => p!["mensagem"]!.GetValue<string>())
                .Should().Contain(m => m.Contains("inativa"));

            // Mesma trava na tela/REST (serviço compartilhado).
            var post = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
            {
                dataEmissao = "2026-04-04",
                pagadorId = fixture.MembroId,
                recebedorId = inativaId,
                dataVencimento = "2026-04-20",
                formaPagamentoId = fixture.FormaPagamentoManualId,
                valorOriginal = 50m,
                quantidadeParcelas = 1,
                descricao = "Serviço",
                rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 50m } }
            });
            post.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await post.Content.ReadAsStringAsync()).Should().Contain("inativa");
        }
    }

    [Fact]
    public async Task Lancamento_ComCategoriaInativaPorNomeEId_DeveSerRecusado()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var categoriaResponse = await client.PostAsJsonAsync("/api/v1/contas-gerenciais", new
            {
                codigo = "INAT",
                descricao = "Categoria Inativa",
                tipo = "Despesa",
                contaPaiId = (string?)null,
                ativo = false
            });
            categoriaResponse.EnsureSuccessStatusCode();
            var categoria = await categoriaResponse.Content.ReadFromJsonAsync<IdResponse>();

            foreach (var termo in new[] { "Categoria Inativa", categoria!.Id.ToString() })
            {
                var resposta = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
                {
                    descricao = "Compra",
                    valor = 30,
                    recebedor = "Fornecedor Fase 3",
                    categoria = termo,
                    formaPagamento = "pix"
                });
                Status(resposta).Should().Be("incompleto", resposta.ToJsonString());
                resposta["faltando"]!.AsArray()
                    .Select(p => p!["mensagem"]!.GetValue<string>())
                    .Should().Contain(m => m.Contains("inativa"));
            }

            var post = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
            {
                dataEmissao = "2026-04-04",
                pagadorId = fixture.MembroId,
                recebedorId = fixture.RecebedorId,
                dataVencimento = "2026-04-20",
                formaPagamentoId = fixture.FormaPagamentoManualId,
                valorOriginal = 30m,
                quantidadeParcelas = 1,
                descricao = "Compra",
                rateios = new[] { new { contaGerencialId = categoria.Id, valor = 30m } }
            });
            post.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await post.Content.ReadAsStringAsync()).Should().Contain("Categoria Inativa").And.Contain("inativa");
        }
    }

    [Fact]
    public async Task ExcluirPessoa_SemVinculos_DeveExcluirNaApiENoMcp()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var semVinculoId = await CriarPessoaAsync(client, "Duplicada Sem Uso", inativar: true);

            var delete = await client.DeleteAsync($"/api/v1/pessoas/{semVinculoId}");
            delete.StatusCode.Should().Be(HttpStatusCode.NoContent);
            (await client.GetAsync($"/api/v1/pessoas/{semVinculoId}")).StatusCode
                .Should().Be(HttpStatusCode.NotFound);

            // Pelo MCP, pelo nome exato da inativa, com confirmação em duas etapas.
            await CriarPessoaAsync(client, "Petlove");
            await CriarPessoaAsync(client, "Pet love", inativar: true);
            var resumo = await ChamarAsync(scope.ServiceProvider, "gerenciar_pessoa",
                new { acao = "excluir", pessoaId = "Pet love" });
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());

            await using var conferencia = NovoEscopo();
            var dbConferencia = conferencia.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await dbConferencia.Pessoas.AsNoTracking().CountAsync(p => p.Nome == "Pet love")).Should().Be(1);

            var concluido = await ChamarAsync(scope.ServiceProvider, "gerenciar_pessoa", new
            {
                acao = "excluir",
                pessoaId = "Pet love",
                confirmacao = resumo["confirmacao"]!.GetValue<string>()
            });
            concluido["sucesso"]!.GetValue<bool>().Should().BeTrue(concluido.ToJsonString());
            concluido["mensagem"]!.GetValue<string>().Should().Contain("excluída");

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.Pessoas.AsNoTracking().CountAsync(p => p.Nome == "Pet love")).Should().Be(0);
            (await db.Pessoas.AsNoTracking().CountAsync(p => p.Nome == "Petlove")).Should().Be(1);
        }
    }

    [Fact]
    public async Task ExcluirPessoa_ComVinculos_DeveRecusarNaApiENoMcp()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var post = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
            {
                dataEmissao = "2026-04-04",
                pagadorId = fixture.MembroId,
                recebedorId = fixture.RecebedorId,
                dataVencimento = "2026-04-20",
                formaPagamentoId = fixture.FormaPagamentoManualId,
                valorOriginal = 80m,
                quantidadeParcelas = 1,
                descricao = "Conta com vínculo",
                rateios = new[] { new { contaGerencialId = fixture.ContaGerencialDespesaId, valor = 80m } }
            });
            post.EnsureSuccessStatusCode();

            var delete = await client.DeleteAsync($"/api/v1/pessoas/{fixture.RecebedorId}");
            delete.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await delete.Content.ReadAsStringAsync()).Should().Contain("vínculos").And.Contain("Inative");

            var resumo = await ChamarAsync(scope.ServiceProvider, "gerenciar_pessoa",
                new { acao = "excluir", pessoaId = fixture.RecebedorId.ToString() });
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            var confirmado = await ChamarAsync(scope.ServiceProvider, "gerenciar_pessoa", new
            {
                acao = "excluir",
                pessoaId = fixture.RecebedorId.ToString(),
                confirmacao = resumo["confirmacao"]!.GetValue<string>()
            });
            confirmado["sucesso"]!.GetValue<bool>().Should().BeFalse(confirmado.ToJsonString());
            confirmado["erro"]!.GetValue<string>().Should().Contain("vínculos").And.Contain("Inative");

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.Pessoas.AsNoTracking().CountAsync(p => p.Id == fixture.RecebedorId)).Should().Be(1);
        }
    }
}
