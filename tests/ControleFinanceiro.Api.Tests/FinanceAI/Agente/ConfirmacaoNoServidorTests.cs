using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// SEG-12: o código de confirmação é aleatório, guardado no servidor, de uso único e não vale
/// no turno em que foi emitido. SEG-13: o papel é conferido no executor e a regra do saldo
/// inicial fica na ferramenta de conta bancária.
/// </summary>
public sealed class ConfirmacaoNoServidorTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private sealed class EscritaEspia : IFinanceTool
    {
        public int Execucoes { get; private set; }
        public string Name => "escrita_de_teste";
        public string Description => "Escrita de teste.";
        public string InputSchema => "{}";

        public Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
        {
            Execucoes++;
            return Task.FromResult("""{"sucesso":true}""");
        }
    }

    [Fact]
    public async Task Confirmacao_NoMesmoTurno_NaoExecutaERepetirNaoDuplica()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var executor = scope.ServiceProvider.GetRequiredService<IExecutorFerramentas>();
            var espia = new EscritaEspia();
            var turno = Contexto();

            var resumo = JsonNode.Parse((await executor.ExecutarAsync(espia, "{}", turno, CancellationToken.None)).Saida)!;
            var codigo = resumo["confirmacao"]!.GetValue<string>();
            codigo.Should().StartWith("cf-");

            // O modelo tenta se autoconfirmar na mesma rodada: não executa.
            var mesmoTurno = JsonNode.Parse((await executor.ExecutarAsync(
                espia, $$"""{"confirmacao":"{{codigo}}"}""", turno, CancellationToken.None)).Saida)!;
            mesmoTurno["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao");
            espia.Execucoes.Should().Be(0);

            // Depois do "sim" do usuário (novo turno), executa uma vez.
            var confirmado = await executor.ExecutarAsync(espia, $$"""{"confirmacao":"{{codigo}}"}""", Contexto(), CancellationToken.None);
            confirmado.Sucesso.Should().BeTrue();
            espia.Execucoes.Should().Be(1);

            // "sim" repetido ou reenvio do cliente MCP: não grava de novo.
            var repetido = JsonNode.Parse((await executor.ExecutarAsync(
                espia, $$"""{"confirmacao":"{{codigo}}"}""", Contexto(), CancellationToken.None)).Saida)!;
            repetido["status"]!.GetValue<string>().Should().Be("ja_executado");
            espia.Execucoes.Should().Be(1);
        }
    }

    /// <summary>R2-BE-34: sem turno do usuário (MCP), o código só vale depois do intervalo mínimo.</summary>
    [Fact]
    public async Task Confirmacao_AntesDoIntervaloMinimo_NaoExecutaMesmoEmOutroTurno()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var executor = scope.ServiceProvider.GetRequiredService<IExecutorFerramentas>();
            var espia = new EscritaEspia();
            ToolContext ComEspera(TimeSpan espera) => Contexto() with { TurnoId = Guid.NewGuid(), EsperaMinimaConfirmacao = espera };

            var resumo = JsonNode.Parse((await executor.ExecutarAsync(espia, "{}", ComEspera(TimeSpan.FromHours(1)), CancellationToken.None)).Saida)!;
            var codigo = resumo["confirmacao"]!.GetValue<string>();

            var cedoDemais = JsonNode.Parse((await executor.ExecutarAsync(
                espia, $$"""{"confirmacao":"{{codigo}}"}""", ComEspera(TimeSpan.FromHours(1)), CancellationToken.None)).Saida)!;
            cedoDemais["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao");
            cedoDemais["confirmacao"]!.GetValue<string>().Should().Be(codigo, "o código emitido continua valendo depois do intervalo");
            espia.Execucoes.Should().Be(0);

            var noPrazo = await executor.ExecutarAsync(
                espia, $$"""{"confirmacao":"{{codigo}}"}""", ComEspera(TimeSpan.Zero), CancellationToken.None);
            noPrazo.Sucesso.Should().BeTrue();
            espia.Execucoes.Should().Be(1);
        }
    }

    [Fact]
    public async Task Membro_NaoAlteraSaldoInicialDaContaBancaria()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var argumentos = JsonSerializer.Serialize(new
            {
                acao = "atualizar",
                contaBancariaId = fixture.ContaBancariaId.ToString(),
                saldoInicial = 999_999m
            });

            var resumo = await ChamarAsync(scope.ServiceProvider, "gerenciar_conta_bancaria", argumentos, PapelFamilia.Membro);
            var comCodigo = JsonNode.Parse(argumentos)!.AsObject();
            comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
            var resposta = await ChamarAsync(scope.ServiceProvider, "gerenciar_conta_bancaria", comCodigo.ToJsonString(), PapelFamilia.Membro);

            resposta.ToJsonString().Should().Contain(CodigoErroFerramenta.Permissao);
        }
    }
}
