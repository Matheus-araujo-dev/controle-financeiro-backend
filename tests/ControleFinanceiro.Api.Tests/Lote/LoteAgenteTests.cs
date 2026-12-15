using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.FinanceAI.Agente;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Tools;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Lote;

public sealed class LoteAgenteTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    [Fact]
    public async Task GerenciarPessoa_EmLote_UmaConfirmacao_RelatorioPorItem_EDesfazer()
    {
        var (scope, _) = await PrepararAsync();
        await using var _s = scope;
        var argumentos = new
        {
            itens = new object[]
            {
                new { acao = "criar", nome = "Agente Lote 1" },
                new { acao = "criar", nome = "Agente Lote 2" },
                new { acao = "excluir", pessoaId = Guid.NewGuid().ToString() }
            }
        };

        var previa = await ChamarAsync(scope.ServiceProvider, "gerenciar_pessoa", argumentos);
        Status(previa).Should().Be("aguardando_confirmacao", previa.ToJsonString());
        previa["resumo"]!["ok"]!.GetValue<int>().Should().Be(2);
        previa["resumo"]!["recusados"]!.GetValue<int>().Should().Be(1);
        previa["itens"]![2]!["status"]!.GetValue<string>().Should().Be("recusado");

        await using (var leitura = NovoEscopo())
            (await leitura.ServiceProvider.GetRequiredService<IAppDbContext>().Pessoas.CountAsync(p => p.Nome.StartsWith("Agente Lote"))).Should().Be(0);

        var comCodigo = JsonSerializer.SerializeToNode(argumentos)!.AsObject();
        comCodigo["confirmacao"] = previa["confirmacao"]!.GetValue<string>();
        await using var segundo = NovoEscopo();
        var concluido = await ChamarAsync(segundo.ServiceProvider, "gerenciar_pessoa", comCodigo.ToJsonString());
        Status(concluido).Should().Be("concluido", concluido.ToJsonString());
        concluido["resumo"]!["ok"]!.GetValue<int>().Should().Be(2);
        concluido["itens"]![0]!["id"].Should().NotBeNull();
        var operacaoId = concluido["operacaoId"]!.GetValue<string>();

        await using (var leitura = NovoEscopo())
            (await leitura.ServiceProvider.GetRequiredService<IAppDbContext>().Pessoas.CountAsync(p => p.Nome.StartsWith("Agente Lote"))).Should().Be(2);

        await using var terceiro = NovoEscopo();
        var desfazer = await ConfirmarEscritaAsync(terceiro.ServiceProvider, "desfazer_operacao", new { operacaoId });
        desfazer["sucesso"]!.GetValue<bool>().Should().BeTrue(desfazer.ToJsonString());
        await using (var leitura = NovoEscopo())
            (await leitura.ServiceProvider.GetRequiredService<IAppDbContext>().Pessoas.CountAsync(p => p.Nome.StartsWith("Agente Lote"))).Should().Be(0);
    }

    [Fact]
    public async Task Lote_TodosRecusados_NaoEmiteCodigo()
    {
        var (scope, _) = await PrepararAsync();
        await using var _s = scope;

        var resposta = await ChamarAsync(scope.ServiceProvider, "gerenciar_pessoa",
            new { itens = new object[] { new { acao = "excluir", pessoaId = Guid.NewGuid().ToString() } } });

        resposta["sucesso"]!.GetValue<bool>().Should().BeFalse();
        resposta["confirmacao"].Should().BeNull();
    }

    [Fact]
    public async Task Lote_CampoDeItemNoTopo_ERecusado()
    {
        var (scope, _) = await PrepararAsync();
        await using var _s = scope;

        var resposta = await ChamarAsync(scope.ServiceProvider, "gerenciar_pessoa",
            new { acao = "criar", itens = new object[] { new { acao = "criar", nome = "X" } } });

        resposta["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.EntradaInvalida);
    }

    [Fact]
    public async Task Schema_DasFerramentasComLote_TemItensEAtomico()
    {
        await using var scope = NovoEscopo();
        var tool = scope.ServiceProvider.GetServices<IFinanceTool>().Single(t => t.Name == "gerenciar_pessoa");
        var schema = JsonNode.Parse(ConfirmacaoEscrita.Schema(tool))!.AsObject();
        schema["properties"]!["itens"]!["maxItems"]!.GetValue<int>().Should().Be(500);
        schema["properties"]!["atomico"].Should().NotBeNull();
        schema["properties"]!["itens"]!["items"]!["properties"]!["confirmacao"].Should().BeNull();
    }

    [Fact]
    public async Task ListarLixeira_ERestaurarDaLixeira()
    {
        var (scope, _) = await PrepararAsync();
        await using var _s = scope;
        using var client = Factory.CreateClient();
        var pessoa = await (await client.EnviarAsync("/api/v1/pessoas",
            new ControleFinanceiro.Contracts.Cadastros.Pessoas.CriarPessoaRequest("Para Lixeira",
                ControleFinanceiro.Contracts.Cadastros.Pessoas.PessoaTipo.Fisica, null, null, null, null, [])))
            .LerAsync<ControleFinanceiro.Contracts.Cadastros.Pessoas.PessoaDetalheResponse>();
        (await client.DeleteAsync($"/api/v1/pessoas/{pessoa.Id}")).EnsureSuccessStatusCode();

        var lista = await ChamarAsync(scope.ServiceProvider, "listar_lixeira", new { tipo = "pessoa" });
        lista["itens"]!.AsArray().Should().Contain(i => i!["id"]!.GetValue<string>() == pessoa.Id.ToString());

        await using var outro = NovoEscopo();
        var restaurado = await ConfirmarEscritaAsync(outro.ServiceProvider, "restaurar_da_lixeira", new { tipo = "pessoa", id = pessoa.Id.ToString() });
        restaurado["sucesso"]!.GetValue<bool>().Should().BeTrue();
        restaurado["operacaoId"].Should().NotBeNull("toda escrita devolve o id para desfazer");
    }

    /// <summary>Resumo + confirmação de uma ferramenta de escrita simples (resposta com "sucesso").</summary>
    private async Task<JsonObject> ConfirmarEscritaAsync(IServiceProvider services, string ferramenta, object argumentos)
    {
        var resumo = await ChamarAsync(services, ferramenta, argumentos);
        Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
        var comCodigo = JsonSerializer.SerializeToNode(argumentos)!.AsObject();
        comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
        return await ChamarAsync(services, ferramenta, comCodigo.ToJsonString());
    }
}
