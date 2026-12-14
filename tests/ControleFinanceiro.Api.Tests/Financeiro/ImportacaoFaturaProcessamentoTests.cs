using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Application.Financeiro.Importacao;
using ControleFinanceiro.Contracts.Conciliacao;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// Processamento em segundo plano da importação de fatura com o leitor de PDF e o modelo de linguagem
/// substituídos: senha, leitura parcial, limite de envios simultâneos e sugestões que nunca travam o envio.
/// </summary>
public sealed class ImportacaoFaturaProcessamentoTests
{
    private static byte[] Pdf(string marcador) => Encoding.ASCII.GetBytes("%PDF-1.7\n" + marcador);

    private static async Task<(CustomWebApplicationFactory Factory, HttpClient Client, FinancialFixtureSeed.FixtureIds Fixture)> SubirAsync(
        Action<IServiceCollection> configurar)
    {
        var factory = new CustomWebApplicationFactory(configurar);
        await factory.InitializeAsync();
        var client = factory.CreateClient();
        return (factory, client, await FinancialFixtureSeed.CreateAsync(client));
    }

    private static Action<IServiceCollection> ComLeitor(LeitorFalso leitor) => services =>
    {
        services.RemoveAll<IPdfFaturaReader>();
        services.AddSingleton<IPdfFaturaReader>(leitor);
    };

    private static object Criar(FinancialFixtureSeed.FixtureIds f, string descricao, decimal valor) => new
    {
        descricao,
        recebedorId = f.RecebedorId,
        pagadorId = f.PagadorId,
        formaPagamentoId = f.FormaPagamentoCartaoId,
        rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor } }
    };

    // ── Senha do PDF ─────────────────────────────────────────────────────────

    [Fact]
    public async Task PdfProtegido_PedeASenhaComCodigoProprio_ERetomaComASenhaCerta()
    {
        var leitor = new LeitorFalso { Senha = "segredo" };
        var (factory, client, _) = await SubirAsync(ComLeitor(leitor));
        await using var _f = factory;
        using var _c = client;

        var semSenha = await ImportacaoFaturaTestes.ImportarAsync(factory, client, Pdf("protegido"), "fatura.pdf");
        semSenha.Status.Should().Be(StatusImportacaoFaturaApi.AguardandoSenha);
        semSenha.Erro!.Codigo.Should().Be(CodigoErroImportacaoFatura.SenhaObrigatoria);
        semSenha.ConciliacaoId.Should().BeNull();

        (await client.PostAsJsonAsync($"{ImportacaoFaturaTestes.Rota}/{semSenha.Id}/retomar", new { })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.PostAsJsonAsync($"{ImportacaoFaturaTestes.Rota}/{semSenha.Id}/retomar", new { senha = new string('x', 129) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await client.PostAsJsonAsync($"{ImportacaoFaturaTestes.Rota}/{semSenha.Id}/retomar", new { senha = "errada" }))
            .StatusCode.Should().Be(HttpStatusCode.Accepted);
        await ImportacaoFaturaTestes.ProcessarFilaAsync(factory);
        var senhaErrada = await ImportacaoFaturaTestes.ObterAsync(client, semSenha.Id);
        senhaErrada.Status.Should().Be(StatusImportacaoFaturaApi.AguardandoSenha);
        senhaErrada.Erro!.Codigo.Should().Be(CodigoErroImportacaoFatura.SenhaInvalida);

        (await client.PostAsJsonAsync($"{ImportacaoFaturaTestes.Rota}/{semSenha.Id}/retomar", new { senha = "segredo" }))
            .StatusCode.Should().Be(HttpStatusCode.Accepted);
        await ImportacaoFaturaTestes.ProcessarFilaAsync(factory);
        var aberta = await ImportacaoFaturaTestes.ObterAsync(client, semSenha.Id);
        aberta.Status.Should().Be(StatusImportacaoFaturaApi.Concluida, aberta.Erro?.Mensagem);
        aberta.Erro.Should().BeNull();
        aberta.VencimentoDetectado.Should().Be(new DateOnly(2026, 4, 20));
        aberta.VencimentoInferido.Should().BeFalse("o PDF traz o vencimento");

        // A senha nunca é gravada: não aparece no registro do envio.
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var registro = await db.ImportacoesFatura.AsNoTracking().SingleAsync(x => x.Id == semSenha.Id);
        (registro.ResultadoJson + registro.ErroMensagem + registro.NomeArquivo).Should().NotContain("segredo");
    }

    [Fact]
    public async Task PdfProtegido_ComSenhaNoEnvio_AbreDireto()
    {
        var leitor = new LeitorFalso { Senha = "segredo" };
        var (factory, client, _) = await SubirAsync(ComLeitor(leitor));
        await using var _f = factory;
        using var _c = client;

        var importacao = await ImportacaoFaturaTestes.ImportarAsync(factory, client, Pdf("protegido"), "fatura.pdf", senha: "segredo");

        importacao.Status.Should().Be(StatusImportacaoFaturaApi.Concluida, importacao.Erro?.Mensagem);
        leitor.Chamadas.Should().Be(1);
    }

    // ── Leitura parcial ──────────────────────────────────────────────────────

    [Fact]
    public async Task LeituraParcial_EntregaOsItensLidosComADiferenca_ESoConfirmaComAceiteExplicito()
    {
        var leitor = new LeitorFalso { DiferencaLeitura = 30m };
        var (factory, client, f) = await SubirAsync(ComLeitor(leitor));
        await using var _f = factory;
        using var _c = client;

        var importacao = await ImportacaoFaturaTestes.ImportarAsync(factory, client, Pdf("parcial"), "fatura.pdf");

        importacao.Status.Should().Be(StatusImportacaoFaturaApi.Concluida, importacao.Erro?.Mensagem);
        importacao.LeituraParcial.Should().BeTrue();
        importacao.DiferencaLeitura.Should().Be(30m);
        importacao.TotalItens.Should().Be(2);
        var rota = $"/api/v1/faturas/{importacao.FaturaId}/conciliacoes/{importacao.ConciliacaoId}";
        var revisao = (await client.GetFromJsonAsync<ConciliacaoFaturaResponse>(rota))!;
        revisao.LeituraParcial.Should().BeTrue();
        revisao.DiferencaLeitura.Should().Be(30m);
        revisao.LeituraParcialAceita.Should().BeFalse();
        revisao.TotalDocumento.Should().Be(180m);
        var (a, b) = (revisao.Itens[0], revisao.Itens[1]);

        // Sem o aceite nada é criado nem vinculado — nem pelo lote, nem pelo endpoint de um item.
        var semAceite = await client.PostAsJsonAsync($"{rota}/itens/lote", new { itens = new object[] { new { itemId = a.Id, acao = "criar", criar = Criar(f, "Loja", a.Valor) } } });
        var bloqueado = (await semAceite.Content.ReadFromJsonAsync<ProcessarLoteFaturaResponse>())!.Resultados.Single();
        bloqueado.Ok.Should().BeFalse();
        bloqueado.Erro.Should().Contain("parcial");
        var umItem = await client.PostAsJsonAsync($"{rota}/itens/{a.Id}/criar", Criar(f, "Loja", a.Valor));
        umItem.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await umItem.Content.ReadAsStringAsync());
        using (var scope = factory.Services.CreateWorkspaceScope())
            (await scope.ServiceProvider.GetRequiredService<IAppDbContext>().ContasPagar.CountAsync()).Should().Be(0);

        // Aceite no próprio lote: fica gravado na revisão.
        var comAceite = await client.PostAsJsonAsync($"{rota}/itens/lote", new
        {
            aceitarLeituraParcial = true,
            itens = new object[] { new { itemId = a.Id, acao = "criar", criar = Criar(f, "Loja", a.Valor) } }
        });
        var aceito = (await comAceite.Content.ReadFromJsonAsync<ProcessarLoteFaturaResponse>())!;
        aceito.Resultados.Single().Ok.Should().BeTrue(aceito.Resultados.Single().Erro);
        aceito.Sessao.LeituraParcialAceita.Should().BeTrue();

        // Depois do aceite, o endpoint de um item também funciona.
        (await client.PostAsJsonAsync($"{rota}/itens/{b.Id}/criar", Criar(f, "Posto", b.Valor))).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task LeituraParcial_AceitePeloEndpointProprio_LiberaAConfirmacao()
    {
        var leitor = new LeitorFalso { DiferencaLeitura = -12.5m };
        var (factory, client, f) = await SubirAsync(ComLeitor(leitor));
        await using var _f = factory;
        using var _c = client;
        var importacao = await ImportacaoFaturaTestes.ImportarAsync(factory, client, Pdf("parcial"), "fatura.pdf");
        var rota = $"/api/v1/faturas/{importacao.FaturaId}/conciliacoes/{importacao.ConciliacaoId}";
        importacao.DiferencaLeitura.Should().Be(-12.5m);

        (await client.PostAsync($"{rota}/aceitar-leitura-parcial", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await client.PostAsync($"/api/v1/faturas/{importacao.FaturaId}/conciliacoes/{Guid.NewGuid()}/aceitar-leitura-parcial", null))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        var revisao = (await client.GetFromJsonAsync<ConciliacaoFaturaResponse>(rota))!;
        revisao.LeituraParcialAceita.Should().BeTrue();
        (await client.PostAsJsonAsync($"{rota}/itens/{revisao.Itens[0].Id}/criar", Criar(f, "Loja", revisao.Itens[0].Valor)))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // ── Vencimento do arquivo x fatura escolhida ─────────────────────────────

    [Fact]
    public async Task PdfComVencimentoDeOutraCompetencia_NaFaturaEscolhida_FalhaSemCriarRevisao()
    {
        var leitor = new LeitorFalso();
        var (factory, client, f) = await SubirAsync(ComLeitor(leitor));
        await using var _f = factory;
        using var _c = client;
        // A fatura de abril nasce do primeiro envio; o segundo PDF (maio) é enviado para ela por engano.
        var abril = await ImportacaoFaturaTestes.ImportarAsync(factory, client, Pdf("abril"), "abril.pdf");
        leitor.Vencimento = new DateOnly(2026, 5, 20);

        var maioNaDeAbril = await ImportacaoFaturaTestes.ImportarAsync(factory, client, Pdf("maio"), "maio.pdf", faturaId: abril.FaturaId);

        maioNaDeAbril.Status.Should().Be(StatusImportacaoFaturaApi.Falhou);
        maioNaDeAbril.Erro!.Codigo.Should().Be(CodigoErroImportacaoFatura.ArquivoInvalido);
        maioNaDeAbril.Erro.Mensagem.Should().Contain("20/05/2026").And.Contain("não corresponde");
        leitor.VencimentoRecebido.Should().Be(new DateOnly(2026, 4, 20), "o leitor recebe o vencimento da fatura escolhida");

        // Sem escolher fatura, o mesmo PDF cria a de maio.
        var maio = await ImportacaoFaturaTestes.ImportarAsync(factory, client, Pdf("maio"), "maio.pdf");
        maio.Status.Should().Be(StatusImportacaoFaturaApi.Concluida, maio.Erro?.Mensagem);
        maio.FaturaId.Should().NotBe(abril.FaturaId!.Value);
        maio.FaturaCriada.Should().BeTrue();
        _ = f;
    }

    // ── Limite de envios simultâneos ─────────────────────────────────────────

    [PostgresFact]
    public async Task VariosEnvios_SaoProcessadosNoMaximoDoisPorVez()
    {
        var leitor = new LeitorFalso { Atraso = TimeSpan.FromMilliseconds(250) };
        var (factory, client, _) = await SubirAsync(ComLeitor(leitor));
        await using var _f = factory;
        using var _c = client;
        var enviados = new List<Guid>();
        for (var i = 0; i < 6; i++)
            enviados.Add((await ImportacaoFaturaTestes.EnviarAsync(client, Pdf($"arquivo-{i}"), $"fatura-{i}.pdf")).Id);

        (await ImportacaoFaturaTestes.ProcessarFilaAsync(factory)).Should().Be(6);

        leitor.PicoSimultaneo.Should().Be(2, "o executor limita a dois envios ao mesmo tempo");
        // Dois envios do mesmo cartão podem disputar a criação da mesma fatura: quem perde volta para a fila
        // e é concluído na varredura seguinte, sem intervenção do usuário.
        for (var i = 0; i < 3 && await ImportacaoFaturaTestes.ProcessarFilaAsync(factory) > 0; i++) { }
        factory.Services.GetRequiredService<ImportacaoFaturaExecutor>().PicoEmExecucao.Should().Be(2);
        foreach (var id in enviados)
            (await ImportacaoFaturaTestes.ObterAsync(client, id)).Status.Should().Be(StatusImportacaoFaturaApi.Concluida);
    }

    // ── Falha inesperada: nova tentativa e estado final ──────────────────────

    [Fact]
    public async Task FalhaInesperadaNaLeitura_TentaDeNovo_EDepoisDeTresVezesFalhaComMensagemGenerica()
    {
        var leitor = new LeitorFalso { Falhar = true };
        var (factory, client, _) = await SubirAsync(ComLeitor(leitor));
        await using var _f = factory;
        using var _c = client;

        var enviado = await ImportacaoFaturaTestes.EnviarAsync(client, Pdf("quebrado"), "fatura.pdf");
        // Cada varredura assume o envio uma vez; ele volta para a fila até esgotar as tentativas.
        await ImportacaoFaturaTestes.ProcessarFilaAsync(factory);
        (await ImportacaoFaturaTestes.ObterAsync(client, enviado.Id)).Status.Should().Be(StatusImportacaoFaturaApi.Processando);
        await ImportacaoFaturaTestes.ProcessarFilaAsync(factory);
        await ImportacaoFaturaTestes.ProcessarFilaAsync(factory);

        var importacao = await ImportacaoFaturaTestes.ObterAsync(client, enviado.Id);
        importacao.Status.Should().Be(StatusImportacaoFaturaApi.Falhou);
        importacao.Erro!.Codigo.Should().Be(CodigoErroImportacaoFatura.ErroInterno);
        importacao.Erro.Mensagem.Should().NotContain("explodiu", "o detalhe técnico fica só no log");
        leitor.Chamadas.Should().Be(3);
    }

    // ── Sugestões automáticas ────────────────────────────────────────────────

    private static Action<IServiceCollection> ComLlm(LlmFalso llm, TimeSpan? limite = null) => services =>
    {
        services.RemoveAll<ILlmClient>();
        services.AddSingleton<ILlmClient>(llm);
        if (limite.HasValue) services.Configure<ConciliacaoSugestaoOptions>(o => o.LimiteNoEnvio = limite.Value);
    };

    [Fact]
    public async Task Sugestao_DoModelo_FicaEmCampoProprioDoItem_ENaoNoRascunho()
    {
        var llm = new LlmFalso();
        var (factory, client, f) = await SubirAsync(ComLlm(llm));
        await using var _f = factory;
        using var _c = client;
        llm.ContaGerencialId = f.ContaGerencialDespesaId;

        var revisao = await ImportacaoFaturaTestes.AbrirRevisaoAsync(factory, client,
            Encoding.UTF8.GetBytes("data,descricao,valor\n2026-04-05,UBR*TRIP 8821,\"35,90\""), "fatura.csv");

        llm.Chamadas.Should().Be(1);
        var item = revisao.Itens.Single();
        item.Rascunho.Should().BeNull("o rascunho é só do usuário (R2-IMP-01)");
        item.Sugestao.Should().NotBeNull();
        item.Sugestao!.Origem.Should().Be(OrigemSugestaoFatura.Ia);
        item.Sugestao.Descricao.Should().Be("Corrida de aplicativo");
        item.Sugestao.ContaGerencialId.Should().Be(f.ContaGerencialDespesaId);
        item.Sugestao.Confianca.Should().Be(0.9);
        // O plano vai com código e tipo; contas de receita também, identificadas, para o modelo distinguir.
        llm.UltimoPrompt.Should().Contain($"\"DESP Despesa Operacional\" (tipo:Despesa; id:{f.ContaGerencialDespesaId})")
            .And.Contain($"(tipo:Receita; id:{f.ContaGerencialReceitaId})");

        // Pedido explícito ("Sugerir com IA") também grava e devolve as sugestões.
        var explicito = await client.PostAsync($"/api/v1/faturas/{revisao.FaturaId}/conciliacoes/{revisao.Id}/sugerir", null);
        explicito.StatusCode.Should().Be(HttpStatusCode.OK, await explicito.Content.ReadAsStringAsync());
        (await explicito.Content.ReadFromJsonAsync<SugestoesConciliacaoResponse>())!.Sugestoes.Should().ContainSingle();
    }

    [Fact]
    public async Task Sugestao_ChamaOModeloMesmoComHistorico_EIncluiMemoriaNoPrompt()
    {
        var llm = new LlmFalso();
        var (factory, client, f) = await SubirAsync(ComLlm(llm));
        await using var _f = factory;
        using var _c = client;
        llm.ContaGerencialId = f.ContaGerencialDespesaId;
        await client.CriarCompraCartaoAsync(f, new DateOnly(2026, 2, 5), new DateOnly(2026, 2, 20), 30m, "ACADEMIA FORMA", pagadorId: f.PagadorId);

        var revisao = await ImportacaoFaturaTestes.AbrirRevisaoAsync(factory, client,
            Encoding.UTF8.GetBytes("data,descricao,valor\n2026-04-05,ACADEMIA FORMA,\"30,00\""), "fatura.csv");

        // Sem economizar chamada: mesmo com histórico, a LLM decide vendo a memória no prompt.
        llm.Chamadas.Should().Be(1);
        revisao.Itens.Single().Preferencias!.Origem.Should().Be(OrigemSugestaoFatura.Historico);
        revisao.Itens.Single().Sugestao.Should().NotBeNull();
        revisao.Itens.Single().Sugestao!.Origem.Should().Be(OrigemSugestaoFatura.Ia);
        llm.UltimoPrompt.Should().Contain("memoria: origem:historico");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Sugestao_LentaOuComFalha_NaoImpedeAAberturaDaRevisao(bool lenta)
    {
        var llm = new LlmFalso { Atraso = lenta ? TimeSpan.FromSeconds(30) : null, Falhar = !lenta };
        var (factory, client, _) = await SubirAsync(ComLlm(llm, TimeSpan.FromMilliseconds(200)));
        await using var _f = factory;
        using var _c = client;
        var inicio = DateTime.UtcNow;

        var revisao = await ImportacaoFaturaTestes.AbrirRevisaoAsync(factory, client,
            Encoding.UTF8.GetBytes("data,descricao,valor\n2026-04-05,LOJA DESCONHECIDA,\"35,90\""), "fatura.csv");

        (DateTime.UtcNow - inicio).Should().BeLessThan(TimeSpan.FromSeconds(15), "o tempo de sugestão no envio é limitado");
        llm.Chamadas.Should().Be(1);
        revisao.Itens.Single().Sugestao.Should().BeNull();
        revisao.Itens.Single().Status.Should().Be("Pendente");
    }

    [Fact]
    public async Task Csv_EmLatin1_EhDecodificado()
    {
        var (factory, client, _) = await SubirAsync(_ => { });
        await using var _f = factory;
        using var _c = client;
        var latin1 = Encoding.Latin1.GetBytes("Data;Descrição;Valor\n05/04/2026;PÃO DE AÇÚCAR;\"35,90\"");

        var revisao = await ImportacaoFaturaTestes.AbrirRevisaoAsync(factory, client, latin1, "fatura.csv");

        revisao.Itens.Single().DescricaoOriginal.Should().Be("PÃO DE AÇÚCAR");
    }

    // ── Fakes ────────────────────────────────────────────────────────────────

    private sealed class LeitorFalso : IPdfFaturaReader
    {
        private int _simultaneos;
        private int _pico;
        private int _chamadas;

        public string? Senha { get; init; }
        public decimal? DiferencaLeitura { get; init; }
        public TimeSpan? Atraso { get; init; }
        public bool Falhar { get; init; }
        public DateOnly Vencimento { get; set; } = new(2026, 4, 20);
        public DateOnly? VencimentoRecebido { get; private set; }
        public int Chamadas => _chamadas;
        public int PicoSimultaneo => _pico;

        public async Task<CsvFaturaParser.ParseResult> ParseAsync(Stream stream, CancellationToken cancellationToken, DateOnly? vencimentoSelecionado = null, string? senha = null)
        {
            Interlocked.Increment(ref _chamadas);
            VencimentoRecebido = vencimentoSelecionado;
            var atual = Interlocked.Increment(ref _simultaneos);
            int pico;
            while (atual > (pico = Volatile.Read(ref _pico))) Interlocked.CompareExchange(ref _pico, atual, pico);
            try
            {
                if (Atraso.HasValue) await Task.Delay(Atraso.Value, cancellationToken);
                if (Falhar) throw new IOException("o leitor explodiu");
                if (Senha is not null && senha != Senha) return new([], "PDF protegido.", ProtegidoPorSenha: true);

                using var leitura = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var marcador = (await leitura.ReadToEndAsync(cancellationToken)).Split('\n').Last();
                // Um lançamento diferente por arquivo, para cada envio abrir a própria revisão.
                var valor = 100m + Math.Abs(marcador.GetHashCode() % 50);
                CsvFaturaItem[] itens = [new(Vencimento.AddDays(-15), "LOJA " + marcador, valor, Vencimento), new(Vencimento.AddDays(-14), "POSTO", 50m, Vencimento)];
                return DiferencaLeitura.HasValue
                    ? new(itens, "Leitura parcial.", 180m, LeituraParcial: true, DiferencaTotal: DiferencaLeitura)
                    : new(itens, null, itens.Sum(x => x.Valor));
            }
            finally
            {
                Interlocked.Decrement(ref _simultaneos);
            }
        }
    }

    private sealed class LlmFalso : ILlmClient
    {
        private int _chamadas;

        public Guid ContaGerencialId { get; set; }
        public TimeSpan? Atraso { get; init; }
        public bool Falhar { get; init; }
        public int Chamadas => _chamadas;
        public string? UltimoPrompt { get; private set; }

        public async Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _chamadas);
            UltimoPrompt = request.SystemPrompt + "\n" + string.Join("\n", request.Messages.Select(m => m.Content));
            if (Atraso.HasValue) await Task.Delay(Atraso.Value, cancellationToken);
            if (Falhar) throw new InvalidOperationException("modelo indisponível");

            var ids = Regex.Matches(request.Messages[0].Content, "itemId:([0-9a-fA-F-]{36})").Select(m => m.Groups[1].Value);
            var sugestoes = string.Join(",", ids.Select(id =>
                $$"""{"itemId":"{{id}}","descricao":"Corrida de aplicativo","recebedorId":null,"pagadorId":null,"contaGerencialId":"{{ContaGerencialId}}","confianca":0.9}"""));
            return new LlmCompletion($$"""{"sugestoes":[{{sugestoes}}]}""", [], new LlmUsage(10, 10), "end_turn");
        }
    }
}
