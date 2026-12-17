using System.Globalization;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Paridade com a tela: alterar_lancamento numa ocorrência de recorrência pergunta o escopo ("só esta" ou
/// "esta e as futuras"), mostra o resumo de alcance do backend e, com "EstaEFuturas", atualiza também o modelo
/// da recorrência (as próximas ocorrências do horizonte nascem com os valores novos). Caso real: financiamento
/// do carro lançado com R$ 860,00 em vez de R$ 869,22.
/// </summary>
public sealed class RecorrenciaEscopoAgenteTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private static async Task<(Pessoa Ana, Pessoa Bruno)> CriarMembrosAsync(IServiceProvider services)
    {
        var db = services.GetRequiredService<IAppDbContext>();
        Pessoa Membro(string nome) => Pessoa.Criar(nome, TipoPessoa.Fisica, null, null, null, null, [], true, ehPagador: true, ehRecebedor: true);
        var ana = Membro("Ana Escopo");
        var bruno = Membro("Bruno Escopo");
        db.Pessoas.AddRange(ana, bruno);
        await db.SaveChangesAsync();
        db.LimparChangeTracker();
        return (ana, bruno);
    }

    private static string Data(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task<Guid> CriarFinanciamentoAsync(IServiceProvider services)
    {
        var vencimento = DateOnly.FromDateTime(DateTime.Today).AddDays(3);
        var criado = await ConfirmarAsync(services, "criar_lancamento", new
        {
            descricao = "Financiamento do carro", valor = 860m, recebedor = "Fornecedor Fase 3", categoria = "Administrativo",
            formaPagamento = "Pix manual", pagador = "Ana Escopo", data = Data(vencimento), vencimento = Data(vencimento), recorrente = true
        });
        return Guid.Parse(criado["resultado"]!["id"]!.GetValue<string>());
    }

    private async Task<Guid> CriarSalarioAsync(IServiceProvider services)
    {
        var vencimento = DateOnly.FromDateTime(DateTime.Today).AddDays(3);
        var criado = await ConfirmarAsync(services, "criar_recebimento", new
        {
            descricao = "Salário", valor = 5000m, recebedor = "Ana Escopo", pagador = "Cliente Fase 3", formaPagamento = "Pix manual",
            data = Data(vencimento), vencimento = Data(vencimento), recorrente = true
        });
        return Guid.Parse(criado["resultado"]!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Pagar_EstaEFuturas_PropagaValorEPagadorEAtualizaOModelo()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var sp = scope.ServiceProvider;
            var (_, bruno) = await CriarMembrosAsync(sp);
            var origemId = await CriarFinanciamentoAsync(sp);
            var db = sp.GetRequiredService<IAppDbContext>();
            var regraId = (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == origemId)).RegraRecorrenciaId!.Value;
            var serie = await db.ContasPagar.AsNoTracking().Where(c => c.RegraRecorrenciaId == regraId)
                .OrderBy(c => c.DataVencimento).ToListAsync();
            serie.Should().HaveCountGreaterThan(2);
            var janeiro = serie[1];

            // Sem escopo: pergunta, como a tela.
            var semEscopo = await ChamarAsync(sp, "alterar_lancamento", new { id = janeiro.Id, valor = 869.22m, pagador = "Bruno Escopo" });
            Campos(semEscopo).Should().Contain(AlterarCampo);

            var args = new { id = janeiro.Id, valor = 869.22m, pagador = "Bruno Escopo", escopoRecorrencia = "EstaEFuturas" };
            var resumo = await ChamarAsync(sp, "alterar_lancamento", args);
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            Preenchido(resumo, AlterarCampo).Should().Contain("Esta e as futuras em aberto")
                .And.Contain($"{serie.Count - 1} conta(s)").And.Contain("modelo da recorrência");

            await ConfirmarAsync(sp, "alterar_lancamento", args);
            db.LimparChangeTracker();
            var depois = await db.ContasPagar.AsNoTracking().Where(c => c.RegraRecorrenciaId == regraId)
                .OrderBy(c => c.DataVencimento).ToListAsync();
            depois[0].ValorLiquido.Should().Be(860m, "a ocorrência anterior fica como está");
            depois.Skip(1).Should().OnlyContain(c => c.ValorLiquido == 869.22m && c.PagadorId == bruno.Id);

            var regra = await db.RegrasRecorrencia.AsNoTracking().SingleAsync(r => r.Id == regraId);
            var modelo = JsonNode.Parse(regra.TemplateJson)!;
            modelo["ValorOriginal"]!.GetValue<decimal>().Should().Be(869.22m);
            modelo["PagadorId"]!.GetValue<Guid>().Should().Be(bruno.Id);

            // Próximas ocorrências do horizonte nascem com os valores novos.
            var ultimo = depois.Max(c => c.DataVencimento);
            await sp.GetRequiredService<RecorrenciaAppService>().GerarOcorrenciasAsync(regraId, ultimo.AddMonths(2), CancellationToken.None);
            db.LimparChangeTracker();
            var novas = await db.ContasPagar.AsNoTracking()
                .Where(c => c.RegraRecorrenciaId == regraId && c.DataVencimento > ultimo).ToListAsync();
            novas.Should().NotBeEmpty().And.OnlyContain(c => c.ValorLiquido == 869.22m && c.PagadorId == bruno.Id);

            // A tela de recorrências mostra o modelo, não a conta de origem.
            var item = await sp.GetRequiredService<RecorrenciaAppService>().ObterAsync(regraId, CancellationToken.None);
            item!.ValorLiquido.Should().Be(869.22m);
            item.PessoaSecundariaId.Should().Be(bruno.Id);
            item.SemResponsavel.Should().BeFalse();
        }
    }

    [Fact]
    public async Task Pagar_SoEsta_NaoMudaFuturasNemModelo_EAvisaFuturaEditadaAMao()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var sp = scope.ServiceProvider;
            await CriarMembrosAsync(sp);
            var origemId = await CriarFinanciamentoAsync(sp);
            var db = sp.GetRequiredService<IAppDbContext>();
            var regraId = (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == origemId)).RegraRecorrenciaId!.Value;
            var serie = await db.ContasPagar.AsNoTracking().Where(c => c.RegraRecorrenciaId == regraId)
                .OrderBy(c => c.DataVencimento).ToListAsync();

            // Edita só a 3ª à mão: na prévia de "esta e futuras" a partir da 2ª ela aparece como sobrescrita.
            await ConfirmarAsync(sp, "alterar_lancamento", new { id = serie[2].Id, valor = 900m, escopoRecorrencia = "SoEsta" });
            var regra = await db.RegrasRecorrencia.AsNoTracking().SingleAsync(r => r.Id == regraId);
            JsonNode.Parse(regra.TemplateJson)!["ValorOriginal"]!.GetValue<decimal>().Should().Be(860m);
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == serie[3].Id)).ValorLiquido.Should().Be(860m);

            var previa = await sp.GetRequiredService<PreviaAlteracaoRecorrenciaService>()
                .PreverContaPagarAsync(serie[1].Id, "EstaEFuturas", CancellationToken.None);
            previa!.EditadasSobrescritas.Should().Be(1);
            previa.Itens.Single(i => i.EditadaIndividualmente).ContaId.Should().Be(serie[2].Id);
            previa.Resumo.Should().Contain("editada individualmente, será sobrescrita");

            var resumo = await ChamarAsync(sp, "alterar_lancamento", new { id = serie[1].Id, valor = 869.22m, escopoRecorrencia = "EstaEFuturas" });
            resumo["avisos"]!.AsArray().Select(a => a!.GetValue<string>()).Should().Contain(a => a.Contains("sobrescrita"));
        }
    }

    [Fact]
    public async Task Receber_EstaEFuturas_PropagaEAtualizaOModelo()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var sp = scope.ServiceProvider;
            var (_, bruno) = await CriarMembrosAsync(sp);
            var origemId = await CriarSalarioAsync(sp);
            var db = sp.GetRequiredService<IAppDbContext>();
            var regraId = (await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Id == origemId)).RegraRecorrenciaId!.Value;
            var serie = await db.ContasReceber.AsNoTracking().Where(c => c.RegraRecorrenciaId == regraId)
                .OrderBy(c => c.DataVencimento).ToListAsync();

            var args = new { id = serie[1].Id, tipo = "receber", valor = 5200m, recebedor = "Bruno Escopo", escopoRecorrencia = "EstaEFuturas" };
            await ConfirmarAsync(sp, "alterar_lancamento", args);
            db.LimparChangeTracker();
            var depois = await db.ContasReceber.AsNoTracking().Where(c => c.RegraRecorrenciaId == regraId)
                .OrderBy(c => c.DataVencimento).ToListAsync();
            depois[0].ValorLiquido.Should().Be(5000m);
            depois.Skip(1).Should().OnlyContain(c => c.ValorLiquido == 5200m && c.RecebedorId == bruno.Id);
            var modelo = JsonNode.Parse((await db.RegrasRecorrencia.AsNoTracking().SingleAsync(r => r.Id == regraId)).TemplateJson)!;
            modelo["ValorOriginal"]!.GetValue<decimal>().Should().Be(5200m);
            modelo["RecebedorId"]!.GetValue<Guid>().Should().Be(bruno.Id);
        }
    }

    [Fact]
    public async Task CriarRecorrenciaSemResponsavel_DeveSerRecusada()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var vencimento = DateOnly.FromDateTime(DateTime.Today).AddDays(3);
            var resposta = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Financiamento sem dono", valor = 860m, recebedor = "Fornecedor Fase 3", categoria = "Administrativo",
                formaPagamento = "Pix manual", data = Data(vencimento), vencimento = Data(vencimento), recorrente = true
            });
            if (Status(resposta) == "aguardando_confirmacao")
            {
                var comCodigo = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(new
                {
                    descricao = "Financiamento sem dono", valor = 860m, recebedor = "Fornecedor Fase 3", categoria = "Administrativo",
                    formaPagamento = "Pix manual", data = Data(vencimento), vencimento = Data(vencimento), recorrente = true
                }))!.AsObject();
                comCodigo["confirmacao"] = resposta["confirmacao"]!.GetValue<string>();
                resposta = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", comCodigo.ToJsonString());
            }
            Status(resposta).Should().NotBe("concluido");
            resposta.ToJsonString().Should().Contain("membro respons");
        }
    }

    [Fact]
    public async Task RecorrenciaExistenteSemResponsavel_DeveSerAcusadaNaTelaENoMcp()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var sp = scope.ServiceProvider;
            await CriarMembrosAsync(sp);
            var origemId = await CriarFinanciamentoAsync(sp);
            var db = sp.GetRequiredService<IAppDbContext>();
            var regraId = (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == origemId)).RegraRecorrenciaId!.Value;
            // Dado legado: modelo gravado sem pagador (como o financiamento de produção).
            var regra = await db.RegrasRecorrencia.AsNoTracking().SingleAsync(r => r.Id == regraId);
            var modelo = JsonNode.Parse(regra.TemplateJson)!.AsObject();
            modelo["PagadorId"] = null;
            var json = modelo.ToJsonString();
            await db.RegrasRecorrencia.Where(r => r.Id == regraId)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.TemplateJson, json));

            var lista = await sp.GetRequiredService<RecorrenciaAppService>()
                .ListarAsync(new RecorrenciaListQueryRequest(), CancellationToken.None);
            lista.Items.Single(i => i.Id == regraId).SemResponsavel.Should().BeTrue();

            var mcp = await ChamarAsync(sp, "listar_recorrencias", new { });
            mcp.ToJsonString().Should().Contain("\"semResponsavel\":true").And.Contain("sem membro respons");
        }
    }

    private const string AlterarCampo = "escopoRecorrencia";
}
