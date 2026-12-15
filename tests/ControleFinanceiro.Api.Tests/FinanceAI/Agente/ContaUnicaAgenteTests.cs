using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// MCP: com 'divisaoEntrePagadores' o agente precisa dizer o modo ("cada" ou "unica"); em "unica" é
/// gravada uma conta só no principal com a cota de cada participante.
/// </summary>
public sealed class ContaUnicaAgenteTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private static async Task<(Pessoa Ana, Pessoa Bruno)> CriarMembrosAsync(IServiceProvider services)
    {
        var db = services.GetRequiredService<IAppDbContext>();
        var ana = Pessoa.Criar("Ana Membro", TipoPessoa.Fisica, null, null, null, null, [], true, ehPagador: true, ehRecebedor: true);
        var bruno = Pessoa.Criar("Bruno Membro", TipoPessoa.Fisica, null, null, null, null, [], true, ehPagador: true, ehRecebedor: true);
        db.Pessoas.AddRange(ana, bruno);
        await db.SaveChangesAsync();
        db.LimparChangeTracker();
        return (ana, bruno);
    }

    private static object[] Divisao(decimal? valorAna = null, decimal? valorBruno = null) =>
    [
        new { pagador = "Ana Membro", valor = valorAna },
        new { pagador = "Bruno Membro", valor = valorBruno }
    ];

    [Fact]
    public async Task Despesa_DivisaoSemModo_DevePerguntarOModo()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            await CriarMembrosAsync(scope.ServiceProvider);

            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Mercado dividido",
                valor = 100m,
                recebedor = "Fornecedor Fase 3",
                categoria = "Administrativo",
                formaPagamento = "Pix manual",
                divisaoEntrePagadores = Divisao()
            });

            Status(resumo).Should().Be("incompleto", resumo.ToJsonString());
            Campos(resumo).Should().Contain("modoDivisao");
            resumo.ToJsonString().Should().Contain("unica");
        }
    }

    [Fact]
    public async Task Despesa_ModoInvalidoOuSemDivisao_DeveTratar()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            await CriarMembrosAsync(scope.ServiceProvider);

            var invalido = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Mercado",
                valor = 100m,
                recebedor = "Fornecedor Fase 3",
                categoria = "Administrativo",
                formaPagamento = "Pix manual",
                modoDivisao = "metade",
                divisaoEntrePagadores = Divisao()
            });
            Campos(invalido).Should().Contain("modoDivisao");

            var semDivisao = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Mercado",
                valor = 100m,
                recebedor = "Fornecedor Fase 3",
                categoria = "Administrativo",
                formaPagamento = "Pix manual",
                modoDivisao = "unica"
            });
            Status(semDivisao).Should().Be("aguardando_confirmacao", semDivisao.ToJsonString());
            semDivisao.ToJsonString().Should().Contain("modoDivisao");
        }
    }

    [Fact]
    public async Task Despesa_ModoUnica_DeveCriarUmaContaComCotasNoPagadorInformado()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var (ana, bruno) = await CriarMembrosAsync(scope.ServiceProvider);
            var args = new
            {
                descricao = "Mercado único",
                valor = 300m,
                recebedor = "Fornecedor Fase 3",
                categoria = "Administrativo",
                formaPagamento = "Pix manual",
                pagador = "Bruno Membro",
                modoDivisao = "unica",
                divisaoEntrePagadores = Divisao(200m, 100m)
            };

            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", args);
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            Preenchido(resumo, "principalDivisao").Should().Be("Bruno Membro");
            Preenchido(resumo, "divisaoEntrePagadores").Should().Contain("Ana Membro").And.Contain("200");

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", args);
            concluido["resultado"]!["modoDivisao"]!.GetValue<string>().Should().Be("unica");
            concluido["resultado"]!["participantes"]!.AsArray().Should().HaveCount(2);

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Descricao == "Mercado único");
            conta.PagadorId.Should().Be(bruno.Id);
            conta.GrupoPagadoresId.Should().BeNull();
            (await db.ParticipantesConta.AsNoTracking().SingleAsync(p => p.ContaPagarId == conta.Id && p.PessoaId == ana.Id))
                .Valor.Should().Be(200m);
        }
    }

    [Fact]
    public async Task Receita_ModoUnica_DeveCriarUmaContaNoPrimeiroPagadorDaDivisao()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var (ana, bruno) = await CriarMembrosAsync(scope.ServiceProvider);
            var args = new
            {
                descricao = "Aluguel recebido",
                valor = 1000m,
                formaPagamento = "Pix manual",
                modoDivisao = "unica",
                divisaoEntrePagadores = Divisao()
            };

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "criar_recebimento", args);
            concluido["resultado"]!["participantes"]!.AsArray().Should().HaveCount(2);

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Descricao == "Aluguel recebido");
            conta.PagadorId.Should().Be(ana.Id);
            conta.GrupoRecebedoresId.Should().BeNull();
            (await db.ParticipantesConta.AsNoTracking().Where(p => p.ContaReceberId == conta.Id).SumAsync(p => p.Valor)).Should().Be(1000m);
            (await db.ParticipantesConta.AsNoTracking().SingleAsync(p => p.PessoaId == bruno.Id)).Valor.Should().Be(500m);
        }
    }

    [Fact]
    public async Task Schema_CriarLancamentoERecebimento_DevemExporModoDivisao()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            foreach (var nome in new[] { "criar_lancamento", "criar_recebimento", "criar_item_conciliacao" })
            {
                var tool = scope.ServiceProvider.GetServices<IFinanceTool>().SingleOrDefault(t => t.Name == nome);
                if (tool is null) continue;
                tool.InputSchema.Should().Contain("modoDivisao", nome).And.Contain("unica");
            }
        }
    }

    [Fact]
    public async Task Despesa_DivisaoSemModo_DeveOferecerUnicaPrimeiroComExplicacao()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            await CriarMembrosAsync(scope.ServiceProvider);

            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Internet dividida",
                valor = 120m,
                recebedor = "Fornecedor Fase 3",
                categoria = "Administrativo",
                formaPagamento = "Pix manual",
                divisaoEntrePagadores = Divisao()
            });

            var pendencia = resumo["faltando"]!.AsArray().Single(p => p!["campo"]!.GetValue<string>() == "modoDivisao")!;
            pendencia["opcoes"]![0]!["valor"]!.GetValue<string>().Should().Be("unica");
            pendencia["opcoes"]![1]!["valor"]!.GetValue<string>().Should().Be("cada");
            pendencia["mensagem"]!.GetValue<string>().Should().Contain("não aceita recorrência");
        }
    }

    [Theory]
    [InlineData("criar_lancamento")]
    [InlineData("criar_recebimento")]
    public async Task RecorrenteComModoCada_DeveOrientarReenviarComUnicaECitarOManual(string ferramenta)
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            await CriarMembrosAsync(scope.ServiceProvider);

            var resumo = await ChamarAsync(scope.ServiceProvider, ferramenta, new
            {
                descricao = "Internet mensal",
                valor = 120m,
                formaPagamento = "Pix manual",
                modoDivisao = "cada",
                recorrente = true,
                divisaoEntrePagadores = Divisao()
            });

            Status(resumo).Should().Be("incompleto", resumo.ToJsonString());
            var pendencia = resumo["faltando"]!.AsArray().Single(p => p!["campo"]!.GetValue<string>() == "modoDivisao")!;
            pendencia["mensagem"]!.GetValue<string>().Should()
                .Contain("modoDivisao \"unica\"")
                .And.Contain($"consultar_manual('{ferramenta}', 'divisao')");
        }
    }

    [Fact]
    public async Task Schema_ModoDivisao_DeveExplicarQuandoUsarCadaModoSemPadrao()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var tool = scope.ServiceProvider.GetServices<IFinanceTool>().Single(t => t.Name == "criar_lancamento");
            var descricao = System.Text.Json.Nodes.JsonNode.Parse(tool.InputSchema)!["properties"]!["modoDivisao"]!["description"]!.GetValue<string>();

            descricao.Should().Contain("sem padrão").And.Contain("UMA cobrança").And.Contain("não aceita recorrência")
                .And.Contain("consultar_manual('criar_lancamento', 'divisao')");
        }
    }
}
