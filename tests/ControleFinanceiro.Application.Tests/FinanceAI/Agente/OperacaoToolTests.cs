using System.Text.Json.Nodes;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.FinanceAI.Agente;

public sealed class OperacaoToolTests
{
    private static readonly ToolContext Contexto = new(Guid.NewGuid(), Guid.NewGuid(), PapelFamilia.Membro, "Família");

    private static OperacaoTool Nova(IOperacaoAgente operacao) => new(operacao, new Relogio(), new RegistroConfirmacoesFalso());

    // Cada chamada simula um novo turno: a confirmação só vale depois da resposta do usuário.
    private static ToolContext NovoTurno() => Contexto with { TurnoId = Guid.NewGuid() };

    private static JsonObject Executar(OperacaoTool tool, string json, ToolContext? contexto = null) =>
        JsonNode.Parse(tool.ExecuteAsync(json, contexto ?? NovoTurno(), CancellationToken.None).GetAwaiter().GetResult())!.AsObject();

    [Fact]
    public void Metadados_DevemVirDaOperacaoComSchemaGerado()
    {
        var tool = Nova(new OperacaoFalsa());

        tool.Name.Should().Be("operacao_teste");
        tool.Operacao.Should().BeOfType<OperacaoFalsa>();
        tool.Description.Should().StartWith("Operação de teste.").And.Contain("aguardando_confirmacao");

        var schema = JsonNode.Parse(tool.InputSchema)!.AsObject();
        schema["required"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("descricao");
        var props = schema["properties"]!.AsObject();
        props["valor"]!["type"]!.GetValue<string>().Should().Be("number");
        props["parcelas"]!["type"]!.GetValue<string>().Should().Be("integer");
        props["pago"]!["type"]!.GetValue<string>().Should().Be("boolean");
        props["data"]!["description"]!.GetValue<string>().Should().Contain("AAAA-MM-DD");
        props["conta"]!["description"]!.GetValue<string>().Should().Contain("nome");
        props["tipo"]!["enum"]!.AsArray().Should().HaveCount(2);
        props.ContainsKey(OperacaoTool.CampoConfirmacao).Should().BeTrue();
        props["rateios"]!["type"]!.GetValue<string>().Should().Be("array");
        var itens = props["rateios"]!["items"]!.AsObject();
        itens["type"]!.GetValue<string>().Should().Be("object");
        itens["required"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("categoria", "valor");
        itens["properties"]!["valor"]!["type"]!.GetValue<string>().Should().Be("number");
    }

    [Fact]
    public void Execute_ComPendencias_DeveRetornarIncompletoSemExecutar()
    {
        var operacao = new OperacaoFalsa();
        var resposta = Executar(Nova(operacao), """{"valor":"abc"}""");

        resposta["status"]!.GetValue<string>().Should().Be("incompleto");
        resposta["faltando"]!.AsArray().Select(p => p!["campo"]!.GetValue<string>()).Should().BeEquivalentTo("descricao", "valor");
        resposta["proximoPasso"]!.GetValue<string>().Should().Contain("faltando");
        operacao.Execucoes.Should().Be(0);
    }

    [Fact]
    public void Execute_DuasEtapas_SoExecutaComCodigoCorreto()
    {
        var operacao = new OperacaoFalsa();
        var tool = Nova(operacao);

        var resumo = Executar(tool, """{"descricao":"Mercado","valor":10}""");
        resumo["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao");
        resumo["resumo"]!.GetValue<string>().Should().Contain("Descrição: Mercado").And.Contain("(padrão)");
        resumo["avisos"]!.AsArray().Should().ContainSingle();
        var codigo = resumo["confirmacao"]!.GetValue<string>();
        codigo.Should().StartWith("cf-").And.HaveLength(13);
        operacao.Execucoes.Should().Be(0);

        var errado = Executar(tool, """{"descricao":"Mercado","valor":10,"confirmacao":"cf-0000000000"}""");
        errado["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao");
        errado["avisos"]![0]!.GetValue<string>().Should().Contain("mudaram");
        operacao.Execucoes.Should().Be(0);

        var concluido = Executar(tool, $$"""{"descricao":"Mercado","valor":10,"confirmacao":"{{codigo.ToUpperInvariant()}}"}""");
        concluido["status"]!.GetValue<string>().Should().Be("concluido");
        concluido["sucesso"]!.GetValue<bool>().Should().BeTrue();
        concluido["resultado"]!["gravado"]!.GetValue<string>().Should().Be("Mercado");
        operacao.Execucoes.Should().Be(1);

        var repetido = Executar(tool, $$"""{"descricao":"Mercado","valor":10,"confirmacao":"{{codigo}}"}""");
        repetido["status"]!.GetValue<string>().Should().Be("ja_executado");
        operacao.Execucoes.Should().Be(1);
    }

    [Fact]
    public void Execute_ConfirmacaoNoMesmoTurno_NaoExecuta()
    {
        var operacao = new OperacaoFalsa();
        var tool = Nova(operacao);
        var turno = NovoTurno();
        var codigo = Executar(tool, """{"descricao":"Mercado","valor":10}""", turno)["confirmacao"]!.GetValue<string>();

        var resposta = Executar(tool, $$"""{"descricao":"Mercado","valor":10,"confirmacao":"{{codigo}}"}""", turno);

        resposta["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao");
        resposta["confirmacao"]!.GetValue<string>().Should().Be(codigo);
        resposta["avisos"]![0]!.GetValue<string>().Should().Contain("nova mensagem");
        operacao.Execucoes.Should().Be(0);
    }

    [Fact]
    public void Execute_ComoVisualizador_NaoConfereOPapel_EssaRegraFicaNoExecutor()
    {
        var resposta = Executar(Nova(new OperacaoFalsa()), """{"descricao":"x"}""",
            NovoTurno() with { Papel = PapelFamilia.Visualizador });

        resposta["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao");
    }

    [Fact]
    public void Execute_DadosAlterados_InvalidaCodigoAnterior()
    {
        var tool = Nova(new OperacaoFalsa());
        var codigo = Executar(tool, """{"descricao":"Mercado","valor":10}""")["confirmacao"]!.GetValue<string>();

        var resposta = Executar(tool, $$"""{"descricao":"Mercado","valor":11,"confirmacao":"{{codigo}}"}""");

        resposta["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao");
        resposta["confirmacao"]!.GetValue<string>().Should().NotBe(codigo);
    }

    [Fact]
    public void CalcularImpressao_DependeDaFamiliaUsuarioEDados()
    {
        var plano = new PlanoOperacao();
        plano.Definir("a", "A", "1", 1m, OrigemValor.Informado);

        var impressao = OperacaoTool.CalcularImpressao("op", Contexto, plano);

        impressao.Should().HaveLength(64);
        OperacaoTool.CalcularImpressao("op", NovoTurno(), plano).Should().Be(impressao);
        OperacaoTool.CalcularImpressao("op", Contexto with { UsuarioId = Guid.NewGuid() }, plano).Should().NotBe(impressao);
        OperacaoTool.CalcularImpressao("outra", Contexto, plano).Should().NotBe(impressao);
    }

    [Fact]
    public void PlanoOperacao_DeveCanonizarValoresEDeduplicar()
    {
        var plano = new PlanoOperacao();
        plano.Definir("valor", "Valor", "R$ 10", 10m, OrigemValor.Informado);
        plano.Definir("valor", "Valor", "R$ 12", 12.5m, OrigemValor.Informado);
        plano.Definir("data", "Data", "01/02/2026", new DateOnly(2026, 2, 1), OrigemValor.Padrao);
        plano.Definir("pago", "Pago", "sim", true, OrigemValor.Informado);
        plano.Definir("parcelas", "Parcelas", "3", 3, OrigemValor.Historico);
        plano.Definir("nada", "Nada", "-", null, OrigemValor.UnicaOpcao);
        plano.Definir("cadastro", "Cadastro", "x", "texto", OrigemValor.Cadastro);
        plano.Definir("descricao", "Descrição", "y", "y", OrigemValor.Descricao);
        plano.Pendente("x", "Primeira");
        plano.Pendente("x", "Duplicada");
        plano.AdicionarPendencias([new PendenciaCampo("y", "Outra")]);
        plano.Avisar("aviso");
        plano.Avisar("aviso");

        plano.ImpressaoDigital().Should().Be("cadastro=texto|data=2026-02-01|descricao=y|nada=|pago=1|parcelas=3|valor=12.50");
        plano.Pendencias.Should().HaveCount(2);
        plano.PossuiPendencia("x").Should().BeTrue();
        plano.Pronto.Should().BeFalse();
        plano.Avisos.Should().ContainSingle();
        plano.Resumo().Should().Contain("(sugerido pelo histórico)").And.Contain("(única opção cadastrada)")
            .And.Contain("(padrão do cadastro)").And.Contain("(identificado pela descrição)");
        PlanoOperacao.DescreverOrigem(OrigemValor.Informado).Should().BeNull();
    }

    private sealed class Relogio : IClock
    {
        public DateTime UtcNow => new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
    }

    private sealed class OperacaoFalsa : IOperacaoAgente
    {
        public int Execucoes { get; private set; }

        public string Nome => "operacao_teste";

        public string Titulo => "Teste";

        public string Descricao => "Operação de teste.";

        public IReadOnlyList<CampoOperacao> Campos { get; } =
        [
            new("descricao", TipoCampo.Texto, "Descrição", Obrigatorio: true),
            new("valor", TipoCampo.Numero, "Valor"),
            new("parcelas", TipoCampo.Inteiro, "Parcelas"),
            new("pago", TipoCampo.Booleano, "Pago"),
            new("data", TipoCampo.Data, "Data"),
            new("conta", TipoCampo.Referencia, "Conta"),
            new("tipo", TipoCampo.Texto, "Tipo", Valores: ["a", "b"]),
            new("rateios", TipoCampo.Lista, "Rateios", Itens:
            [
                new("categoria", TipoCampo.Referencia, "Categoria", Obrigatorio: true),
                new("valor", TipoCampo.Numero, "Valor", Obrigatorio: true)
            ])
        ];

        public Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken)
        {
            var plano = new PlanoOperacao();
            if (dados.Texto("descricao") is { } descricao)
                plano.Definir("descricao", "Descrição", descricao, descricao, OrigemValor.Informado);
            else
                plano.Pendente("descricao", "Qual a descrição?");

            if (dados.Decimal("valor") is { } valor)
                plano.Definir("valor", "Valor", Formato.Moeda(valor), valor, OrigemValor.Informado);

            plano.Definir("data", "Data", Formato.Data(dados.Hoje), dados.Hoje, OrigemValor.Padrao);
            plano.Avisar("Aviso de teste");
            plano.Comando = dados.Texto("descricao");
            return Task.FromResult(plano);
        }

        public Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken)
        {
            Execucoes++;
            return Task.FromResult<object>(new { gravado = (string)plano.Comando! });
        }
    }
}

public sealed class DescreverOperacoesToolTests
{
    private static readonly ToolContext Contexto = new(Guid.NewGuid(), Guid.NewGuid(), PapelFamilia.Membro, "Família");

    [Fact]
    public async Task Execute_SemFiltro_DeveListarTodasAsOperacoesComCampos()
    {
        var tool = new DescreverOperacoesTool([new OperacaoSimples("op_a"), new OperacaoSimples("op_b")]);

        tool.Name.Should().Be("descrever_operacoes");
        tool.Description.Should().NotBeNullOrWhiteSpace();
        JsonNode.Parse(tool.InputSchema).Should().NotBeNull();

        var resposta = JsonNode.Parse(await tool.ExecuteAsync("{}", Contexto, CancellationToken.None))!.AsObject();

        resposta["protocolo"]!.GetValue<string>().Should().Contain("confirmacao");
        var operacoes = resposta["operacoes"]!.AsArray();
        operacoes.Should().HaveCount(2);
        operacoes[0]!["campos"]![0]!["tipo"]!.GetValue<string>().Should().Be("texto");
        operacoes[0]!["campos"]![0]!["obrigatorio"]!.GetValue<bool>().Should().BeTrue();
    }

    [Fact]
    public async Task Execute_ComFiltro_DeveRetornarSoAOperacaoOuErroComOpcoes()
    {
        var tool = new DescreverOperacoesTool([new OperacaoSimples("op_a"), new OperacaoSimples("op_b")]);

        var filtrada = JsonNode.Parse(await tool.ExecuteAsync("""{"operacao":"OP_B"}""", Contexto, CancellationToken.None))!;
        filtrada["operacoes"]!.AsArray().Should().ContainSingle();

        var erro = JsonNode.Parse(await tool.ExecuteAsync("""{"operacao":"nao_existe"}""", Contexto, CancellationToken.None))!;
        erro["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.EntradaInvalida);
        erro["opcoes"]!.AsArray().Should().HaveCount(2);
    }

    private sealed class OperacaoSimples(string nome) : IOperacaoAgente
    {
        public string Nome => nome;

        public string Titulo => nome.ToUpperInvariant();

        public string Descricao => "Descrição " + nome;

        public IReadOnlyList<CampoOperacao> Campos { get; } = [new("descricao", TipoCampo.Texto, "Descrição", Obrigatorio: true)];

        public Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken) =>
            Task.FromResult(new PlanoOperacao());

        public Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken) =>
            Task.FromResult<object>(new { });
    }
}
