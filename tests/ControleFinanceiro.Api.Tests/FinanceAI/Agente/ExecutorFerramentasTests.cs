using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

public sealed class ExecutorFerramentasTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    // Confirmação própria: estes testes cobrem resolução e erros do pipeline, não o protocolo de escrita.
    private sealed class FerramentaEco(Func<string, string>? comportamento = null) : IFinanceTool, IFerramentaComConfirmacaoPropria
    {
        public string? UltimaEntrada { get; private set; }
        public string Name => "eco";
        public string Description => "eco";
        public string InputSchema => "{}";

        public Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
        {
            UltimaEntrada = inputJson;
            return Task.FromResult(comportamento?.Invoke(inputJson) ?? """{"sucesso":true}""");
        }
    }

    private async Task<(ResultadoFerramenta Resultado, JsonObject Saida)> ExecutarAsync(IServiceProvider services, IFinanceTool ferramenta, string? entrada)
    {
        var executor = services.GetRequiredService<IExecutorFerramentas>();
        var resultado = await executor.ExecutarAsync(ferramenta, entrada, Contexto(), CancellationToken.None);
        return (resultado, JsonNode.Parse(resultado.Saida)!.AsObject());
    }

    [Fact]
    public async Task Nomes_DevemVirarIds_InclusiveAninhadosEEmListas()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var eco = new FerramentaEco();
            var (resultado, saida) = await ExecutarAsync(scope.ServiceProvider, eco,
                """{"recebedorId":"fornecedor fase 3","itens":[{"contaGerencialId":"ADM"}],"cartaoIds":["4242"],"formaPagamentoId":"%ID%"}"""
                    .Replace("%ID%", fixture.FormaPagamentoManualId.ToString()));

            resultado.Sucesso.Should().BeTrue();
            var enviada = JsonNode.Parse(eco.UltimaEntrada!)!;
            enviada["recebedorId"]!.GetValue<string>().Should().Be(fixture.RecebedorId.ToString());
            enviada["itens"]![0]!["contaGerencialId"]!.GetValue<string>().Should().Be(fixture.ContaGerencialAdministrativaId.ToString());
            enviada["cartaoIds"]![0]!.GetValue<string>().Should().Be(fixture.CartaoId.ToString());
            enviada["formaPagamentoId"]!.GetValue<string>().Should().Be(fixture.FormaPagamentoManualId.ToString());
            saida["referenciasResolvidas"]!.AsArray().Should().HaveCount(3);
        }
    }

    [Fact]
    public async Task NomeAmbiguoOuInexistente_DeveRetornarErroComOpcoes()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var eco = new FerramentaEco();

            var (ambiguo, saidaAmbiguo) = await ExecutarAsync(scope.ServiceProvider, eco, """{"pessoaId":"Fase 3"}""");
            ambiguo.Sucesso.Should().BeFalse();
            saidaAmbiguo["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.ReferenciaAmbigua);
            saidaAmbiguo["opcoes"]!.AsArray().Count.Should().BeGreaterThan(1);

            var (_, saidaInexistente) = await ExecutarAsync(scope.ServiceProvider, eco, """{"contaBancariaId":"Banco Imaginário"}""");
            saidaInexistente["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.ReferenciaNaoEncontrada);
            eco.UltimaEntrada.Should().BeNull("a ferramenta não deve rodar com referência pendente");
        }
    }

    [Theory]
    [InlineData("{inválido")]
    [InlineData("[1,2]")]
    public async Task EntradaInvalida_DeveSerRecusada(string entrada)
    {
        await using var scope = NovoEscopo();
        var (resultado, saida) = await ExecutarAsync(scope.ServiceProvider, new FerramentaEco(), entrada);

        resultado.Sucesso.Should().BeFalse();
        saida["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.EntradaInvalida);
    }

    [Fact]
    public async Task EntradaVazia_DeveVirarObjetoVazio()
    {
        await using var scope = NovoEscopo();
        var eco = new FerramentaEco();

        var (resultado, _) = await ExecutarAsync(scope.ServiceProvider, eco, null);

        resultado.Sucesso.Should().BeTrue();
        eco.UltimaEntrada.Should().Be("{}");
    }

    public static TheoryData<Exception, string> Excecoes() => new()
    {
        { ValidationExceptionFactory.Create("valor", "Valor inválido."), CodigoErroFerramenta.Validacao },
        { new FaturaIndisponivelException("2026-05", false), CodigoErroFerramenta.FaturaIndisponivel },
        { new InvalidOperationException("Regra"), CodigoErroFerramenta.RegraNegocio },
        { new ArgumentException("Regra"), CodigoErroFerramenta.RegraNegocio },
        { new NullReferenceException(), CodigoErroFerramenta.ErroInterno }
    };

    [Theory]
    [MemberData(nameof(Excecoes))]
    public async Task Excecoes_DevemVirarErrosEstruturados(Exception excecao, string codigo)
    {
        await using var scope = NovoEscopo();

        var (resultado, saida) = await ExecutarAsync(scope.ServiceProvider, new FerramentaEco(_ => throw excecao), "{}");

        resultado.Sucesso.Should().BeFalse();
        saida["codigo"]!.GetValue<string>().Should().Be(codigo);
        saida["proximoPasso"].Should().NotBeNull();
    }

    [Fact]
    public async Task Cancelamento_DevePropagar()
    {
        await using var scope = NovoEscopo();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var executor = scope.ServiceProvider.GetRequiredService<IExecutorFerramentas>();

        var acao = () => executor.ExecutarAsync(new FerramentaEco(_ => throw new OperationCanceledException()), "{}", Contexto(), cts.Token);

        await acao.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Resolver_DeveAceitarIdCodigoEIgnorarInativos()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var resolver = scope.ServiceProvider.GetRequiredService<IReferenciaResolver>();

            (await resolver.ResolverAsync(TipoReferencia.Cartao, fixture.CartaoId.ToString(), CancellationToken.None))
                .Status.Should().Be(StatusResolucao.Resolvida);
            (await resolver.ResolverAsync(TipoReferencia.Cartao, Guid.NewGuid().ToString(), CancellationToken.None))
                .Status.Should().Be(StatusResolucao.NaoEncontrada);
            (await resolver.ResolverAsync(TipoReferencia.CategoriaDespesa, "desp", CancellationToken.None))
                .Item!.Id.Should().Be(fixture.ContaGerencialDespesaId);
            (await resolver.ResolverAsync(TipoReferencia.CategoriaReceita, "Administrativo", CancellationToken.None))
                .Status.Should().NotBe(StatusResolucao.Resolvida, "categoria de despesa não serve como receita");
            (await resolver.ResolverAsync(TipoReferencia.FormaPagamento, "debito automatico", CancellationToken.None))
                .Item!.Id.Should().Be(fixture.FormaPagamentoAutoId);

            resolver.Invalidar(TipoReferencia.Cartao);
            (await resolver.ListarAsync(TipoReferencia.Cartao, CancellationToken.None)).Should().ContainSingle();
        }
    }

    [Fact]
    public async Task CarregarContexto_EResumoDoPrompt_DevemListarCadastro()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var contexto = await ChamarAsync(scope.ServiceProvider, "carregar_contexto", new { });
            contexto["contasBancarias"]!.AsArray().Select(c => c!["nome"]!.GetValue<string>()).Should().Contain("Conta operacional");
            contexto["cartoes"]![0]!["final"]!.GetValue<string>().Should().Be("4242");
            contexto["categoriasDespesa"]!.AsArray().Should().HaveCount(2);
            contexto["formasPagamento"]!.AsArray().Should().HaveCount(3);

            var resumo = await scope.ServiceProvider.GetRequiredService<IResumoCadastroPrompt>().MontarAsync(CancellationToken.None);
            resumo.Should().Contain("Conta operacional").And.Contain("Cartao Fase 3").And.Contain("Administrativo");

            var descricoes = await ChamarAsync(scope.ServiceProvider, "descrever_operacoes", new { });
            descricoes.ToJsonString().Should().Contain("criar_lancamento").And.Contain("liquidar_lancamento");
        }
    }

    [Fact]
    public async Task SaidaGrande_DeveSerTruncadaComAvisoParaUsarFiltros()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var grande = "{\"sucesso\":true,\"itens\":[" + string.Join(",", Enumerable.Range(0, 5000).Select(i => $"{{\"nome\":\"pessoa {i}\"}}")) + "]}";
            var eco = new FerramentaEco(_ => grande);

            var (resultado, saida) = await ExecutarAsync(scope.ServiceProvider, eco, "{}");

            resultado.Sucesso.Should().BeTrue();
            resultado.Saida.Length.Should().BeLessThanOrEqualTo(ExecutorFerramentas.MaximoCaracteresSaida);
            saida["truncado"]!.GetValue<bool>().Should().BeTrue();
            saida["aviso"]!.GetValue<string>().Should().Contain("filtro");
            saida["parcial"]!.GetValue<string>().Should().StartWith("{\"sucesso\":true");
        }
    }
}
