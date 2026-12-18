using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// O papel é aplicado no ponto único de despacho (chat, WhatsApp e MCP): um
/// Visualizador só executa ferramentas declaradas como somente leitura.
/// </summary>
public sealed class ExecutorFerramentasPapelTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private sealed class FerramentaEspia(string nome) : IFinanceTool
    {
        public bool Executou { get; private set; }
        public string Name => nome;
        public string Description => nome;
        public string InputSchema => "{}";

        public Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
        {
            Executou = true;
            return Task.FromResult("""{"sucesso":true}""");
        }
    }

    private async Task<(ResultadoFerramenta Resultado, JsonObject Saida)> ExecutarAsync(
        IServiceProvider services, IFinanceTool ferramenta, PapelFamilia papel, string? escopoApiKey = null)
    {
        var executor = services.GetRequiredService<IExecutorFerramentas>();
        var contexto = Contexto(papel) with { EscopoApiKey = escopoApiKey };
        var resultado = await executor.ExecutarAsync(ferramenta, "{}", contexto, CancellationToken.None);
        return (resultado, JsonNode.Parse(resultado.Saida)!.AsObject());
    }

    /// <summary>Escrita: a primeira chamada só resume (SEG-06); a segunda, com o código, executa.</summary>
    private async Task<(ResultadoFerramenta Resultado, JsonObject Saida)> ExecutarConfirmandoAsync(
        IServiceProvider services, IFinanceTool ferramenta, PapelFamilia papel, string? escopoApiKey = null)
    {
        var executor = services.GetRequiredService<IExecutorFerramentas>();
        // Contexto novo a cada chamada: mesmo TurnoId não confirma (SEG-12).
        var resumo = await executor.ExecutarAsync(
            ferramenta, "{}", Contexto(papel) with { EscopoApiKey = escopoApiKey }, CancellationToken.None);
        var codigo = JsonNode.Parse(resumo.Saida)!["confirmacao"]!.GetValue<string>();
        var resultado = await executor.ExecutarAsync(
            ferramenta, $$"""{"confirmacao":"{{codigo}}"}""",
            Contexto(papel) with { EscopoApiKey = escopoApiKey }, CancellationToken.None);
        return (resultado, JsonNode.Parse(resultado.Saida)!.AsObject());
    }

    [Theory]
    [InlineData("criar_item_conciliacao")]
    [InlineData("gerenciar_importacao_whatsapp")]
    [InlineData("ferramenta_nova_sem_classificacao")]
    public async Task Visualizador_NaoExecutaFerramentaQueNaoSejaSomenteLeitura(string nome)
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var espia = new FerramentaEspia(nome);

            var (resultado, saida) = await ExecutarAsync(scope.ServiceProvider, espia, PapelFamilia.Visualizador);

            resultado.Sucesso.Should().BeFalse();
            saida["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.Permissao);
            espia.Executou.Should().BeFalse("a ferramenta não pode rodar para um Visualizador");
        }
    }

    [Theory]
    [InlineData(PapelFamilia.Membro)]
    [InlineData(PapelFamilia.Administrador)]
    public async Task MembroEAdministrador_ContinuamExecutandoFerramentasDeEscrita(PapelFamilia papel)
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var espia = new FerramentaEspia("criar_item_conciliacao");

            var (resultado, _) = await ExecutarConfirmandoAsync(scope.ServiceProvider, espia, papel);

            resultado.Sucesso.Should().BeTrue();
            espia.Executou.Should().BeTrue();
        }
    }

    [Fact]
    public async Task Visualizador_ExecutaFerramentaSomenteLeitura()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var espia = new FerramentaEspia("buscar_saldo_atual");

            var (resultado, _) = await ExecutarAsync(scope.ServiceProvider, espia, PapelFamilia.Visualizador);

            resultado.Sucesso.Should().BeTrue();
            espia.Executou.Should().BeTrue();
        }
    }

    [Fact]
    public async Task TodaFerramentaRegistradaDeEscrita_DeveSerNegadaAoVisualizador()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var registradas = scope.ServiceProvider.GetServices<IFinanceTool>().ToList();
            var escrita = registradas.Where(f => !FerramentasSomenteLeitura.Contem(f.Name)).ToList();

            escrita.Select(f => f.Name).Should().Contain([
                "criar_lancamento", "criar_recebimento", "liquidar_lancamento", "criar_transferencia", "editar_transferencia", "cancelar_transferencia",
                "alterar_lancamento", "cancelar_lancamento", "criar_reembolso", "criar_reembolso_conta_receber", "confirmar_importacao_fatura",
                "criar_item_conciliacao", "vincular_item_conciliacao", "ignorar_item_conciliacao",
                "iniciar_conciliacao_bancaria", "iniciar_conciliacao_fatura", "gerenciar_item_conciliacao_bancaria",
                "gerenciar_importacao_whatsapp", "gerenciar_item_importacao_whatsapp",
                "duplicar_lancamento", "cancelar_reembolso", "gerenciar_reembolso_recorrente"]);
            escrita.Should().OnlyContain(f =>
                !f.Name.StartsWith("buscar_") && !f.Name.StartsWith("listar_"));
            registradas.Where(f => f.Name.StartsWith("gerenciar_") || f.Name.StartsWith("criar_"))
                .Should().OnlyContain(f => !FerramentasSomenteLeitura.Contem(f.Name));

            foreach (var ferramenta in escrita)
            {
                var (resultado, saida) = await ExecutarAsync(scope.ServiceProvider, ferramenta, PapelFamilia.Visualizador);

                resultado.Sucesso.Should().BeFalse(ferramenta.Name);
                saida["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.Permissao, ferramenta.Name);
            }
        }
    }

    [Fact]
    public async Task ListaDeSomenteLeitura_SoTemFerramentasRegistradas()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var registradas = scope.ServiceProvider.GetServices<IFinanceTool>().Select(f => f.Name).ToHashSet();

            FerramentasSomenteLeitura.Nomes.Should().BeSubsetOf(registradas);
        }
    }

    // ── SEG-13: Membro × Administrador no mesmo ponto de despacho ────────────

    [Theory]
    [InlineData("gerenciar_fechamento")]
    [InlineData("gerenciar_fatura")]
    [InlineData("gerenciar_categoria")]
    [InlineData("gerenciar_forma_pagamento")]
    public async Task Membro_NaoExecutaFerramentaApenasAdministrador(string nome)
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var espia = new FerramentaEspia(nome);

            var (resultado, saida) = await ExecutarAsync(scope.ServiceProvider, espia, PapelFamilia.Membro);

            resultado.Sucesso.Should().BeFalse();
            saida["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.Permissao);
            saida["erro"]!.GetValue<string>().Should().Contain("administradores");
            espia.Executou.Should().BeFalse("a ferramenta não pode rodar para um Membro");
        }
    }

    /// <summary>
    /// Paridade de papel com a tela/API: o Membro cancela lançamento, cria/cancela reembolso e
    /// pausa/retoma recorrência na tela (sem [ApenasAdministrador]), então o MCP também deixa.
    /// </summary>
    [Theory]
    [InlineData("cancelar_lancamento")]
    [InlineData("cancelar_reembolso")]
    [InlineData("criar_reembolso")]
    [InlineData("criar_reembolso_conta_receber")]
    [InlineData("gerenciar_recorrencia")]
    [InlineData("gerenciar_reembolso_recorrente")]
    public async Task Membro_ExecutaComoNaTela(string nome)
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            FerramentasApenasAdministrador.Contem(nome).Should().BeFalse();
            var espia = new FerramentaEspia(nome);

            var (resultado, _) = await ExecutarConfirmandoAsync(scope.ServiceProvider, espia, PapelFamilia.Membro);

            resultado.Sucesso.Should().BeTrue();
            espia.Executou.Should().BeTrue();
        }
    }

    [Fact]
    public async Task Administrador_ExecutaFerramentaApenasAdministrador()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var espia = new FerramentaEspia("gerenciar_fechamento");

            var (resultado, _) = await ExecutarConfirmandoAsync(scope.ServiceProvider, espia, PapelFamilia.Administrador);

            resultado.Sucesso.Should().BeTrue();
            espia.Executou.Should().BeTrue();
        }
    }

    [Fact]
    public async Task TodaFerramentaApenasAdministrador_DeveSerNegadaAoMembroNoDespacho()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var registradas = scope.ServiceProvider.GetServices<IFinanceTool>().ToList();
            var nomes = registradas.Select(f => f.Name).ToHashSet();

            FerramentasApenasAdministrador.Nomes.Should().BeSubsetOf(nomes);
            FerramentasApenasAdministrador.Nomes.Should().NotIntersectWith(FerramentasSomenteLeitura.Nomes);
            // Fechar e reabrir competência exigem [ApenasAdministrador] na API REST.
            FerramentasApenasAdministrador.Nomes.Should().Contain("gerenciar_fechamento");
            // A descrição que a LLM lê não pode prometer uma restrição que o despacho não aplica.
            registradas.Where(f => f.Description.Contains("Apenas administradores", StringComparison.OrdinalIgnoreCase))
                .Select(f => f.Name)
                .Should().BeSubsetOf(FerramentasApenasAdministrador.Nomes);

            foreach (var ferramenta in registradas.Where(f => FerramentasApenasAdministrador.Contem(f.Name)))
            {
                var (resultado, saida) = await ExecutarAsync(scope.ServiceProvider, ferramenta, PapelFamilia.Membro);

                resultado.Sucesso.Should().BeFalse(ferramenta.Name);
                saida["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.Permissao, ferramenta.Name);
            }
        }
    }

    // ── Chave de escrita gerencia categorias sem ser administrador ──────────

    [Theory]
    [InlineData(EscopoApiKey.Escrita)]
    [InlineData(EscopoApiKey.Legado)]
    public async Task ChaveDeEscrita_Membro_GerenciaCategoria(string escopo)
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var espia = new FerramentaEspia("gerenciar_categoria");

            var (resultado, _) = await ExecutarConfirmandoAsync(
                scope.ServiceProvider, espia, PapelFamilia.Membro, escopo);

            resultado.Sucesso.Should().BeTrue();
            espia.Executou.Should().BeTrue();
        }
    }

    [Theory]
    [InlineData(EscopoApiKey.Leitura)]
    [InlineData(EscopoApiKey.Worker)]
    public async Task ChaveSemEscrita_NaoGerenciaCategoria(string escopo)
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var espia = new FerramentaEspia("gerenciar_categoria");

            // Sem escopo de escrita a chave opera como Visualizador (PapelAgente).
            var (resultado, saida) = await ExecutarAsync(
                scope.ServiceProvider, espia, PapelFamilia.Visualizador, escopo);

            resultado.Sucesso.Should().BeFalse();
            saida["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.Permissao);
            espia.Executou.Should().BeFalse();
        }
    }

    [Fact]
    public async Task ChaveDeEscrita_NaoLiberaOutrasFerramentasDeAdministrador()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var espia = new FerramentaEspia("gerenciar_fechamento");

            var (resultado, saida) = await ExecutarAsync(
                scope.ServiceProvider, espia, PapelFamilia.Membro, EscopoApiKey.Escrita);

            resultado.Sucesso.Should().BeFalse();
            saida["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.Permissao);
            espia.Executou.Should().BeFalse();
        }
    }

    [Fact]
    public void PromptDoSistema_NaoPrometeEscopoDeMembroQueNaoExiste()
    {
        var prompt = ControleFinanceiro.Application.FinanceAI.FinanceAgentSystemPrompt.Build(
            "Família Teste", "Membro", new DateOnly(2026, 1, 15));

        prompt.Should().NotContain("Membro consulta os próprios dados");
        prompt.Should().Contain("Membro consulta e lança");
    }
}
