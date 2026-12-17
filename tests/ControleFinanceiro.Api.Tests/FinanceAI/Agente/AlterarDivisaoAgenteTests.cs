using System.Globalization;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// alterar_lancamento: trocar a divisão da conta única (incluir/remover pessoas e cotas) ou removê-la,
/// pelo mesmo serviço da tela (Participantes do AtualizarContaPagar/ReceberRequest).
/// </summary>
public sealed class AlterarDivisaoAgenteTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private sealed record Membros(Pessoa Ana, Pessoa Bruno, Pessoa Carla);

    private static async Task<Membros> CriarMembrosAsync(IServiceProvider services)
    {
        var db = services.GetRequiredService<IAppDbContext>();
        Pessoa Membro(string nome) => Pessoa.Criar(nome, TipoPessoa.Fisica, null, null, null, null, [], true, ehPagador: true, ehRecebedor: true);
        var membros = new Membros(Membro("Ana Divisao"), Membro("Bruno Divisao"), Membro("Carla Divisao"));
        db.Pessoas.AddRange(membros.Ana, membros.Bruno, membros.Carla);
        await db.SaveChangesAsync();
        db.LimparChangeTracker();
        return membros;
    }

    private async Task<Guid> CriarDespesaAsync(IServiceProvider services, string descricao, decimal valor, object? divisao = null)
    {
        object args = divisao is null
            ? new { descricao, valor, recebedor = "Fornecedor Fase 3", categoria = "Administrativo", formaPagamento = "Pix manual", pagador = "Ana Divisao" }
            : new { descricao, valor, recebedor = "Fornecedor Fase 3", categoria = "Administrativo", formaPagamento = "Pix manual", pagador = "Ana Divisao", modoDivisao = "unica", divisaoEntrePagadores = divisao };
        var criado = await ConfirmarAsync(services, "criar_lancamento", args);
        return Guid.Parse(criado["resultado"]!["id"]!.GetValue<string>());
    }

    private static async Task<Dictionary<Guid, decimal>> CotasPagarAsync(IServiceProvider services, Guid contaId) =>
        await services.GetRequiredService<IAppDbContext>().ParticipantesConta.AsNoTracking()
            .Where(p => p.ContaPagarId == contaId).ToDictionaryAsync(p => p.PessoaId, p => p.Valor);

    [Fact]
    public async Task Pagar_SemDivisao_TresPessoasIguais_DeveMostrarAntesDepoisEGravarCotas()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var m = await CriarMembrosAsync(scope.ServiceProvider);
            var id = await CriarDespesaAsync(scope.ServiceProvider, "Internet sem divisão", 300m);
            var args = new
            {
                id,
                divisaoEntrePagadores = new[] { new { pagador = "Ana Divisao" }, new { pagador = "Bruno Divisao" }, new { pagador = "Carla Divisao" } }
            };

            var resumo = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", args);
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            Preenchido(resumo, "divisaoEntrePagadores").Should().StartWith("sem divisão →").And.Contain("Carla Divisao").And.Contain("100");
            Preenchido(resumo, "principalDivisao").Should().Contain("Ana Divisao");

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento", args);
            concluido["resultado"]!["participantes"]!.AsArray().Should().HaveCount(3);
            var cotas = await CotasPagarAsync(scope.ServiceProvider, id);
            cotas.Should().HaveCount(3);
            cotas.Values.Sum().Should().Be(300m);
            cotas[m.Carla.Id].Should().Be(100m);
        }
    }

    [Fact]
    public async Task Pagar_ValorNovoEPrincipalForaDaDivisao_DeveFecharNoLiquidoNovoETrocarPrincipal()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var m = await CriarMembrosAsync(scope.ServiceProvider);
            var id = await CriarDespesaAsync(scope.ServiceProvider, "Luz dividida", 200m,
                new[] { new { pagador = "Ana Divisao" }, new { pagador = "Bruno Divisao" } });

            var errado = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", new
            {
                id, valor = 400m,
                divisaoEntrePagadores = new[] { new { pagador = "Bruno Divisao", valor = 100m }, new { pagador = "Carla Divisao", valor = 100m } }
            });
            Campos(errado).Should().Contain("divisaoEntrePagadores");

            var args = new
            {
                id, valor = 400m,
                divisaoEntrePagadores = new[] { new { pagador = "Bruno Divisao", percentual = 75m }, new { pagador = "Carla Divisao", percentual = 25m } }
            };
            var resumo = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", args);
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            Preenchido(resumo, "divisaoEntrePagadores").Should().Contain("Ana Divisao: R$").And.Contain("→");
            Preenchido(resumo, "pagador").Should().Be("Ana Divisao → Bruno Divisao");

            await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento", args);
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id)).PagadorId.Should().Be(m.Bruno.Id);
            var cotas = await CotasPagarAsync(scope.ServiceProvider, id);
            cotas.Should().HaveCount(2).And.NotContainKey(m.Ana.Id);
            cotas[m.Bruno.Id].Should().Be(300m);
            cotas[m.Carla.Id].Should().Be(100m);
        }
    }

    [Fact]
    public async Task Pagar_RemoverDivisaoEValorProporcional_DeveTratar()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var m = await CriarMembrosAsync(scope.ServiceProvider);
            var semDivisao = await CriarDespesaAsync(scope.ServiceProvider, "Avulsa", 50m);
            var nada = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", new { id = semDivisao, removerDivisao = true });
            Campos(nada).Should().Contain("removerDivisao");

            var id = await CriarDespesaAsync(scope.ServiceProvider, "Gás dividido", 100m,
                new[] { new { pagador = "Ana Divisao", valor = 60m }, new { pagador = "Bruno Divisao", valor = 40m } });

            var ambos = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", new
            {
                id, removerDivisao = true, divisaoEntrePagadores = new[] { new { pagador = "Ana Divisao" }, new { pagador = "Bruno Divisao" } }
            });
            Campos(ambos).Should().Contain("removerDivisao");

            var foraDaDivisao = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", new { id, pagador = "Carla Divisao" });
            Campos(foraDaDivisao).Should().Contain("pagador");

            var proporcional = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", new { id, valor = 200m });
            Preenchido(proporcional, "divisaoEntrePagadores").Should().Contain("mesma proporção");
            await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento", new { id, valor = 200m });
            var cotas = await CotasPagarAsync(scope.ServiceProvider, id);
            cotas[m.Ana.Id].Should().Be(120m);
            cotas[m.Bruno.Id].Should().Be(80m);

            var remover = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", new { id, removerDivisao = true });
            Preenchido(remover, "removerDivisao").Should().Contain("sem divisão");
            await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento", new { id, removerDivisao = true });
            (await CotasPagarAsync(scope.ServiceProvider, id)).Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Receber_Recorrente_DeveAvisarEPropagarParaOcorrenciasFuturas()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var m = await CriarMembrosAsync(scope.ServiceProvider);
            var vencimento = DateOnly.FromDateTime(DateTime.Today).AddDays(5);
            var criado = await ConfirmarAsync(scope.ServiceProvider, "criar_recebimento", new
            {
                descricao = "Aluguel dividido",
                recebedor = "Carla Divisao",
                valor = 900m,
                formaPagamento = "Pix manual",
                data = vencimento.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                vencimento = vencimento.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                recorrente = true,
                modoDivisao = "unica",
                divisaoEntrePagadores = new[] { new { pagador = "Ana Divisao" }, new { pagador = "Bruno Divisao" } }
            });
            var id = Guid.Parse(criado["resultado"]!["id"]!.GetValue<string>());
            var args = new
            {
                id, tipo = "receber", escopoRecorrencia = "SoEsta",
                divisaoEntrePagadores = new[] { new { pagador = "Ana Divisao" }, new { pagador = "Bruno Divisao" }, new { pagador = "Carla Divisao" } }
            };

            var resumo = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", args);
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            resumo["avisos"]!.AsArray().Select(a => a!.GetValue<string>()).Should().Contain(a => a.Contains("ocorrências futuras"));
            Preenchido(resumo, "divisaoEntrePagadores").Should().Contain("Ana Divisao: R$").And.Contain("Carla Divisao");

            await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento", args);
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Id == id);
            var serie = await db.ContasReceber.AsNoTracking()
                .Where(c => c.RegraRecorrenciaId == conta.RegraRecorrenciaId && c.StatusContaId != StatusConta.LiquidadaId && c.StatusContaId != StatusConta.CanceladaId)
                .Select(c => c.Id).ToListAsync();
            foreach (var contaId in serie)
            {
                var cotas = await db.ParticipantesConta.AsNoTracking().Where(p => p.ContaReceberId == contaId).ToListAsync();
                cotas.Should().HaveCount(3);
                cotas.Should().Contain(p => p.PessoaId == m.Carla.Id);
            }
        }
    }

    [Fact]
    public async Task Lote_DeveAceitarDivisaoERemocaoPorItem()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var m = await CriarMembrosAsync(scope.ServiceProvider);
            var a = await CriarDespesaAsync(scope.ServiceProvider, "Lote A", 90m);
            var b = await CriarDespesaAsync(scope.ServiceProvider, "Lote B", 80m,
                new[] { new { pagador = "Ana Divisao" }, new { pagador = "Bruno Divisao" } });

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento", new
            {
                itens = new object[]
                {
                    new { id = a, divisaoEntrePagadores = new[] { new { pagador = "Ana Divisao" }, new { pagador = "Bruno Divisao" }, new { pagador = "Carla Divisao" } } },
                    new { id = b, removerDivisao = true }
                }
            });
            concluido["lote"]!.GetValue<bool>().Should().BeTrue();
            (await CotasPagarAsync(scope.ServiceProvider, a))[m.Bruno.Id].Should().Be(30m);
            (await CotasPagarAsync(scope.ServiceProvider, b)).Should().BeEmpty();

            var tool = scope.ServiceProvider.GetServices<IFinanceTool>().Single(t => t.Name == "alterar_lancamento");
            tool.InputSchema.Should().Contain("divisaoEntrePagadores").And.Contain("removerDivisao");
        }
    }
}
