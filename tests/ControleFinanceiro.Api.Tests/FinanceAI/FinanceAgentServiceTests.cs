using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

public sealed class FinanceAgentServiceTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private AppDbContext _db = null!;
    private Familia _familiaA = null!;
    private Guid _usuarioId;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();

        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options, currentUser: AnonymousUser.Instance);
        await _db.Database.EnsureCreatedAsync();

        _familiaA = Familia.Criar("Familia A");
        var familiaB = Familia.Criar("Familia B");
        var usuario = Usuario.Criar("google-sub", "usuario@teste.local", "Usuario", null);
        usuario.DefinirFamiliaAtiva(_familiaA.Id);
        _usuarioId = usuario.Id;

        _db.Familias.AddRange(_familiaA, familiaB);
        _db.Usuarios.Add(usuario);
        _db.MembrosFamilia.Add(MembroFamilia.Criar(_familiaA.Id, _usuarioId, PapelFamilia.Administrador));

        var pessoaA = Pessoa.Criar("Pessoa A", TipoPessoa.Fisica, null, null, null, null, [], true);
        pessoaA.AtribuirFamilia(_familiaA.Id);
        var pessoaB = Pessoa.Criar("Pessoa B", TipoPessoa.Fisica, null, null, null, null, [], true);
        pessoaB.AtribuirFamilia(familiaB.Id);
        _db.Pessoas.AddRange(pessoaA, pessoaB);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private FinanceAgentService Criar(ILlmClient llm, params IFinanceTool[] tools) => Criar(llm, 2_000_000, tools);

    private FinanceAgentService Criar(ILlmClient llm, long tokensDiarios, params IFinanceTool[] tools)
    {
        var resolver = new ReferenciaResolver(_db);
        var orcamento = Orcamento(tokensDiarios);
        return new FinanceAgentService(
            new LlmComOrcamento(llm, new SemVisao(), orcamento, _db),
            _db,
            AnonymousUser.Instance,
            tools,
            new ExecutorFerramentas(_db, new ResolvedorArgumentos(resolver), new RegistroConfirmacoes(_db, new Relogio()), new SimulacaoEscrita(_db), NullLogger<ExecutorFerramentas>.Instance),
            new ResumoCadastroPrompt(resolver, _db),
            new NullAgentFileService(),
            new FakeTranscricao(),
            orcamento,
            new PapelAgente(_db, AnonymousUser.Instance),
            new Relogio(),
            NullLogger<FinanceAgentService>.Instance);
    }

    private AgentRequest Pedido(string mensagem, Guid? conversaId = null) => new(mensagem, conversaId)
    {
        FamiliaId = _familiaA.Id,
        UsuarioId = _usuarioId,
        Canal = CanalAi.WhatsApp,
        ContatoExterno = "5531999999999"
    };

    private static LlmCompletion ChamarFerramenta(string nome, string id = "tool-1", string input = "{}") =>
        new(null, [new LlmToolCall(nome, input, id)], new LlmUsage(1, 1), "tool_use");

    private static LlmCompletion Texto(string texto) => new(texto, [], new LlmUsage(1, 1), "end_turn");

    [Fact]
    public async Task Processar_ComFamiliaInformada_DeveAplicarTenantNasFerramentas()
    {
        var tool = new ContarPessoasTool(_db);
        var llm = new LlmGravador(ChamarFerramenta(tool.Name), Texto("ok"));

        await Criar(llm, tool).ProcessarAsync(Pedido("conte as pessoas"), CancellationToken.None);

        tool.TotalPessoasVisiveis.Should().Be(1);
    }

    [Fact]
    public async Task Processar_DeveEnviarToolUseEToolResultNativosEPersistirChamadas()
    {
        var tool = new ContarPessoasTool(_db);
        var llm = new LlmGravador(ChamarFerramenta(tool.Name), Texto("<think>pensando</think>Há 1 pessoa."));

        var resposta = await Criar(llm, tool).ProcessarAsync(Pedido("quantas pessoas?"), CancellationToken.None);

        resposta.Resposta.Should().Be("Há 1 pessoa.");
        resposta.TokensUsados.Should().Be(4);

        var segunda = llm.Requisicoes[1];
        segunda.Messages.Select(m => m.Role).Should().Equal(LlmRole.User, LlmRole.Assistant, LlmRole.ToolResult);
        segunda.Messages[1].ToolCalls!.Single().ToolUseId.Should().Be("tool-1");
        segunda.Messages[2].ToolUseId.Should().Be("tool-1");
        segunda.Messages[2].IsError.Should().BeFalse();
        segunda.Messages[2].Content.Should().Contain("\"total\":1");
        segunda.SystemPrompt.Should().Contain("Familia A").And.Contain("CADASTRO DA FAMÍLIA").And.Contain("Pessoa A");
        llm.Requisicoes[0].Tools!.Select(t => t.Name).Should().Contain(tool.Name);

        var chamadas = await _db.AiToolCalls.AsNoTracking().ToListAsync();
        chamadas.Should().ContainSingle(c => c.NomeFerramenta == tool.Name && c.Status == "ok");
        (await _db.AiMensagens.AsNoTracking().CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task Processar_FerramentaInexistente_DeveDevolverErroEstruturadoAoModelo()
    {
        var llm = new LlmGravador(ChamarFerramenta("nao_existe", id: ""), Texto("Desculpe."));

        await Criar(llm).ProcessarAsync(Pedido("x"), CancellationToken.None);

        var resultado = llm.Requisicoes[1].Messages[^1];
        resultado.Role.Should().Be(LlmRole.ToolResult);
        resultado.IsError.Should().BeTrue();
        resultado.ToolUseId.Should().Be("call_0_0");
        resultado.Content.Should().Contain(CodigoErroFerramenta.FerramentaDesconhecida);
        (await _db.AiToolCalls.AsNoTracking().SingleAsync()).Status.Should().Be("erro");
    }

    [Fact]
    public async Task Processar_ContinuacaoDaConversa_DeveReenviarHistoricoComFerramentas()
    {
        var tool = new ContarPessoasTool(_db);
        var primeira = await Criar(new LlmGravador(ChamarFerramenta(tool.Name), Texto("Há 1 pessoa.")), tool)
            .ProcessarAsync(Pedido("quantas pessoas?"), CancellationToken.None);

        _db.ChangeTracker.Clear();
        var llm = new LlmGravador(Texto("De nada!"));
        var segunda = await Criar(llm, tool).ProcessarAsync(Pedido("obrigado", primeira.ConversaId), CancellationToken.None);

        segunda.ConversaId.Should().Be(primeira.ConversaId);
        var mensagens = llm.Requisicoes[0].Messages;
        mensagens.Select(m => m.Role).Should().Equal(
            LlmRole.User, LlmRole.Assistant, LlmRole.ToolResult, LlmRole.Assistant, LlmRole.User);
        mensagens[1].ToolCalls!.Single().ToolName.Should().Be(tool.Name);
        mensagens[3].Content.Should().Be("Há 1 pessoa.");
        mensagens[4].Content.Should().Be("obrigado");
        (await _db.AiMensagens.AsNoTracking().CountAsync(m => m.ConversaId == primeira.ConversaId)).Should().Be(4);
    }

    [Fact]
    public async Task Processar_ConversaDeOutroUsuario_DeveIniciarNovaConversa()
    {
        var outra = AiConversa.Criar(_familiaA.Id, Guid.NewGuid(), CanalAi.Web);
        outra.AdicionarMensagem("user", "segredo");
        outra.AdicionarMensagem("assistant", "resposta secreta");
        _db.AiConversas.Add(outra);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var llm = new LlmGravador(Texto("oi"));
        var resposta = await Criar(llm).ProcessarAsync(Pedido("olá", outra.Id), CancellationToken.None);

        resposta.ConversaId.Should().NotBe(outra.Id);
        llm.Requisicoes[0].Messages.Should().ContainSingle();
    }

    [Fact]
    public async Task Processar_CredencialSemUsuario_NaoContinuaConversaDeUmUsuario()
    {
        // SEG-14: antes, UsuarioId vazio (API key) continuava qualquer conversa da família.
        var doUsuario = AiConversa.Criar(_familiaA.Id, _usuarioId, CanalAi.Web);
        doUsuario.AdicionarMensagem("user", "segredo");
        _db.AiConversas.Add(doUsuario);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var llm = new LlmGravador(Texto("oi"));
        var resposta = await Criar(llm).ProcessarAsync(Pedido("olá", doUsuario.Id) with { UsuarioId = null }, CancellationToken.None);

        resposta.ConversaId.Should().NotBe(doUsuario.Id);
        llm.Requisicoes[0].Messages.Should().ContainSingle();
    }

    [Fact]
    public async Task Processar_LimiteDeRodadas_DeveForcarRespostaFinal()
    {
        var tool = new ContarPessoasTool(_db);
        var respostas = Enumerable.Range(0, 15).Select(i => ChamarFerramenta(tool.Name, id: $"t{i}")).ToArray();
        var llm = new LlmGravador(respostas);

        var resposta = await Criar(llm, tool).ProcessarAsync(Pedido("loop"), CancellationToken.None);

        llm.Requisicoes.Should().HaveCount(15);
        llm.Requisicoes[^1].SystemPrompt.Should().Contain("LIMITE DE FERRAMENTAS");
        llm.Requisicoes[0].SystemPrompt.Should().NotContain("LIMITE DE FERRAMENTAS");
        resposta.Resposta.Should().Contain("Não consegui concluir");
        (await _db.AiToolCalls.AsNoTracking().CountAsync()).Should().Be(14);
    }

    [Fact]
    public async Task ProcessarStream_DeveEmitirEventosNaOrdem()
    {
        var tool = new ContarPessoasTool(_db);
        var llm = new LlmGravador(ChamarFerramenta(tool.Name), Texto("pronto"));
        var eventos = new List<AgentStreamEvent>();

        await Criar(llm, tool).ProcessarStreamAsync(Pedido("x"), e => { eventos.Add(e); return Task.CompletedTask; }, CancellationToken.None);

        eventos.Select(e => e.Tipo).Should().ContainInOrder(
            AgentStreamEventType.Processando, AgentStreamEventType.Ferramenta, AgentStreamEventType.Texto, AgentStreamEventType.Concluido);
        eventos.Single(e => e.Tipo == AgentStreamEventType.Ferramenta).Dados.Should().Be(tool.Name);
    }

    [Fact]
    public async Task Processar_ComImagem_DeveUsarModeloDeRaciocinioEAnexarImagem()
    {
        var caminho = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.png");
        await File.WriteAllBytesAsync(caminho, [1, 2, 3]);
        try
        {
            var llm = new LlmGravador(Texto("vi a imagem"));

            await Criar(llm).ProcessarAsync(Pedido("o que é isso?") with { ArquivoAnexoPath = caminho, ArquivoAnexoNome = "foto.png" }, CancellationToken.None);

            llm.Requisicoes[0].Tier.Should().Be(LlmModelTier.Reasoning);
            llm.Requisicoes[0].Messages[^1].ImageMimeType.Should().Be("image/png");
            llm.Requisicoes[0].Messages[^1].ImageBase64.Should().Be(Convert.ToBase64String([1, 2, 3]));
        }
        finally
        {
            File.Delete(caminho);
        }
    }

    [Fact]
    public async Task Processar_ComAudio_DeveTranscreverAntes()
    {
        var caminho = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.ogg");
        await File.WriteAllBytesAsync(caminho, [9]);
        try
        {
            var llm = new LlmGravador(Texto("ok"));

            await Criar(llm).ProcessarAsync(Pedido("") with { ArquivoAnexoPath = caminho }, CancellationToken.None);

            llm.Requisicoes[0].Messages[^1].Content.Should().Be("[Áudio transcrito]: gastei 10 reais");
            llm.Requisicoes[0].Tier.Should().Be(LlmModelTier.Fast);
        }
        finally
        {
            File.Delete(caminho);
        }
    }

    // ── SEG-08: custo do agente ──────────────────────────────────────────────

    [Fact]
    public async Task Processar_DeveSomarOConsumoDeTokensDaFamiliaNoDia()
    {
        var tool = new ContarPessoasTool(_db);
        var llm = new LlmGravador(ChamarFerramenta(tool.Name), Texto("ok"));

        await Criar(llm, tool).ProcessarAsync(Pedido("conte"), CancellationToken.None);

        var consumo = await _db.ConsumosLlmDiarios.IgnoreQueryFilters().AsNoTracking().SingleAsync();
        consumo.FamiliaId.Should().Be(_familiaA.Id);
        consumo.TokensEntrada.Should().Be(2);
        consumo.TokensSaida.Should().Be(2);
        consumo.Chamadas.Should().Be(2);
    }

    private OrcamentoAgenteService Orcamento(long tokensDiarios) =>
        new(_db, new Relogio(), Options.Create(new OrcamentoAgenteOptions { TokensDiariosPorFamilia = tokensDiarios }),
            NullLogger<OrcamentoAgenteService>.Instance);

    [Fact]
    public async Task ChamadasForaDoAgente_ContamNoOrcamentoDaFamiliaEParamNoTeto()
    {
        // Insights, categorização e sugestões de conciliação usam ILlmClient direto; a visão do
        // WhatsApp usa ILlmVisionClient. Todas passam pelo LlmComOrcamento.
        _db.DefinirFamiliaCorrente(_familiaA.Id);
        var llm = new LlmGravador(new LlmCompletion("ok", [], new LlmUsage(30, 10), "end_turn"));
        var cliente = new LlmComOrcamento(llm, new SemVisao("texto lido"), Orcamento(100), _db);

        await cliente.CompleteAsync(new LlmRequest(LlmModelTier.Fast, "s", [new LlmMessage(LlmRole.User, "x")]), CancellationToken.None);
        await cliente.AnalisarImagemAsync("sistema", "leia", "AAAA", "image/png", CancellationToken.None);

        var consumo = await _db.ConsumosLlmDiarios.IgnoreQueryFilters().AsNoTracking().SingleAsync();
        consumo.Chamadas.Should().Be(2);
        consumo.TokensEntrada.Should().Be(30 + LlmComOrcamento.TokensEstimadosPorImagem + ("sistema".Length + "leia".Length) / 4);

        var acimaDoTeto = () => cliente.CompleteAsync(
            new LlmRequest(LlmModelTier.Fast, "s", [new LlmMessage(LlmRole.User, "x")]), CancellationToken.None);
        (await acimaDoTeto.Should().ThrowAsync<ControleFinanceiro.Application.Common.Exceptions.LlmUnavailableException>())
            .WithMessage(OrcamentoAgenteService.MensagemExcedido);
        llm.Requisicoes.Should().HaveCount(1);
    }

    [Fact]
    public async Task Processar_OrcamentoDiarioEsgotado_RespondeSemChamarOProvedor()
    {
        var primeira = new LlmGravador(Texto("ok"));
        await Criar(primeira, 2).ProcessarAsync(Pedido("oi"), CancellationToken.None);

        var segunda = new LlmGravador(Texto("não deveria"));
        var resposta = await Criar(segunda, 2).ProcessarAsync(Pedido("de novo"), CancellationToken.None);

        segunda.Requisicoes.Should().BeEmpty();
        resposta.Resposta.Should().Be(OrcamentoAgenteService.MensagemExcedido);
    }

    [Fact]
    public async Task Processar_OrcamentoEsgotadoNoMeio_ParaAntesDaProximaRodada()
    {
        var tool = new ContarPessoasTool(_db);
        var llm = new LlmGravador(ChamarFerramenta(tool.Name), Texto("não deveria"));

        var resposta = await Criar(llm, 2, tool).ProcessarAsync(Pedido("conte"), CancellationToken.None);

        llm.Requisicoes.Should().HaveCount(1);
        resposta.Resposta.Should().Be(OrcamentoAgenteService.MensagemExcedido);
    }

    [Fact]
    public async Task Processar_ComImagem_EnviaAImagemSoNaPrimeiraRodada()
    {
        var caminho = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.png");
        await File.WriteAllBytesAsync(caminho, [1, 2, 3]);
        try
        {
            var tool = new ContarPessoasTool(_db);
            var llm = new LlmGravador(ChamarFerramenta(tool.Name), Texto("pronto"));

            await Criar(llm, tool).ProcessarAsync(Pedido("lance isso") with { ArquivoAnexoPath = caminho, ArquivoAnexoNome = "foto.png" }, CancellationToken.None);

            llm.Requisicoes[0].Messages[0].ImageBase64.Should().NotBeNull();
            llm.Requisicoes[1].Messages.Should().OnlyContain(m => m.ImageBase64 == null);
            llm.Requisicoes[1].Tier.Should().Be(LlmModelTier.Fast);
        }
        finally
        {
            File.Delete(caminho);
        }
    }

    [Fact]
    public async Task Processar_SemAnexo_NaoEnviaFerramentasQueLeemOAnexo()
    {
        var leitura = new FerramentaNomeada("ler_documento_anexo");
        var outra = new FerramentaNomeada("buscar_saldo_atual");
        var llm = new LlmGravador(Texto("ok"));

        await Criar(llm, leitura, outra).ProcessarAsync(Pedido("saldo?"), CancellationToken.None);

        llm.Requisicoes[0].Tools!.Select(t => t.Name).Should().Equal("buscar_saldo_atual");
    }

    [Fact]
    public async Task Processar_FerramentaDeEscrita_VaiAoModeloComOCampoDeConfirmacao()
    {
        var escrita = new FerramentaNomeada("gerenciar_categoria");
        var llm = new LlmGravador(Texto("ok"));

        await Criar(llm, escrita).ProcessarAsync(Pedido("crie a categoria"), CancellationToken.None);

        var definicao = llm.Requisicoes[0].Tools!.Single();
        definicao.InputSchema.Should().Contain("\"confirmacao\"");
        definicao.Description.Should().Contain("aguardando_confirmacao");
    }

    // LOG-11: resposta de texto cortada pelo limite de tokens pede continuação e junta as partes.
    [Fact]
    public async Task Processar_TextoCortadoPorMaxTokens_PedeContinuacaoEJuntaAsPartes()
    {
        var llm = new LlmGravador(
            new LlmCompletion("Primeira parte", [], new LlmUsage(1, 1), "max_tokens"),
            new LlmCompletion(" e segunda parte.", [], new LlmUsage(1, 1), "end_turn"));

        var resposta = await Criar(llm).ProcessarAsync(Pedido("explique"), CancellationToken.None);

        resposta.Resposta.Should().Be("Primeira parte e segunda parte.");
        llm.Requisicoes.Should().HaveCount(2);
        llm.Requisicoes[1].Messages.Select(m => m.Role).Should().Equal(LlmRole.User, LlmRole.Assistant, LlmRole.User);
        llm.Requisicoes[1].Messages[1].Content.Should().Be("Primeira parte");
    }

    // LOG-11: continuação limitada; se ainda cortar, avisa o usuário em vez de parecer completa.
    [Fact]
    public async Task Processar_TextoSempreCortado_AvisaQueARespostaFoiCortada()
    {
        var cortadas = Enumerable.Range(0, 5).Select(i => new LlmCompletion($"parte{i} ", [], new LlmUsage(1, 1), "max_tokens")).ToArray();
        var llm = new LlmGravador(cortadas);

        var resposta = await Criar(llm).ProcessarAsync(Pedido("explique"), CancellationToken.None);

        llm.Requisicoes.Count.Should().BeLessThan(5);
        resposta.Resposta.Should().Contain("cortada");
    }

    // LOG-11: chamada de ferramenta cortada pelo limite não é executada com JSON incompleto.
    [Fact]
    public async Task Processar_FerramentaCortadaPorMaxTokens_NaoExecutaEPedeParaDividir()
    {
        var tool = new ContarPessoasTool(_db);
        var llm = new LlmGravador(
            new LlmCompletion(null, [new LlmToolCall(tool.Name, """{"itens":[{"a":1},""", "t1")], new LlmUsage(1, 1), "max_tokens"),
            Texto("Vou dividir."));

        var resposta = await Criar(llm, tool).ProcessarAsync(Pedido("conte"), CancellationToken.None);

        tool.TotalPessoasVisiveis.Should().Be(0);
        resposta.Resposta.Should().Be("Vou dividir.");
        var aviso = llm.Requisicoes[1].Messages[^1];
        aviso.Role.Should().Be(LlmRole.User);
        aviso.Content.Should().Contain("limite");
        llm.Requisicoes[1].Messages.Should().NotContain(m => m.ToolCalls != null);
    }

    // LOG-27: o uso de tokens de uma rodada não é repetido em cada chamada da rodada.
    [Fact]
    public async Task Processar_DuasChamadasNaMesmaRodada_TokensDaRodadaContamUmaVez()
    {
        var tool = new ContarPessoasTool(_db);
        var llm = new LlmGravador(
            new LlmCompletion(null, [new LlmToolCall(tool.Name, "{}", "a"), new LlmToolCall(tool.Name, "{}", "b")], new LlmUsage(100, 10), "tool_use"),
            new LlmCompletion("ok", [], new LlmUsage(50, 5), "end_turn"));

        var resposta = await Criar(llm, tool).ProcessarAsync(Pedido("conte"), CancellationToken.None);

        var chamadas = await _db.AiToolCalls.AsNoTracking().ToListAsync();
        chamadas.Should().HaveCount(2);
        chamadas.Sum(c => c.TokensEntrada + c.TokensSaida).Should().Be(110);
        var assistente = await _db.AiMensagens.AsNoTracking().SingleAsync(m => m.ConversaId == resposta.ConversaId && m.Papel == "assistant");
        (assistente.TokensEntrada + assistente.TokensSaida).Should().Be(165);
        chamadas.Should().OnlyContain(c => c.MensagemId == assistente.Id);
    }

    // INT-41: falha do modelo numa rodada posterior não apaga o rastro do que já foi executado.
    [Fact]
    public async Task Processar_FalhaDoModeloDepoisDeFerramenta_GravaMensagemEChamadaAntesDePropagar()
    {
        var tool = new ContarPessoasTool(_db);
        var llm = new LlmGravador(ChamarFerramenta(tool.Name)); // a segunda rodada falha (fila vazia)

        var processar = () => Criar(llm, tool).ProcessarAsync(Pedido("quantas pessoas?"), CancellationToken.None);

        await processar.Should().ThrowAsync<InvalidOperationException>();
        var chamadas = await _db.AiToolCalls.AsNoTracking().ToListAsync();
        chamadas.Should().ContainSingle(c => c.NomeFerramenta == tool.Name);
        var mensagens = await _db.AiMensagens.AsNoTracking().ToListAsync();
        mensagens.Should().Contain(m => m.Papel == "user" && m.Conteudo == "quantas pessoas?");
        mensagens.Should().Contain(m => m.Papel == "assistant" && m.Conteudo.Contains(tool.Name));
    }

    private sealed class FerramentaNomeada(string nome) : IFinanceTool
    {
        public string Name => nome;
        public string Description => nome;
        public string InputSchema => """{"type":"object","properties":{}}""";
        public Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken) =>
            Task.FromResult("""{"sucesso":true}""");
    }

    private sealed class ContarPessoasTool(IAppDbContext db) : IFinanceTool
    {
        public int TotalPessoasVisiveis { get; private set; }

        // Nome de uma ferramenta de leitura: escritas passam pelo protocolo de confirmação.
        public string Name => "listar_pessoas";

        public string Description => "Conta pessoas visiveis no tenant corrente.";

        public string InputSchema => """{"type":"object","properties":{}}""";

        public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
        {
            TotalPessoasVisiveis = await db.Pessoas.CountAsync(cancellationToken);
            return JsonSerializer.Serialize(new { total = TotalPessoasVisiveis });
        }
    }

    /// <summary>Devolve as respostas em sequência e guarda uma cópia de cada requisição.</summary>
    private sealed class SemVisao(string? resposta = null) : ILlmVisionClient
    {
        public Task<string?> AnalisarImagemAsync(string systemPrompt, string userText, string imagemBase64, string mimeType,
            CancellationToken cancellationToken) => Task.FromResult(resposta);
    }

    private sealed class LlmGravador(params LlmCompletion[] completions) : ILlmClient
    {
        private readonly Queue<LlmCompletion> _completions = new(completions);

        public List<LlmRequest> Requisicoes { get; } = [];

        public Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
        {
            Requisicoes.Add(request with { Messages = request.Messages.ToList() });
            return Task.FromResult(_completions.Dequeue());
        }
    }

    private sealed class Relogio : IClock
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }

    private sealed class AnonymousUser : ICurrentUser
    {
        public static readonly AnonymousUser Instance = new();

        public bool IsAuthenticated => false;

        public string? UserId => null;

        public string? UserEmail => null;

        public Guid? WorkspaceId => null;

        public Guid? FamiliaId => WorkspaceId;

        public string? Papel => null;
    }

    private sealed class NullAgentFileService : IAgentFileService
    {
        public Task<AgentFileOutput> SalvarAsync(Guid familiaId, string nomeArquivo, string mimeType, byte[] conteudo, CancellationToken cancellationToken)
            => Task.FromResult(new AgentFileOutput(nomeArquivo, mimeType, $"/fake/{nomeArquivo}", conteudo.Length));

        public Task<byte[]> LerAsync(string url, CancellationToken cancellationToken)
            => Task.FromResult(Array.Empty<byte>());
    }

    private sealed class FakeTranscricao : ITranscricaoAudioService
    {
        public Task<string?> TranscreverAsync(string midiaBase64, string mimeType, CancellationToken cancellationToken)
            => Task.FromResult<string?>("gastei 10 reais");
    }
}
