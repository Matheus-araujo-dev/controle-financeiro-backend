using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Lote 5 da paridade MCP × telas (importação/conciliação): opções por item na importação
/// (categoria/recebedor/pagador, rateio, recorrência, reembolso, aprender), arquivo por
/// base64 no MCP e criar lançamento a partir de item de extrato — tudo pelos mesmos
/// serviços da tela.
/// </summary>
public sealed class Lote5ImportacaoConciliacaoTests : IAsyncLifetime
{
    // A abertura da revisão chama a IA configurada; nos testes ela responde sem sugestões,
    // para as opções explícitas por item decidirem (e nada esperar a fila da LLM).
    private sealed class LlmSemSugestoes : ILlmClient
    {
        public Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new LlmCompletion("{\"sugestoes\":[]}", [], new LlmUsage(1, 1), "end_turn"));
    }

    private readonly CustomWebApplicationFactory _factory = new(services =>
    {
        services.RemoveAll<ILlmClient>();
        services.AddSingleton<ILlmClient>(new LlmSemSugestoes());
    });

    public Task InitializeAsync() => _factory.InitializeAsync();
    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private async Task<(AsyncServiceScope Scope, FinancialFixtureSeed.FixtureIds Fixture)> PrepararAsync()
    {
        await _factory.ResetDatabaseAsync();
        using var client = _factory.CreateClient();
        var fixture = await FinancialFixtureSeed.CreateAsync(client);
        return (_factory.Services.CreateWorkspaceAsyncScope(), fixture);
    }

    private AsyncServiceScope NovoEscopo() => _factory.Services.CreateWorkspaceAsyncScope();

    private async Task<JsonObject> ChamarAsync(IServiceProvider services, string ferramenta, object argumentos)
    {
        var tool = services.GetServices<IFinanceTool>().Single(t => t.Name == ferramenta);
        var executor = services.GetRequiredService<IExecutorFerramentas>();
        var contexto = new ToolContext(
            _factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId,
            Guid.Parse("0b9a43b6-5d4e-4c39-9b2c-1f3f5d6e7a01"), PapelFamilia.Administrador, "Família Teste");
        var entrada = argumentos as string ?? JsonSerializer.Serialize(argumentos);
        var resultado = await executor.ExecutarAsync(tool, entrada, contexto, CancellationToken.None);
        return JsonNode.Parse(resultado.Saida)!.AsObject();
    }

    private static string? Status(JsonObject resposta) => resposta["status"]?.GetValue<string>();

    [Fact]
    public async Task ConfirmarImportacao_ComOpcoesPorItem_GravaRateioRecorrenciaReembolsoEAprende()
    {
        var (scope, f) = await PrepararAsync();
        await using var _scope = scope;
        var services = scope.ServiceProvider;

        var data = DateOnly.Parse(DateTime.UtcNow.AddMonths(2).ToString("yyyy-MM-05"));
        var vencimento = new DateOnly(data.Year, data.Month, 20);
        var concluido = await ConfirmarGenericoAsync(services, "confirmar_importacao_fatura", new
        {
            cartaoNome = "Cartao Fase 3",
            dataVencimentoFatura = vencimento.ToString("dd/MM/yyyy"),
            itens = new[]
            {
                new
                {
                    dataTransacao = data.ToString("dd/MM/yyyy"),
                    descricao = "ASSINATURA STREAMING",
                    valor = 100m,
                    descricaoLancamento = "Streaming mensal",
                    recebedorNome = "Fornecedor Fase 3",
                    pagadorNome = "Cliente Fase 3",
                    rateios = new[]
                    {
                        new { contaGerencialNome = "Despesa Operacional", valor = 60m },
                        new { contaGerencialNome = "Administrativo", valor = 40m }
                    },
                    recorrencia = new { diaVencimento = 20, tipoDia = "diaFixo" },
                    reembolso = new
                    {
                        pagadoresNomes = new[] { "Membro Fase 3" },
                        formaPagamentoNome = "Pix manual",
                        contaGerencialNome = "Receita de Servicos",
                        valorTotal = 50m
                    },
                    aprender = true,
                    camposParaAprender = new[] { "descricao", "rateios", "gerarReembolso" }
                }
            }
        });

        var resultado = concluido;
        resultado["criadas"]!.GetValue<int>().Should().Be(1, concluido.ToJsonString());

        await using var novo = NovoEscopo();
        var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
        // A recorrência gera a ocorrência seguinte no mesmo cartão: a conta da importação
        // é a do vencimento da fatura informada.
        var conta = await db.ContasPagar.AsNoTracking()
            .SingleAsync(c => c.CartaoId == f.CartaoId && c.DataVencimento == vencimento);
        conta.Descricao.Should().Be("Streaming mensal");
        conta.RecebedorId.Should().Be(f.RecebedorId);
        conta.PagadorId.Should().Be(f.PagadorId);
        conta.EhRecorrente.Should().BeTrue("a recorrência do item foi informada");
        conta.RegraRecorrenciaId.Should().NotBeNull();
        conta.GrupoReembolsoId.Should().NotBeNull("o reembolso do item foi informado");

        var rateios = await db.RateiosContaGerencial.AsNoTracking()
            .Where(r => r.ContaPagarId == conta.Id).ToListAsync();
        rateios.Should().HaveCount(2);
        rateios.Sum(r => r.Valor).Should().Be(100m);

        var reembolso = await db.ContasReceber.AsNoTracking()
            .SingleAsync(c => c.GrupoReembolsoId == conta.GrupoReembolsoId && c.ContaVinculadaId == conta.Id);
        reembolso.PagadorId.Should().Be(f.MembroId);
        reembolso.ValorLiquido.Should().Be(50m);

        (await db.MemoriasEstabelecimento.AsNoTracking().CountAsync())
            .Should().BeGreaterThan(0, "aprender=true grava a memória do estabelecimento");
    }

    [Fact]
    public async Task IniciarConciliacaoBancaria_ComArquivoBase64_E_CriarLancamentoDoItem()
    {
        var (scope, f) = await PrepararAsync();
        await using var _scope = scope;
        var services = scope.ServiceProvider;

        var hoje = DateOnly.FromDateTime(DateTime.UtcNow).ToString("dd/MM/yyyy");
        var csv = $"Data;Descricao;Valor;Documento\n{hoje};Tarifa pacote;-12,90;T1\n";
        var concluido = await ConfirmarGenericoAsync(services, "iniciar_conciliacao_bancaria", new
        {
            contaBancariaNome = "Conta operacional",
            arquivoBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(csv)),
            nomeArquivo = "extrato.csv"
        });
        var resultado = concluido;
        var conciliacaoId = Guid.Parse(resultado["conciliacaoId"]!.GetValue<string>());
        resultado["resumo"]!["pendentes"]!.GetValue<int>().Should().Be(1, concluido.ToJsonString());

        Guid itemId;
        await using (var leitura = NovoEscopo())
        {
            var dbLeitura = leitura.ServiceProvider.GetRequiredService<IAppDbContext>();
            itemId = await dbLeitura.ItensConciliacao.AsNoTracking()
                .Where(i => i.ConciliacaoId == conciliacaoId).Select(i => i.Id).SingleAsync();
        }

        var criado = await ConfirmarGenericoAsync(services, "gerenciar_item_conciliacao_bancaria", new
        {
            acao = "criar_lancamento",
            conciliacaoId = conciliacaoId.ToString(),
            itemId = itemId.ToString(),
            descricao = "Tarifa bancária",
            contraparteNome = "Fornecedor Fase 3",
            formaPagamentoNome = "Pix manual",
            contaGerencialNome = "Despesa Operacional"
        });
        var resultadoCriacao = criado;
        resultadoCriacao["contaPagarId"].Should().NotBeNull(criado.ToJsonString());

        await using var novo = NovoEscopo();
        var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
        var item = await db.ItensConciliacao.AsNoTracking().SingleAsync(i => i.Id == itemId);
        item.StatusItem.Should().Be(StatusItemConciliacao.Conciliado);
        var conta = await db.ContasPagar.AsNoTracking()
            .SingleAsync(c => c.Id == Guid.Parse(resultadoCriacao["contaPagarId"]!.GetValue<string>()));
        conta.ValorLiquido.Should().Be(12.90m);
        conta.StatusContaId.Should().Be(StatusConta.LiquidadaId, "liquidada na conta do extrato, como na tela");
        conta.RecebedorId.Should().Be(f.RecebedorId);
    }

    [Fact]
    public async Task ConfirmarImportacao_RateioQueNaoFecha_ErroSemGravar()
    {
        var (scope, _) = await PrepararAsync();
        await using var _scope = scope;
        var services = scope.ServiceProvider;

        var data = DateOnly.Parse(DateTime.UtcNow.AddMonths(2).ToString("yyyy-MM-05"));
        var argumentos = new
        {
            cartaoNome = "Cartao Fase 3",
            dataVencimentoFatura = new DateOnly(data.Year, data.Month, 20).ToString("dd/MM/yyyy"),
            itens = new[]
            {
                new
                {
                    dataTransacao = data.ToString("dd/MM/yyyy"),
                    descricao = "COMPRA QUALQUER",
                    valor = 100m,
                    recebedorNome = "Fornecedor Fase 3",
                    pagadorNome = "Cliente Fase 3",
                    rateios = new[] { new { contaGerencialNome = "Despesa Operacional", valor = 90m } }
                }
            }
        };
        var resumo = await ChamarAsync(services, "confirmar_importacao_fatura", argumentos);
        var comCodigo = System.Text.Json.JsonSerializer.SerializeToNode(argumentos)!.AsObject();
        comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
        var resposta = await ChamarAsync(services, "confirmar_importacao_fatura", comCodigo.ToJsonString());
        resposta.ToJsonString().Should().Contain("rateios somam");
    }

    /// <summary>Escrita genérica: resumo + repetição com o código (sem envelope "concluido").</summary>
    private async Task<JsonObject> ConfirmarGenericoAsync(IServiceProvider services, string ferramenta, object argumentos)
    {
        var resumo = await ChamarAsync(services, ferramenta, argumentos);
        Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
        var comCodigo = JsonSerializer.SerializeToNode(argumentos)!.AsObject();
        comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
        return await ChamarAsync(services, ferramenta, comCodigo.ToJsonString());
    }
}
