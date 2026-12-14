using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ControleFinanceiro.Api.Configuration;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Importação de fatura pelo agente/MCP categoriza item a item com a IA configurada, igual à tela:
/// o preview mostra a sugestão e a confirmação grava sem recebedor/categoria padrão únicos.
/// </summary>
public sealed class ImportacaoFaturaAgenteIaTests
{
    private sealed class LlmFalso : ILlmClient
    {
        public Guid ContaGerencialId { get; set; }
        public Guid RecebedorId { get; set; }
        public Guid PagadorId { get; set; }
        public int Chamadas { get; private set; }
        public List<string> Prompts { get; } = [];

        public Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
        {
            Chamadas++;
            Prompts.Add(request.SystemPrompt + "\n" + string.Join("\n", request.Messages.Select(m => m.Content)));
            var linhas = request.Messages[0].Content.Split('\n');
            var sugestoes = string.Join(",", linhas
                .Select(l => (Id: Regex.Match(l, "itemId:([0-9a-fA-F-]{36})").Groups[1].Value, Linha: l))
                .Where(x => x.Id.Length > 0)
                .Select(x => x.Linha.Contains("GENERICO")
                    ? $$"""{"itemId":"{{x.Id}}","descricao":"Compra genérica","recebedorId":null,"pagadorId":null,"contaGerencialId":null,"confianca":0.2,"baixaConfianca":true,"motivoBaixaConfianca":"Nome cortado e genérico","categoriaSugeridaNova":"Compras diversas","recebedorSugeridoNovo":"Loja Genérica"}"""
                    : $$"""{"itemId":"{{x.Id}}","descricao":"Corrida de aplicativo","recebedorId":"{{RecebedorId}}","pagadorId":"{{PagadorId}}","contaGerencialId":"{{ContaGerencialId}}","confianca":0.9,"baixaConfianca":false}"""));
            return Task.FromResult(new LlmCompletion($$"""{"sugestoes":[{{sugestoes}}]}""", [], new LlmUsage(10, 10), "end_turn"));
        }
    }

    [Fact]
    public async Task PreviewEConfirmacao_UsamSugestaoDaIaItemAItem_SemPadroesUnicos()
    {
        var llm = new LlmFalso();
        var factory = new CustomWebApplicationFactory(services =>
        {
            services.RemoveAll<ILlmClient>();
            services.AddSingleton<ILlmClient>(llm);
        });
        await using var _f = factory;
        await factory.InitializeAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        llm.ContaGerencialId = f.ContaGerencialDespesaId;
        llm.RecebedorId = f.RecebedorId;
        llm.PagadorId = f.PagadorId;

        var data = DateOnly.Parse(DateTime.UtcNow.AddMonths(2).ToString("yyyy-MM-05"));
        var vencimento = new DateOnly(data.Year, data.Month, 20).ToString("dd/MM/yyyy");
        var itens = new[] { new { dataTransacao = data.ToString("dd/MM/yyyy"), descricao = "UBR*TRIP 8821", valor = 35.90m } };

        await using var scope = factory.Services.CreateWorkspaceAsyncScope();

        // Contexto novo por chamada (turno novo): o código emitido num turno não confirma no mesmo
        // turno (SEG-12), então o resumo e a confirmação precisam de contextos distintos.
        ToolContext NovoContexto() => new(
            factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId,
            Guid.Parse("0b9a43b6-5d4e-4c39-9b2c-1f3f5d6e7a01"), PapelFamilia.Administrador, "Família Teste");

        async Task<JsonObject> ChamarAsync(string ferramenta, object argumentos)
        {
            var tool = scope.ServiceProvider.GetServices<IFinanceTool>().Single(t => t.Name == ferramenta);
            var executor = scope.ServiceProvider.GetRequiredService<IExecutorFerramentas>();
            var resultado = await executor.ExecutarAsync(tool, JsonSerializer.Serialize(argumentos), NovoContexto(), CancellationToken.None);
            return JsonNode.Parse(resultado.Saida)!.AsObject();
        }

        var previa = await ChamarAsync("importar_fatura_cartao", new
        {
            cartaoNome = "Cartao Fase 3",
            dataVencimentoFatura = vencimento,
            itens
        });
        var sugestao = previa["itens"]!.AsArray().Single()!["sugestao"]!.AsObject();
        sugestao["descricao"]!.GetValue<string>().Should().Be("Corrida de aplicativo", previa.ToJsonString());
        sugestao["categoria"]!.GetValue<string>().Should().Be("Despesa Operacional");
        sugestao["recebedor"]!.GetValue<string>().Should().Be("Fornecedor Fase 3");
        sugestao["pagador"]!.GetValue<string>().Should().Be("Cliente Fase 3");
        sugestao["origem"]!.GetValue<string>().Should().Be("ia");

        var argumentos = new { cartaoNome = "Cartao Fase 3", dataVencimentoFatura = vencimento, itens };
        var resumo = await ChamarAsync("confirmar_importacao_fatura", argumentos);
        resumo["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao", resumo.ToJsonString());
        var comCodigo = JsonSerializer.SerializeToNode(argumentos)!.AsObject();
        comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
        var resposta = await ChamarAsync("confirmar_importacao_fatura", comCodigo);

        resposta["criadas"]!.GetValue<int>().Should().Be(1, resposta.ToJsonString());
        await using var novo = factory.Services.CreateWorkspaceAsyncScope();
        var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
        var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.CartaoId == f.CartaoId);
        conta.Descricao.Should().Be("Corrida de aplicativo");
        conta.RecebedorId.Should().Be(f.RecebedorId);
        conta.PagadorId.Should().Be(f.PagadorId);
        llm.Chamadas.Should().BeGreaterThanOrEqualTo(2, "preview e confirmação chamam a IA configurada");

        // Item com histórico/memória também vai para a LLM, com a memória no prompt, e a decisão
        // final é a da LLM (origem "ia"), sem economizar chamada.
        var chamadasAntes = llm.Chamadas;
        var data2 = data.AddMonths(1);
        var previa2 = await ChamarAsync("importar_fatura_cartao", new
        {
            cartaoNome = "Cartao Fase 3",
            dataVencimentoFatura = new DateOnly(data2.Year, data2.Month, 20).ToString("dd/MM/yyyy"),
            itens = new[] { new { dataTransacao = data2.ToString("dd/MM/yyyy"), descricao = "Corrida de aplicativo", valor = 41.20m } }
        });
        llm.Chamadas.Should().BeGreaterThan(chamadasAntes, "item com memória/histórico também chama a LLM");
        llm.Prompts.Last().Should().Contain("memoria: origem:");
        var sugestao2 = previa2["itens"]!.AsArray().Single()!["sugestao"]!.AsObject();
        sugestao2["origem"]!.GetValue<string>().Should().Be("ia", previa2.ToJsonString());
        sugestao2["categoria"]!.GetValue<string>().Should().Be("Despesa Operacional");

        // Item genérico: baixa confiança sinalizada e sugestões de criação claras, sem criar cadastro.
        var previa3 = await ChamarAsync("importar_fatura_cartao", new
        {
            cartaoNome = "Cartao Fase 3",
            dataVencimentoFatura = new DateOnly(data2.Year, data2.Month, 20).ToString("dd/MM/yyyy"),
            itens = new[] { new { dataTransacao = data2.ToString("dd/MM/yyyy"), descricao = "PAG*GENERICO 123", valor = 19.90m } }
        });
        var sugestao3 = previa3["itens"]!.AsArray().Single()!["sugestao"]!.AsObject();
        sugestao3["baixaConfianca"]!.GetValue<bool>().Should().BeTrue(previa3.ToJsonString());
        sugestao3["motivoBaixaConfianca"]!.GetValue<string>().Should().Contain("genérico");
        sugestao3["categoriaSugeridaNova"]!.GetValue<string>().Should().Be("Compras diversas");
        sugestao3["recebedorSugeridoNovo"]!.GetValue<string>().Should().Be("Loja Genérica");
        sugestao3["descricao"]!.GetValue<string>().Should().Be("Compra genérica");
    }
}
