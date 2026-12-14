using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Application.Financeiro.Importacao;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// Fluxo único de importação de fatura (rodada 2): envio → detecção de cartão e fatura em segundo
/// plano → revisão → confirmação em lote. Nos testes a fila é processada chamando o executor.
/// </summary>
public sealed class ImportacaoFaturaFluxoUnicoTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private static byte[] Csv(params string[] linhas) =>
        Encoding.UTF8.GetBytes("data,descricao,valor\n" + string.Join('\n', linhas));

    private async Task<(HttpClient Client, FinancialFixtureSeed.FixtureIds Fixture)> PrepararAsync()
    {
        await factory.ResetDatabaseAsync();
        var client = factory.CreateClient();
        return (client, await FinancialFixtureSeed.CreateAsync(client));
    }

    private static async Task<Guid> CriarSegundoCartaoAsync(HttpClient client, FinancialFixtureSeed.FixtureIds f, string final = "9999")
    {
        var response = await client.PostAsJsonAsync("/api/v1/cartoes", new
        {
            nome = "Cartao Reserva",
            bandeira = "Mastercard",
            numeroFinal = final,
            diaFechamentoFatura = 10,
            diaVencimentoFatura = 20,
            contaBancariaPagamentoPadraoId = f.ContaBancariaId,
            limiteCredito = 1000m,
            ativo = true
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
    }

    private static object Criar(FinancialFixtureSeed.FixtureIds f, string descricao, decimal valor, bool aprender = true) => new
    {
        descricao,
        recebedorId = f.RecebedorId,
        pagadorId = f.PagadorId,
        formaPagamentoId = f.FormaPagamentoCartaoId,
        rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor } },
        aprender
    };

    private static string RotaRevisao(ConciliacaoFaturaResponse revisao) => $"/api/v1/faturas/{revisao.FaturaId}/conciliacoes/{revisao.Id}";

    private static async Task<ProcessarLoteFaturaResponse> LoteAsync(HttpClient client, ConciliacaoFaturaResponse revisao, object corpo)
    {
        var response = await client.PostAsJsonAsync($"{RotaRevisao(revisao)}/itens/lote", corpo);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ProcessarLoteFaturaResponse>())!;
    }

    private async Task<int> ArquivosGuardadosAsync()
    {
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        return await db.ImportacoesFatura.CountAsync(x => x.ChaveArquivo != null);
    }

    // ── Envio e detecção ─────────────────────────────────────────────────────

    [Fact]
    public async Task Csv_SemCartaoNemFatura_Responde202EProcessaEmSegundoPlano_CriandoFaturaERevisao()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;

        var enviado = await ImportacaoFaturaTestes.EnviarAsync(client,
            Csv("2026-04-05,PADARIA CENTRAL,\"35,90\"", "2026-04-06,MAGAZINE 03/10,\"120,00\"", "2026-04-07,ESTORNO LOJA,\"-20,00\""), "fatura.csv");

        enviado.Status.Should().Be(StatusImportacaoFaturaApi.Processando);
        enviado.Etapa.Should().Be(ImportacaoFatura.Etapas.Fila);
        enviado.ConciliacaoId.Should().BeNull("a revisão só existe depois da detecção, em segundo plano");
        (await ArquivosGuardadosAsync()).Should().Be(1, "o arquivo fica guardado até o processamento");

        (await ImportacaoFaturaTestes.ProcessarFilaAsync(factory)).Should().Be(1);
        var importacao = await ImportacaoFaturaTestes.ObterAsync(client, enviado.Id);

        importacao.Status.Should().Be(StatusImportacaoFaturaApi.Concluida, importacao.Erro?.Mensagem);
        importacao.Etapa.Should().Be(ImportacaoFatura.Etapas.Concluida);
        importacao.CartaoDetectado!.Id.Should().Be(f.CartaoId);
        importacao.CriterioCartao.Should().Be(CriterioDeteccaoCartao.UnicoCartaoAtivo);
        importacao.VencimentoDetectado.Should().Be(new DateOnly(2026, 4, 20));
        importacao.VencimentoInferido.Should().BeTrue();
        importacao.FaturaCriada.Should().BeTrue();
        importacao.SessaoReutilizada.Should().BeFalse();
        importacao.TotalItens.Should().Be(3);
        importacao.LeituraParcial.Should().BeFalse();
        importacao.Erro.Should().BeNull();
        (await ArquivosGuardadosAsync()).Should().Be(0, "o arquivo é apagado quando o envio termina");

        var revisao = (await client.GetFromJsonAsync<ConciliacaoFaturaResponse>(
            $"/api/v1/faturas/{importacao.FaturaId}/conciliacoes/{importacao.ConciliacaoId}"))!;
        revisao.CartaoId.Should().Be(f.CartaoId);
        revisao.Itens.Should().HaveCount(3);
        var parcelado = revisao.Itens.Single(x => x.QuantidadeParcelas == 10);
        (parcelado.NumeroParcela, parcelado.DescricaoOriginal).Should().Be((3, "MAGAZINE"));
        revisao.Itens.Should().ContainSingle(x => x.Valor == -20m, "estorno entra como item negativo");

        // A fatura nasceu sem compras: a listagem (que sincroniza as faturas) não pode apagá-la.
        (await client.GetAsync("/api/v1/faturas?pageSize=50")).EnsureSuccessStatusCode();
        (await client.GetAsync($"/api/v1/faturas/{importacao.FaturaId}")).StatusCode.Should().Be(HttpStatusCode.OK);

        // Um clique: tudo confirmado numa chamada.
        var lote = await LoteAsync(client, revisao, new
        {
            itens = revisao.Itens.Select(x => x.Valor < 0
                ? (object)new { itemId = x.Id, acao = "ignorar" }
                : new { itemId = x.Id, acao = "criar", criar = Criar(f, x.DescricaoOriginal, x.Valor) }).ToArray()
        });
        lote.Resultados.Should().OnlyContain(x => x.Ok);
        lote.Sessao.Itens.Should().OnlyContain(x => x.Status != "Pendente");

        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var contas = await db.ContasPagar.Where(x => x.CartaoId == f.CartaoId).ToListAsync();
        contas.Should().HaveCount(1 + 8, "a compra à vista e as parcelas 3 a 10 da parcelada");
        contas.Where(x => x.FaturaCartaoId == importacao.FaturaId).Should().HaveCount(2);
        contas.Should().OnlyContain(x => x.PagadorId == f.PagadorId);
    }

    [Fact]
    public async Task Ofx_ComVariosCartoes_DetectaPeloFinalDoCartao()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;
        await CriarSegundoCartaoAsync(client, f);
        var ofx = Encoding.UTF8.GetBytes(
            "<OFX><CCACCTFROM><ACCTID>XXXXXXXXXXXX4242</CCACCTFROM><BANKTRANLIST>"
            + "<STMTTRN><TRNTYPE>DEBIT<DTPOSTED>20260405<TRNAMT>-89.90<MEMO>FARMACIA</STMTTRN>"
            + "<STMTTRN><TRNTYPE>CREDIT<DTPOSTED>20260406<TRNAMT>15.00<MEMO>ESTORNO FARMACIA</STMTTRN>"
            + "<STMTTRN><TRNTYPE>PAYMENT<DTPOSTED>20260407<TRNAMT>500.00<MEMO>PAGAMENTO RECEBIDO</STMTTRN>"
            + "</BANKTRANLIST></OFX>");

        var importacao = await ImportacaoFaturaTestes.ImportarAsync(factory, client, ofx, "fatura.ofx");

        importacao.Status.Should().Be(StatusImportacaoFaturaApi.Concluida, importacao.Erro?.Mensagem);
        importacao.CartaoDetectado!.Id.Should().Be(f.CartaoId);
        importacao.CriterioCartao.Should().Be(CriterioDeteccaoCartao.FinalDoCartao);
        importacao.TotalItens.Should().Be(2, "o pagamento da fatura anterior não é item");
    }

    [Fact]
    public async Task VariosCartoesSemFinalNoArquivo_FicaAguardandoCartao_SemCriarNada_ERetomaComOCartaoEscolhido()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;
        var reserva = await CriarSegundoCartaoAsync(client, f);

        var importacao = await ImportacaoFaturaTestes.ImportarAsync(factory, client, Csv("2026-04-05,LOJA,\"50,00\""), "fatura.csv");

        importacao.Status.Should().Be(StatusImportacaoFaturaApi.AguardandoCartao);
        importacao.ConciliacaoId.Should().BeNull();
        importacao.FaturaId.Should().BeNull();
        importacao.CartaoDetectado.Should().BeNull();
        importacao.Ambiguidade!.Motivo.Should().Be(MotivoAmbiguidadeImportacao.CartaoNaoIdentificado);
        importacao.Ambiguidade.Cartoes.Select(x => x.Id).Should().BeEquivalentTo([f.CartaoId, reserva]);
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.Conciliacoes.CountAsync()).Should().Be(0);
            (await db.FaturasCartao.CountAsync()).Should().Be(0);
        }
        (await ArquivosGuardadosAsync()).Should().Be(1, "o arquivo continua guardado para a retomada");

        var semCartao = await client.PostAsJsonAsync($"{ImportacaoFaturaTestes.Rota}/{importacao.Id}/retomar", new { });
        semCartao.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var cartaoInexistente = await client.PostAsJsonAsync($"{ImportacaoFaturaTestes.Rota}/{importacao.Id}/retomar", new { cartaoId = Guid.NewGuid() });
        cartaoInexistente.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var retomada = await client.PostAsJsonAsync($"{ImportacaoFaturaTestes.Rota}/{importacao.Id}/retomar", new { cartaoId = reserva });
        retomada.StatusCode.Should().Be(HttpStatusCode.Accepted, await retomada.Content.ReadAsStringAsync());
        (await retomada.Content.ReadFromJsonAsync<ImportacaoFaturaResponse>())!.Status.Should().Be(StatusImportacaoFaturaApi.Processando);
        await ImportacaoFaturaTestes.ProcessarFilaAsync(factory);

        var final = await ImportacaoFaturaTestes.ObterAsync(client, importacao.Id);
        final.Status.Should().Be(StatusImportacaoFaturaApi.Concluida, final.Erro?.Mensagem);
        final.CartaoDetectado!.Id.Should().Be(reserva);
        final.CriterioCartao.Should().Be(CriterioDeteccaoCartao.Informado);
        final.Ambiguidade.Should().BeNull();

        // Já concluída: não há o que retomar.
        var deNovo = await client.PostAsJsonAsync($"{ImportacaoFaturaTestes.Rota}/{importacao.Id}/retomar", new { cartaoId = reserva });
        deNovo.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task DoisCartoesComOMesmoFinal_ListaSoOsQueCorrespondem()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;
        var gemeo = await CriarSegundoCartaoAsync(client, f, "4242");
        var ofx = Encoding.UTF8.GetBytes("<OFX><CCACCTFROM><ACCTID>XXXXXXXXXXXX4242</CCACCTFROM>"
            + "<STMTTRN><TRNTYPE>DEBIT<DTPOSTED>20260405<TRNAMT>-10.00<MEMO>LOJA</STMTTRN></OFX>");

        var importacao = await ImportacaoFaturaTestes.ImportarAsync(factory, client, ofx, "fatura.ofx");

        importacao.Status.Should().Be(StatusImportacaoFaturaApi.AguardandoCartao);
        importacao.Ambiguidade!.Motivo.Should().Be(MotivoAmbiguidadeImportacao.VariosCartoesCorrespondem);
        importacao.Ambiguidade.FinaisNoArquivo.Should().Equal("4242");
        importacao.Ambiguidade.Cartoes.Select(x => x.Id).Should().BeEquivalentTo([f.CartaoId, gemeo]);
    }

    [Fact]
    public async Task MesmosItensComBytesDiferentes_ReaproveitaARevisao()
    {
        var (client, _) = await PrepararAsync();
        using var __ = client;

        var primeira = await ImportacaoFaturaTestes.ImportarAsync(factory, client, Csv("2026-04-05,LOJA,\"50,00\"", "2026-04-06,POSTO,\"90,00\""), "abril.csv");
        // O mesmo extrato baixado de novo: outra ordem de colunas vazias e quebras de linha, mesmos lançamentos.
        var segunda = await ImportacaoFaturaTestes.ImportarAsync(factory, client,
            Encoding.UTF8.GetBytes("data,descricao,valor\r\n2026-04-05,LOJA,\"50,00\"\r\n2026-04-06,POSTO,\"90,00\"\r\n\r\n"), "abril (1).csv");
        // E o mesmo arquivo, byte a byte: nem chega a ser lido de novo.
        var terceira = await ImportacaoFaturaTestes.ImportarAsync(factory, client, Csv("2026-04-05,LOJA,\"50,00\"", "2026-04-06,POSTO,\"90,00\""), "abril.csv");

        segunda.Status.Should().Be(StatusImportacaoFaturaApi.Concluida, segunda.Erro?.Mensagem);
        segunda.ConciliacaoId.Should().Be(primeira.ConciliacaoId);
        segunda.SessaoReutilizada.Should().BeTrue();
        segunda.FaturaCriada.Should().BeFalse();
        terceira.ConciliacaoId.Should().Be(primeira.ConciliacaoId);
        terceira.SessaoReutilizada.Should().BeTrue();
        terceira.TotalItens.Should().Be(2);
        using var scope = factory.Services.CreateWorkspaceScope();
        (await scope.ServiceProvider.GetRequiredService<IAppDbContext>().Conciliacoes.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task ReenvioEnquantoOPrimeiroEstaNaFila_DevolveOMesmoEnvio()
    {
        var (client, _) = await PrepararAsync();
        using var __ = client;
        var arquivo = Csv("2026-04-05,LOJA,\"50,00\"");

        var primeiro = await ImportacaoFaturaTestes.EnviarAsync(client, arquivo, "fatura.csv");
        var segundo = await ImportacaoFaturaTestes.EnviarAsync(client, arquivo, "fatura.csv");

        segundo.Id.Should().Be(primeiro.Id);
        (await ImportacaoFaturaTestes.ProcessarFilaAsync(factory)).Should().Be(1);
    }

    [Theory]
    [InlineData("fatura.xlsx", "data,descricao,valor\n2026-04-05,LOJA,10", "PDF, CSV ou OFX")]
    [InlineData("fatura.csv", "", "vazio")]
    [InlineData("fatura.pdf", "isto nao e um pdf", "não é um PDF")]
    public async Task Envio_ComArquivoInvalido_Retorna400SemEnfileirar(string nome, string conteudo, string mensagem)
    {
        var (client, _) = await PrepararAsync();
        using var __ = client;

        using var form = ImportacaoFaturaTestes.Formulario(Encoding.UTF8.GetBytes(conteudo), nome);
        var response = await client.PostAsync(ImportacaoFaturaTestes.Rota, form);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain(mensagem);
        (await ImportacaoFaturaTestes.ProcessarFilaAsync(factory)).Should().Be(0);
    }

    [Fact]
    public async Task Envio_CsvAcimaDe5Mb_Retorna400()
    {
        var (client, _) = await PrepararAsync();
        using var __ = client;

        using var form = ImportacaoFaturaTestes.Formulario(new byte[5 * 1024 * 1024 + 10], "fatura.csv");
        var response = await client.PostAsync(ImportacaoFaturaTestes.Rota, form);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("5 MB");
    }

    [Fact]
    public async Task Envio_ComCartaoOuFaturaInexistente_Retorna404()
    {
        var (client, _) = await PrepararAsync();
        using var __ = client;

        using var comCartao = ImportacaoFaturaTestes.Formulario(Csv("2026-04-05,LOJA,\"50,00\""), "fatura.csv", cartaoId: Guid.NewGuid());
        (await client.PostAsync(ImportacaoFaturaTestes.Rota, comCartao)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var comFatura = ImportacaoFaturaTestes.Formulario(Csv("2026-04-05,LOJA,\"50,00\""), "fatura.csv", faturaId: Guid.NewGuid());
        (await client.PostAsync(ImportacaoFaturaTestes.Rota, comFatura)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"{ImportacaoFaturaTestes.Rota}/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PostAsJsonAsync($"{ImportacaoFaturaTestes.Rota}/{Guid.NewGuid()}/retomar", new { })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ArquivoSemLancamentos_FalhaComMensagemParaOUsuario()
    {
        var (client, _) = await PrepararAsync();
        using var __ = client;

        var importacao = await ImportacaoFaturaTestes.ImportarAsync(factory, client,
            Encoding.UTF8.GetBytes("data,descricao,valor\nsem-data,LOJA,abc\nsem-data,POSTO,xyz"), "fatura.csv");

        importacao.Status.Should().Be(StatusImportacaoFaturaApi.Falhou);
        importacao.Erro!.Codigo.Should().Be(CodigoErroImportacaoFatura.ArquivoInvalido);
        importacao.Erro.Mensagem.Should().NotBeNullOrWhiteSpace();
        importacao.ConciliacaoId.Should().BeNull();
        (await ArquivosGuardadosAsync()).Should().Be(0);
    }

    [Fact]
    public async Task FaturaInformada_DeOutroCartaoOuCompetenciaNaoCriaRevisao()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;
        var reserva = await CriarSegundoCartaoAsync(client, f);
        Guid faturaId;
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var fatura = FaturaCartao.Criar(f.CartaoId, "2026-04", new DateOnly(2026, 4, 10), new DateOnly(2026, 4, 20), 0m, null);
            db.FaturasCartao.Add(fatura);
            await db.SaveChangesAsync();
            faturaId = fatura.Id;
        }

        using var outroCartao = ImportacaoFaturaTestes.Formulario(Csv("2026-04-05,LOJA,\"50,00\""), "fatura.csv", faturaId: faturaId, cartaoId: reserva);
        var recusado = await client.PostAsync(ImportacaoFaturaTestes.Rota, outroCartao);
        recusado.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await recusado.Content.ReadAsStringAsync()).Should().Contain("outro cartão");

        // Arquivo sem vencimento: vale a fatura escolhida, mesmo que as datas apontem para outro mês.
        var naEscolhida = await ImportacaoFaturaTestes.ImportarAsync(factory, client, Csv("2026-05-15,LOJA,\"50,00\""), "fatura.csv", faturaId: faturaId);
        naEscolhida.Status.Should().Be(StatusImportacaoFaturaApi.Concluida, naEscolhida.Erro?.Mensagem);
        naEscolhida.FaturaId.Should().Be(faturaId);
        naEscolhida.FaturaCriada.Should().BeFalse();
        naEscolhida.CriterioCartao.Should().Be(CriterioDeteccaoCartao.Informado);
    }

    // ── Processamento em segundo plano: estado durável ───────────────────────

    private async Task<Guid> SemearEnvioAsync(Action<ImportacaoFatura, DateTime> preparar, string conteudo = "2026-04-05,LOJA RETOMADA,\"50,00\"")
    {
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var bytes = Csv(conteudo);
        var importacao = ImportacaoFatura.Criar("fatura.csv", FormatoArquivo.Csv, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), bytes.Length, null, null);
        var chave = await scope.ServiceProvider.GetRequiredService<IArquivoImportacaoFaturaStorage>()
            .SalvarAsync(db.WorkspaceCorrente!.Value, importacao.Id, "fatura.csv", "text/csv", bytes, CancellationToken.None);
        importacao.DefinirArquivo(chave);
        preparar(importacao, scope.ServiceProvider.GetRequiredService<IClock>().UtcNow);
        db.ImportacoesFatura.Add(importacao);
        await db.SaveChangesAsync();
        return importacao.Id;
    }

    [Fact]
    public async Task EnvioInterrompidoPorReinicio_ERetomadoDepoisDoPrazo_EOEmAndamentoNaoEAssumidoDuasVezes()
    {
        var (client, _) = await PrepararAsync();
        using var __ = client;
        // Um envio que estava sendo processado quando o servidor caiu (há 20 min) e outro em andamento agora.
        var interrompido = await SemearEnvioAsync((x, agora) => x.IniciarProcessamento(agora.AddMinutes(-20)));
        var emAndamento = await SemearEnvioAsync((x, agora) => x.IniciarProcessamento(agora), "2026-04-06,OUTRA LOJA,\"10,00\"");

        (await ImportacaoFaturaTestes.ProcessarFilaAsync(factory)).Should().Be(1, "só o envio com o prazo vencido é assumido");

        var retomado = await ImportacaoFaturaTestes.ObterAsync(client, interrompido);
        retomado.Status.Should().Be(StatusImportacaoFaturaApi.Concluida, retomado.Erro?.Mensagem);
        retomado.TotalItens.Should().Be(1);
        (await ImportacaoFaturaTestes.ObterAsync(client, emAndamento)).Status.Should().Be(StatusImportacaoFaturaApi.Processando);
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ImportacoesFatura.SingleAsync(x => x.Id == interrompido)).Tentativas.Should().Be(2);
    }

    [Fact]
    public async Task EnvioQueEsgotouAsTentativas_FalhaEmVezDeFicarPresoEmProcessando()
    {
        var (client, _) = await PrepararAsync();
        using var __ = client;
        var id = await SemearEnvioAsync((x, agora) =>
        {
            for (var i = 0; i < ImportacaoFatura.MaximoTentativas; i++) x.IniciarProcessamento(agora.AddMinutes(-30));
        });

        await ImportacaoFaturaTestes.ProcessarFilaAsync(factory);

        var importacao = await ImportacaoFaturaTestes.ObterAsync(client, id);
        importacao.Status.Should().Be(StatusImportacaoFaturaApi.Falhou);
        importacao.Erro!.Codigo.Should().Be(CodigoErroImportacaoFatura.ErroInterno);
        (await ArquivosGuardadosAsync()).Should().Be(0);
    }

    [Fact]
    public async Task EnvioAguardandoRespostaHaMuitoTempo_Expira()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;
        await CriarSegundoCartaoAsync(client, f);
        var importacao = await ImportacaoFaturaTestes.ImportarAsync(factory, client, Csv("2026-04-05,LOJA,\"50,00\""), "fatura.csv");
        importacao.Status.Should().Be(StatusImportacaoFaturaApi.AguardandoCartao);
        var executor = factory.Services.GetRequiredService<ImportacaoFaturaExecutor>();

        await executor.ExpirarAguardandoAsync(CancellationToken.None);
        (await ImportacaoFaturaTestes.ObterAsync(client, importacao.Id)).Status.Should().Be(StatusImportacaoFaturaApi.AguardandoCartao, "ainda dentro do prazo");

        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            await db.ImportacoesFatura.Where(x => x.Id == importacao.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAtUtc, DateTime.UtcNow.AddDays(-2)));
        }
        await executor.ExpirarAguardandoAsync(CancellationToken.None);

        var expirada = await ImportacaoFaturaTestes.ObterAsync(client, importacao.Id);
        expirada.Status.Should().Be(StatusImportacaoFaturaApi.Falhou);
        expirada.Erro!.Codigo.Should().Be(CodigoErroImportacaoFatura.Expirada);
        (await ArquivosGuardadosAsync()).Should().Be(0);
    }

    // ── Cancelamento e limpeza ───────────────────────────────────────────────

    [Fact]
    public async Task Cancelar_EnvioNaFila_NaoProcessaNemAbreRevisao_ELiberaOArquivo()
    {
        var (client, _) = await PrepararAsync();
        using var __ = client;
        var id = await SemearEnvioAsync((_, _) => { });

        var cancelar = await client.PostAsync($"{ImportacaoFaturaTestes.Rota}/{id}/cancelar", null);

        cancelar.StatusCode.Should().Be(HttpStatusCode.OK, await cancelar.Content.ReadAsStringAsync());
        var cancelada = (await cancelar.Content.ReadFromJsonAsync<ImportacaoFaturaResponse>())!;
        cancelada.Status.Should().Be(StatusImportacaoFaturaApi.Falhou);
        cancelada.Erro!.Codigo.Should().Be(CodigoErroImportacaoFatura.Cancelada);
        (await ArquivosGuardadosAsync()).Should().Be(0);

        (await ImportacaoFaturaTestes.ProcessarFilaAsync(factory)).Should().Be(0, "o envio cancelado saiu da fila");
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.Conciliacoes.CountAsync()).Should().Be(0);
        (await db.FaturasCartao.CountAsync()).Should().Be(0);

        // Repetir o cancelamento devolve o mesmo estado.
        var deNovo = await client.PostAsync($"{ImportacaoFaturaTestes.Rota}/{id}/cancelar", null);
        deNovo.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Cancelar_EnvioEmProcessamento_OTrabalhadorNaoGravaResultadoPorCima()
    {
        var (client, _) = await PrepararAsync();
        using var __ = client;
        // Em processamento agora (o trabalhador já assumiu).
        var id = await SemearEnvioAsync((x, agora) => x.IniciarProcessamento(agora));

        (await client.PostAsync($"{ImportacaoFaturaTestes.Rota}/{id}/cancelar", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        // O trabalhador termina depois do cancelamento e tenta gravar o resultado.
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var servico = scope.ServiceProvider.GetRequiredService<ImportacaoFaturaAppService>();
            var encerrar = typeof(ImportacaoFaturaAppService).GetMethod("EncerrarAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            await (Task)encerrar.Invoke(servico, [id, (Action<ImportacaoFatura>)(x => x.Concluir(Guid.NewGuid(), Guid.NewGuid(), "{}")), CancellationToken.None])!;
        }

        var final = await ImportacaoFaturaTestes.ObterAsync(client, id);
        final.Status.Should().Be(StatusImportacaoFaturaApi.Falhou);
        final.Erro!.Codigo.Should().Be(CodigoErroImportacaoFatura.Cancelada);
    }

    [Fact]
    public async Task Cancelar_EnvioConcluido_Retorna422_EInexistente404()
    {
        var (client, _) = await PrepararAsync();
        using var __ = client;
        var concluida = await ImportacaoFaturaTestes.ImportarAsync(factory, client, Csv("2026-04-05,LOJA,\"50,00\""), "fatura.csv");
        concluida.Status.Should().Be(StatusImportacaoFaturaApi.Concluida, concluida.Erro?.Mensagem);

        (await client.PostAsync($"{ImportacaoFaturaTestes.Rota}/{concluida.Id}/cancelar", null)).StatusCode
            .Should().Be(HttpStatusCode.UnprocessableEntity);
        (await client.PostAsync($"{ImportacaoFaturaTestes.Rota}/{Guid.NewGuid()}/cancelar", null)).StatusCode
            .Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Limpeza_ApagaSoEnviosTerminadosAntigos_EMantemAFaturaEARevisao()
    {
        var (client, _) = await PrepararAsync();
        using var __ = client;
        var antiga = await ImportacaoFaturaTestes.ImportarAsync(factory, client, Csv("2026-04-05,LOJA,\"50,00\""), "fatura.csv");
        var naFila = await SemearEnvioAsync((_, _) => { }, "2026-04-07,LOJA NA FILA,\"70,00\"");
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            await db.ImportacoesFatura.ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAtUtc, DateTime.UtcNow.AddDays(-40)));
        }
        var recente = await SemearEnvioAsync((x, _) => x.Cancelar(), "2026-04-08,LOJA RECENTE,\"80,00\"");

        int removidas;
        using (var scope = factory.Services.CreateScope())
        {
            removidas = await scope.ServiceProvider.GetRequiredService<ImportacaoFaturaAppService>()
                .RemoverTerminadasAntesDeAsync(DateTime.UtcNow.AddDays(-30), CancellationToken.None);
        }

        removidas.Should().Be(1);
        using var conferencia = factory.Services.CreateWorkspaceScope();
        var banco = conferencia.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await banco.ImportacoesFatura.Select(x => x.Id).ToListAsync()).Should().BeEquivalentTo([naFila, recente]);
        (await banco.Conciliacoes.AnyAsync(x => x.Id == antiga.ConciliacaoId)).Should().BeTrue("a revisão aberta pelo envio fica");
        (await banco.FaturasCartao.AnyAsync(x => x.Id == antiga.FaturaId)).Should().BeTrue();
    }

    [Fact]
    public void OpcoesDoTrabalhador_ForaDaFaixa_VoltamParaOLimite()
    {
        var opcoes = ImportacaoFaturaExecutor.Normalizar(new ImportacaoFaturaExecutorOptions
        {
            MaximoSimultaneos = 0,
            ValidadeDoProcessamento = TimeSpan.Zero,
            Intervalo = TimeSpan.Zero
        });

        opcoes.MaximoSimultaneos.Should().Be(1);
        opcoes.ValidadeDoProcessamento.Should().Be(TimeSpan.FromMinutes(1));
        opcoes.Intervalo.Should().Be(TimeSpan.FromSeconds(1));
        ImportacaoFaturaExecutor.Normalizar(new ImportacaoFaturaExecutorOptions { MaximoSimultaneos = 50 }).MaximoSimultaneos.Should().Be(8);
    }

    // ── Lote e rascunhos ─────────────────────────────────────────────────────

    [Fact]
    public async Task Lote_MisturaVincularCriarEIgnorar_ComResultadoPorItem_EUmErroNaoDesfazOsOutros()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;
        var compraId = await client.CriarCompraCartaoAsync(f, new DateOnly(2026, 4, 5), new DateOnly(2026, 4, 20), 150m, "Mercado", pagadorId: f.PagadorId);
        var revisao = await ImportacaoFaturaTestes.AbrirRevisaoAsync(factory, client,
            Csv("2026-04-05,MERCADO,\"150,00\"", "2026-04-06,POSTO,\"90,00\"", "2026-04-07,TAXA,\"5,00\"", "2026-04-08,LIVRARIA,\"40,00\""), "fatura.csv");
        var mercado = revisao.Itens.Single(x => x.Valor == 150m);
        mercado.Candidatos.Should().ContainSingle(x => x.ContaId == compraId && x.CorrespondenciaClara);
        var posto = revisao.Itens.Single(x => x.Valor == 90m);
        var taxa = revisao.Itens.Single(x => x.Valor == 5m);
        var livraria = revisao.Itens.Single(x => x.Valor == 40m);

        var lote = await LoteAsync(client, revisao, new
        {
            itens = new object[]
            {
                new { itemId = mercado.Id, acao = "vincular", vincular = new { contaPagarId = compraId, valorEsperadoSistema = 150m, usarValorFatura = false } },
                // Rateio que não fecha o valor: erro só deste item.
                new { itemId = posto.Id, acao = "criar", criar = Criar(f, "Posto", 1m) },
                new { itemId = taxa.Id, acao = "ignorar" },
                new { itemId = livraria.Id, acao = "criar", criar = Criar(f, "Livraria", 40m) },
                new { itemId = Guid.NewGuid(), acao = "ignorar" },
                new { itemId = Guid.NewGuid(), acao = "criar" },
            }
        });

        lote.Resultados.Select(x => x.Ok).Should().Equal(true, false, true, true, false, false);
        lote.Resultados[1].Erro.Should().Contain("rateios");
        lote.Resultados[4].Erro.Should().Contain("não encontrado");
        lote.Resultados[5].Erro.Should().Contain("criar");
        lote.Sessao.Itens.Single(x => x.Id == mercado.Id).ContaPagarVinculadaId.Should().Be(compraId);
        lote.Sessao.Itens.Single(x => x.Id == posto.Id).Status.Should().Be("Pendente");
        lote.Sessao.Itens.Single(x => x.Id == taxa.Id).Status.Should().Be("Ignorado");
        lote.Sessao.Itens.Single(x => x.Id == livraria.Id).Status.Should().Be("Conciliado");

        // Repetir o lote é idempotente para o que já foi feito.
        var repetido = await LoteAsync(client, revisao, new { itens = new object[] { new { itemId = livraria.Id, acao = "criar", criar = Criar(f, "Livraria", 40m) } } });
        repetido.Resultados.Single().Ok.Should().BeTrue();
        using var scope = factory.Services.CreateWorkspaceScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ContasPagar.CountAsync(x => x.CartaoId == f.CartaoId)).Should().Be(2, "a compra que já existia e a livraria");
    }

    [Fact]
    public async Task Lote_VazioRepetidoOuAcimaDoTeto_Retorna400_ERevisaoInexistente404()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;
        var revisao = await ImportacaoFaturaTestes.AbrirRevisaoAsync(factory, client, Csv("2026-04-05,LOJA,\"50,00\""), "fatura.csv");
        var rota = $"{RotaRevisao(revisao)}/itens/lote";
        var item = revisao.Itens.Single().Id;

        (await client.PostAsJsonAsync(rota, new { itens = Array.Empty<object>() })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.PostAsJsonAsync(rota, new { itens = new[] { new { itemId = item, acao = "ignorar" }, new { itemId = item, acao = "ignorar" } } }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var acimaDoTeto = await client.PostAsJsonAsync(rota, new
        {
            itens = Enumerable.Range(0, ConciliacaoFaturaLoteAppService.MaximoItens + 1).Select(_ => new { itemId = Guid.NewGuid(), acao = "ignorar" }).ToArray()
        });
        acimaDoTeto.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await acimaDoTeto.Content.ReadAsStringAsync()).Should().Contain("100");
        (await client.PostAsJsonAsync($"/api/v1/faturas/{revisao.FaturaId}/conciliacoes/{Guid.NewGuid()}/itens/lote",
            new { itens = new[] { new { itemId = item, acao = "ignorar" } } })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var acaoInvalida = await client.PostAsJsonAsync(rota, new { itens = new[] { new { itemId = item, acao = "apagar" } } });
        (await acaoInvalida.Content.ReadFromJsonAsync<ProcessarLoteFaturaResponse>())!.Resultados.Single().Ok.Should().BeFalse();
    }

    [Fact]
    public async Task RascunhosEmLote_GravaVarios_EApontaConflitoEItemDesconhecido()
    {
        var (client, _) = await PrepararAsync();
        using var __ = client;
        var revisao = await ImportacaoFaturaTestes.AbrirRevisaoAsync(factory, client, Csv("2026-04-05,LOJA,\"50,00\"", "2026-04-06,POSTO,\"90,00\""), "fatura.csv");
        var (a, b) = (revisao.Itens[0], revisao.Itens[1]);
        var rota = $"{RotaRevisao(revisao)}/rascunhos";

        var primeira = await client.PutAsJsonAsync(rota, new
        {
            itens = new object[]
            {
                new { itemId = a.Id, dados = new { descricao = "Loja A" }, atualizadoEmUtc = a.AtualizadoEmUtc },
                new { itemId = b.Id, dados = new { descricao = "Posto B" }, atualizadoEmUtc = b.AtualizadoEmUtc },
                new { itemId = Guid.NewGuid(), dados = new { }, atualizadoEmUtc = a.AtualizadoEmUtc },
            }
        });
        primeira.StatusCode.Should().Be(HttpStatusCode.OK, await primeira.Content.ReadAsStringAsync());
        var gravados = (await primeira.Content.ReadFromJsonAsync<SalvarRascunhosFaturaResponse>())!;
        gravados.Resultados.Select(x => x.Ok).Should().Equal(true, true, false);
        gravados.Resultados[0].AtualizadoEmUtc.Should().NotBeNull();

        var relida = (await client.GetFromJsonAsync<ConciliacaoFaturaResponse>(RotaRevisao(revisao)))!;
        relida.Itens.Single(x => x.Id == a.Id).Rascunho!.Value.GetProperty("descricao").GetString().Should().Be("Loja A");
        relida.Itens.Single(x => x.Id == b.Id).Rascunho!.Value.GetProperty("descricao").GetString().Should().Be("Posto B");

        // Carimbo antigo (outra aba gravou depois): conflito só naquele item.
        var segunda = await client.PutAsJsonAsync(rota, new
        {
            itens = new object[]
            {
                new { itemId = a.Id, dados = new { descricao = "Antigo" }, atualizadoEmUtc = a.AtualizadoEmUtc },
                new { itemId = b.Id, dados = new { descricao = "Posto C" }, atualizadoEmUtc = gravados.Resultados[1].AtualizadoEmUtc },
            }
        });
        var conflito = (await segunda.Content.ReadFromJsonAsync<SalvarRascunhosFaturaResponse>())!;
        conflito.Resultados[0].Ok.Should().BeFalse();
        conflito.Resultados[0].Conflito.Should().BeTrue();
        conflito.Resultados[1].Ok.Should().BeTrue();

        (await client.PutAsJsonAsync(rota, new { itens = Array.Empty<object>() })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.PutAsJsonAsync($"/api/v1/faturas/{revisao.FaturaId}/conciliacoes/{Guid.NewGuid()}/rascunhos",
            new { itens = new[] { new { itemId = a.Id, dados = new { }, atualizadoEmUtc = a.AtualizadoEmUtc } } })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [PostgresFact]
    public async Task Ignorar_EmParalelo_NaoDevolve500_EDeixaOEstadoConsistente()
    {
        var (client, _) = await PrepararAsync();
        using var __ = client;
        var revisao = await ImportacaoFaturaTestes.AbrirRevisaoAsync(factory, client,
            Csv("2026-04-05,LOJA,\"50,00\"", "2026-04-06,POSTO,\"90,00\"", "2026-04-07,TAXA,\"5,00\""), "fatura.csv");

        // O mesmo item duas vezes e dois itens diferentes da mesma revisão, tudo ao mesmo tempo.
        var chamadas = new[] { revisao.Itens[0].Id, revisao.Itens[0].Id, revisao.Itens[1].Id, revisao.Itens[2].Id }
            .Select(itemId => client.PostAsync($"{RotaRevisao(revisao)}/itens/{itemId}/ignorar", null)).ToArray();
        var respostas = await Task.WhenAll(chamadas);

        respostas.Should().OnlyContain(x => x.StatusCode == HttpStatusCode.NoContent || x.StatusCode == HttpStatusCode.Conflict);
        respostas.Should().Contain(x => x.StatusCode == HttpStatusCode.NoContent);
        // Quem recebeu 409 repete; no fim todos ficam ignorados, uma vez só.
        foreach (var item in revisao.Itens)
            (await client.PostAsync($"{RotaRevisao(revisao)}/itens/{item.Id}/ignorar", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var relida = (await client.GetFromJsonAsync<ConciliacaoFaturaResponse>(RotaRevisao(revisao)))!;
        relida.Itens.Should().OnlyContain(x => x.Status == "Ignorado");
    }

    // ── Sugestões: memória, histórico e candidatos ───────────────────────────

    [Fact]
    public async Task Preferencias_VemDoHistoricoDeContasEDaMemoriaDeOutroCartao()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;
        var reserva = await CriarSegundoCartaoAsync(client, f);
        // Histórico: a família já pagou este estabelecimento (fora da importação).
        await client.CriarCompraCartaoAsync(f, new DateOnly(2026, 2, 5), new DateOnly(2026, 2, 20), 30m, "ACADEMIA FORMA", pagadorId: f.PagadorId);
        // Memória: uma confirmação anterior, no cartão principal.
        var marco = await ImportacaoFaturaTestes.AbrirRevisaoAsync(factory, client, Csv("2026-03-05,PAG*PADARIACENTRAL,\"20,00\""), "marco.csv", cartaoId: f.CartaoId);
        (await LoteAsync(client, marco, new { itens = new object[] { new { itemId = marco.Itens.Single().Id, acao = "criar", criar = Criar(f, "Padaria Central", 20m) } } }))
            .Resultados.Single().Ok.Should().BeTrue();

        var noMesmoCartao = await ImportacaoFaturaTestes.AbrirRevisaoAsync(factory, client,
            Csv("2026-04-05,PAG*PADARIACENTRAL,\"22,00\"", "2026-04-06,ACADEMIA FORMA,\"30,00\"", "2026-04-07,NUNCA VISTO,\"9,00\""), "abril.csv", cartaoId: f.CartaoId);
        var noOutroCartao = await ImportacaoFaturaTestes.AbrirRevisaoAsync(factory, client,
            Csv("2026-04-08,PAG*PADARIACENTRAL 02/03,\"25,00\""), "reserva.csv", cartaoId: reserva);

        var memoria = noMesmoCartao.Itens.Single(x => x.Valor == 22m).Preferencias!;
        memoria.Origem.Should().Be(OrigemSugestaoFatura.Memoria);
        memoria.Confianca.Should().Be(1);
        memoria.Descricao.Should().Be("Padaria Central");
        memoria.RecebedorId.Should().Be(f.RecebedorId);
        memoria.PagadorId.Should().Be(f.PagadorId);
        memoria.Rateios.Should().ContainSingle().Which.ContaGerencialId.Should().Be(f.ContaGerencialDespesaId);

        var historico = noMesmoCartao.Itens.Single(x => x.Valor == 30m).Preferencias!;
        historico.Origem.Should().Be(OrigemSugestaoFatura.Historico);
        historico.RecebedorId.Should().Be(f.RecebedorId);
        historico.Rateios.Should().ContainSingle().Which.ContaGerencialId.Should().Be(f.ContaGerencialDespesaId);
        historico.Confianca.Should().BeInRange(0.5, 0.9);

        noMesmoCartao.Itens.Single(x => x.Valor == 9m).Preferencias.Should().BeNull();

        var outroCartao = noOutroCartao.Itens.Single().Preferencias!;
        outroCartao.Origem.Should().Be(OrigemSugestaoFatura.Memoria);
        outroCartao.Confianca.Should().BeLessThan(1);
        outroCartao.RecebedorId.Should().Be(f.RecebedorId);
        outroCartao.PagadorId.Should().BeNull("o pagador é de cada cartão");
    }

    [Fact]
    public async Task CompraComParcelamentoDiferente_EOferecidaAConferir_EOVinculoExigeConfirmacao()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;
        // Lançada à vista pelo usuário; o banco parcelou em 5.
        var compraId = await client.CriarCompraCartaoAsync(f, new DateOnly(2026, 4, 5), new DateOnly(2026, 4, 20), 200m, "Loja de moveis", pagadorId: f.PagadorId);
        var revisao = await ImportacaoFaturaTestes.AbrirRevisaoAsync(factory, client, Csv("2026-04-05,LOJA DE MOVEIS 01/05,\"200,00\""), "fatura.csv");
        var item = revisao.Itens.Single();

        var candidato = item.Candidatos.Should().ContainSingle().Subject;
        candidato.ContaId.Should().Be(compraId);
        candidato.ParcelamentoDivergente.Should().BeTrue();
        candidato.CorrespondenciaClara.Should().BeFalse("nunca vem pré-selecionado");

        var rota = $"{RotaRevisao(revisao)}/itens/{item.Id}/vincular";
        var semConfirmar = await client.PostAsJsonAsync(rota, new { contaPagarId = compraId, valorEsperadoSistema = 200m, usarValorFatura = false });
        semConfirmar.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await semConfirmar.Content.ReadAsStringAsync()).Should().Contain("parcela");
        var confirmado = await client.PostAsJsonAsync(rota, new { contaPagarId = compraId, valorEsperadoSistema = 200m, usarValorFatura = false, aceitarParcelaDivergente = true });
        confirmado.StatusCode.Should().Be(HttpStatusCode.NoContent, await confirmado.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Cartao_PagadorPadrao_EValidadoEAcompanhaARevisao()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;
        object Corpo(Guid? pagadorPadraoId) => new
        {
            nome = "Cartao Fase 3", bandeira = "Visa", numeroFinal = "4242", diaFechamentoFatura = 10, diaVencimentoFatura = 20,
            contaBancariaPagamentoPadraoId = f.ContaBancariaId, limiteCredito = 5000m, ativo = true, pagadorPadraoId
        };

        (await client.PutAsJsonAsync($"/api/v1/cartoes/{f.CartaoId}", Corpo(Guid.NewGuid()))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var atualizado = await client.PutAsJsonAsync($"/api/v1/cartoes/{f.CartaoId}", Corpo(f.PagadorId));
        atualizado.StatusCode.Should().Be(HttpStatusCode.OK, await atualizado.Content.ReadAsStringAsync());
        (await client.GetFromJsonAsync<JsonObject>($"/api/v1/cartoes/{f.CartaoId}"))!["pagadorPadraoId"]!.GetValue<Guid>().Should().Be(f.PagadorId);

        var importacao = await ImportacaoFaturaTestes.ImportarAsync(factory, client, Csv("2026-04-05,LOJA,\"50,00\""), "fatura.csv");
        importacao.CartaoDetectado!.PagadorPadraoId.Should().Be(f.PagadorId);
        var revisao = (await client.GetFromJsonAsync<ConciliacaoFaturaResponse>($"/api/v1/faturas/{importacao.FaturaId}/conciliacoes/{importacao.ConciliacaoId}"))!;
        revisao.PagadorPadraoId.Should().Be(f.PagadorId);
    }

    [Fact]
    public async Task Revisao_SemPagadorPadraoNoCartao_UsaOUnicoPagadorAtivo()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;

        var comVarios = await ImportacaoFaturaTestes.ImportarAsync(factory, client, Csv("2026-04-05,LOJA,\"50,00\""), "fatura.csv");
        var revisaoComVarios = (await client.GetFromJsonAsync<ConciliacaoFaturaResponse>($"/api/v1/faturas/{comVarios.FaturaId}/conciliacoes/{comVarios.ConciliacaoId}"))!;
        revisaoComVarios.PagadorPadraoId.Should().BeNull("com mais de um pagador não há como adivinhar");

        foreach (var (id, nome) in new[] { (f.RecebedorId, "Fornecedor Fase 3"), (f.MembroId, "Membro Fase 3") })
        {
            var resposta = await client.PutAsJsonAsync($"/api/v1/pessoas/{id}", new { nome, tipoPessoa = "Juridica", ehPagador = false, ehRecebedor = true });
            resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        }

        var revisao = (await client.GetFromJsonAsync<ConciliacaoFaturaResponse>($"/api/v1/faturas/{comVarios.FaturaId}/conciliacoes/{comVarios.ConciliacaoId}"))!;
        revisao.PagadorPadraoId.Should().Be(f.PagadorId);
    }
}
