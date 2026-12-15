using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Identidade;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Contracts.Financeiro.Investimentos;
using ControleFinanceiro.Contracts.Financeiro.Planos;
using ControleFinanceiro.Contracts.Financeiro.Transferencias;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ControleFinanceiro.Api.Tests.Identidade;

/// <summary>
/// TST-01: a família A (Maria) monta um cenário completo — cadastros, contas a pagar e a receber, compra no
/// cartão com fatura, movimentação, transferência, investimento, plano, compra planejada, conciliação e
/// anexo — e o usuário da família B (Pedro) percorre as rotas da API. Leitura por id deve dar 404, listas e
/// dashboards não podem trazer nenhum id nem texto da família A, e nenhuma ação de escrita pode alterar os
/// dados de A.
/// </summary>
public sealed class TenantIsolationRotasTests(TenantIsolationRotasTests.CenarioDuasFamilias cenario)
    : IClassFixture<TenantIsolationRotasTests.CenarioDuasFamilias>
{
    private const string Marcador = "MARIA-TENANT-A";

    public static TheoryData<string> RotasDeLeituraPorId => [.. LeiturasPorId.Keys];

    public static TheoryData<string> RotasDeListagem => [.. Listagens];

    public static TheoryData<string> RotasDeEscrita => [.. Escritas.Keys];

    private static readonly Dictionary<string, Func<IdsFamiliaA, string>> LeiturasPorId = new()
    {
        ["pessoa"] = a => $"/api/v1/pessoas/{a.PessoaId}",
        ["pessoa-resumo-financeiro"] = a => $"/api/v1/pessoas/{a.PessoaId}/resumo-financeiro",
        ["conta-bancaria"] = a => $"/api/v1/contas-bancarias/{a.ContaBancariaId}",
        ["cartao"] = a => $"/api/v1/cartoes/{a.CartaoId}",
        ["conta-gerencial"] = a => $"/api/v1/contas-gerenciais/{a.ContaGerencialId}",
        ["forma-pagamento"] = a => $"/api/v1/formas-pagamento/{a.FormaPagamentoId}",
        ["conta-pagar"] = a => $"/api/v1/contas-pagar/{a.ContaPagarId}",
        ["conta-receber"] = a => $"/api/v1/contas-receber/{a.ContaReceberId}",
        ["fatura"] = a => $"/api/v1/faturas/{a.FaturaId}",
        ["fatura-itens"] = a => $"/api/v1/faturas/{a.FaturaId}/itens",
        ["movimentacao"] = a => $"/api/v1/movimentacoes/{a.MovimentacaoId}",
        ["transferencia"] = a => $"/api/v1/transferencias/{a.TransferenciaId}",
        ["investimento"] = a => $"/api/v1/investimentos/{a.InvestimentoId}",
        ["plano"] = a => $"/api/v1/planos/{a.PlanoId}",
        ["compra-planejada"] = a => $"/api/v1/compras-planejadas/{a.CompraPlanejadaId}",
        ["conciliacao"] = a => $"/api/v1/conciliacoes/{a.ConciliacaoId}",
        ["anexo-conteudo"] = a => $"/api/v1/anexos/{a.AnexoId}/conteudo",
        ["importacao-fatura"] = a => $"/api/v1/faturas/importacoes/{a.ImportacaoFaturaId}",
        ["revisao-fatura"] = a => $"/api/v1/faturas/{a.FaturaId}/conciliacoes/{a.RevisaoFaturaId}",
    };

    private static readonly string[] Listagens =
    [
        "/api/v1/pessoas",
        "/api/v1/contas-bancarias",
        "/api/v1/cartoes",
        "/api/v1/contas-gerenciais",
        "/api/v1/formas-pagamento",
        "/api/v1/contas-pagar",
        "/api/v1/contas-receber",
        "/api/v1/faturas",
        "/api/v1/movimentacoes",
        "/api/v1/transferencias",
        "/api/v1/investimentos",
        "/api/v1/planos",
        "/api/v1/compras-planejadas",
        "/api/v1/conciliacoes",
        "/api/v1/recorrencias",
        "/api/v1/dashboard/resumo",
        "/api/v1/dashboard/fluxo-caixa",
        "/api/v1/dashboard/contas-gerenciais/resumo",
        "/api/v1/dashboard/responsaveis/resumo",
        "/api/v1/dashboard/central-previsao/resumo",
        "/api/v1/dashboard/central-previsao/itens",
        "/api/v1/dashboard/comparativo-mensal",
        "/api/v1/contas-pagar/{contaPagarId}/historico",
        "/api/v1/anexos/contas-pagar/{contaPagarId}",
    ];

    /// <summary>Rota de escrita de Pedro sobre um recurso de Maria e o recurso de Maria que não pode mudar.</summary>
    private sealed record Escrita(
        HttpMethod Metodo,
        Func<IdsFamiliaA, string> Url,
        Func<IdsFamiliaA, IdsFamiliaB, object?> Corpo,
        Func<IdsFamiliaA, string> RecursoDeA);

    private static readonly Dictionary<string, Escrita> Escritas = new()
    {
        ["pessoa-atualizar"] = new(HttpMethod.Put, a => $"/api/v1/pessoas/{a.PessoaId}",
            (_, _) => new { nome = "Alterado por B", tipoPessoa = "Fisica" }, a => $"/api/v1/pessoas/{a.PessoaId}"),
        ["pessoa-inativar"] = new(HttpMethod.Patch, a => $"/api/v1/pessoas/{a.PessoaId}/inativar",
            (_, _) => null, a => $"/api/v1/pessoas/{a.PessoaId}"),
        ["pessoa-excluir"] = new(HttpMethod.Delete, a => $"/api/v1/pessoas/{a.PessoaId}",
            (_, _) => null, a => $"/api/v1/pessoas/{a.PessoaId}"),
        ["conta-pagar-liquidar"] = new(HttpMethod.Post, a => $"/api/v1/contas-pagar/{a.ContaPagarId}/liquidar",
            (_, b) => new { valorLiquidacao = 70m, dataLiquidacao = "2026-01-10", contaBancariaId = b.ContaBancariaId },
            a => $"/api/v1/contas-pagar/{a.ContaPagarId}"),
        ["conta-pagar-cancelar"] = new(HttpMethod.Post, a => $"/api/v1/contas-pagar/{a.ContaPagarId}/cancelar",
            (_, _) => new { }, a => $"/api/v1/contas-pagar/{a.ContaPagarId}"),
        ["conta-pagar-estornar"] = new(HttpMethod.Post, a => $"/api/v1/contas-pagar/{a.ContaPagarLiquidadaId}/estornar",
            (_, _) => new { }, a => $"/api/v1/contas-pagar/{a.ContaPagarLiquidadaId}"),
        ["conta-receber-liquidar"] = new(HttpMethod.Post, a => $"/api/v1/contas-receber/{a.ContaReceberId}/liquidar",
            (_, b) => new { valorLiquidacao = 50m, dataLiquidacao = "2026-01-10", contaBancariaId = b.ContaBancariaId },
            a => $"/api/v1/contas-receber/{a.ContaReceberId}"),
        ["conta-receber-cancelar"] = new(HttpMethod.Post, a => $"/api/v1/contas-receber/{a.ContaReceberId}/cancelar",
            (_, _) => new { }, a => $"/api/v1/contas-receber/{a.ContaReceberId}"),
        ["fatura-fechar"] = new(HttpMethod.Post, a => $"/api/v1/faturas/{a.FaturaId}/fechar",
            (_, _) => new { }, a => $"/api/v1/faturas/{a.FaturaId}"),
        ["fatura-pagar"] = new(HttpMethod.Post, a => $"/api/v1/faturas/{a.FaturaId}/pagar",
            (_, b) => new { dataPagamento = "2026-04-20", contaBancariaPagamentoId = b.ContaBancariaId },
            a => $"/api/v1/faturas/{a.FaturaId}"),
        ["transferencia-cancelar"] = new(HttpMethod.Delete, a => $"/api/v1/transferencias/{a.TransferenciaId}",
            (_, _) => null, a => $"/api/v1/transferencias/{a.TransferenciaId}"),
        ["investimento-atualizar-valor"] = new(HttpMethod.Post, a => $"/api/v1/investimentos/{a.InvestimentoId}/atualizar-valor",
            (_, _) => new AtualizarValorAtualRequest(1m), a => $"/api/v1/investimentos/{a.InvestimentoId}"),
        ["investimento-encerrar"] = new(HttpMethod.Post, a => $"/api/v1/investimentos/{a.InvestimentoId}/encerrar",
            (_, _) => new EncerrarInvestimentoRequest(1m), a => $"/api/v1/investimentos/{a.InvestimentoId}"),
        ["plano-retirar"] = new(HttpMethod.Post, a => $"/api/v1/planos/{a.PlanoId}/retirar",
            (_, _) => new RetirarDinheiroRequest(1m), a => $"/api/v1/planos/{a.PlanoId}"),
        ["plano-excluir"] = new(HttpMethod.Delete, a => $"/api/v1/planos/{a.PlanoId}",
            (_, _) => null, a => $"/api/v1/planos/{a.PlanoId}"),
        ["compra-planejada-realizar"] = new(HttpMethod.Post, a => $"/api/v1/compras-planejadas/{a.CompraPlanejadaId}/realizar",
            (_, b) => new
            {
                dataCompra = "2026-05-01",
                recebedorId = b.PessoaId,
                formaPagamentoId = b.FormaPagamentoId,
                contaBancariaId = b.ContaBancariaId,
                quantidadeParcelas = 1
            },
            a => $"/api/v1/compras-planejadas/{a.CompraPlanejadaId}"),
        ["conciliacao-ignorar-item"] = new(HttpMethod.Patch, a => $"/api/v1/conciliacoes/{a.ConciliacaoId}/itens/{a.ConciliacaoItemId}/ignorar",
            (_, _) => null, a => $"/api/v1/conciliacoes/{a.ConciliacaoId}"),
        // UX-W-22: criar o lançamento de um item do extrato de A, com cadastros de B.
        ["conciliacao-criar-lancamento"] = new(HttpMethod.Post, a => $"/api/v1/conciliacoes/{a.ConciliacaoId}/itens/{a.ConciliacaoItemId}/criar-lancamento",
            (a, b) => new
            {
                descricao = "Lançamento de B",
                contraparteId = b.PessoaId,
                formaPagamentoId = b.FormaPagamentoId,
                rateios = new[] { new { contaGerencialId = a.ContaGerencialId, valor = 1m } }
            },
            a => $"/api/v1/conciliacoes/{a.ConciliacaoId}"),
        ["anexo-excluir"] = new(HttpMethod.Delete, a => $"/api/v1/anexos/contas-pagar/{a.ContaPagarId}/{a.AnexoId}",
            (_, _) => null, a => $"/api/v1/anexos/contas-pagar/{a.ContaPagarId}"),
        // Rodada 2 da importação de fatura: lote, rascunhos em lote, aceite de leitura parcial e retomada.
        ["revisao-fatura-lote"] = new(HttpMethod.Post, a => $"/api/v1/faturas/{a.FaturaId}/conciliacoes/{a.RevisaoFaturaId}/itens/lote",
            (a, b) => new
            {
                aceitarLeituraParcial = true,
                itens = new object[]
                {
                    new
                    {
                        itemId = a.RevisaoFaturaItemId,
                        acao = "criar",
                        criar = new
                        {
                            descricao = "Compra de B",
                            recebedorId = b.PessoaId,
                            pagadorId = b.PessoaId,
                            formaPagamentoId = b.FormaPagamentoId,
                            rateios = new[] { new { contaGerencialId = a.ContaGerencialId, valor = 42.5m } }
                        }
                    }
                }
            },
            a => $"/api/v1/faturas/{a.FaturaId}/conciliacoes/{a.RevisaoFaturaId}"),
        ["revisao-fatura-rascunhos"] = new(HttpMethod.Put, a => $"/api/v1/faturas/{a.FaturaId}/conciliacoes/{a.RevisaoFaturaId}/rascunhos",
            (a, _) => new { itens = new[] { new { itemId = a.RevisaoFaturaItemId, dados = new { descricao = "de B" }, atualizadoEmUtc = DateTime.UtcNow } } },
            a => $"/api/v1/faturas/{a.FaturaId}/conciliacoes/{a.RevisaoFaturaId}"),
        ["revisao-fatura-aceitar-leitura-parcial"] = new(HttpMethod.Post, a => $"/api/v1/faturas/{a.FaturaId}/conciliacoes/{a.RevisaoFaturaId}/aceitar-leitura-parcial",
            (_, _) => null, a => $"/api/v1/faturas/{a.FaturaId}/conciliacoes/{a.RevisaoFaturaId}"),
        ["revisao-fatura-ignorar-item"] = new(HttpMethod.Post, a => $"/api/v1/faturas/{a.FaturaId}/conciliacoes/{a.RevisaoFaturaId}/itens/{a.RevisaoFaturaItemId}/ignorar",
            (_, _) => null, a => $"/api/v1/faturas/{a.FaturaId}/conciliacoes/{a.RevisaoFaturaId}"),
        ["revisao-fatura-sugerir"] = new(HttpMethod.Post, a => $"/api/v1/faturas/{a.FaturaId}/conciliacoes/{a.RevisaoFaturaId}/sugerir",
            (_, _) => null, a => $"/api/v1/faturas/{a.FaturaId}/conciliacoes/{a.RevisaoFaturaId}"),
        ["importacao-fatura-retomar"] = new(HttpMethod.Post, a => $"/api/v1/faturas/importacoes/{a.ImportacaoFaturaId}/retomar",
            (_, _) => new { senha = "senha-de-b" }, a => $"/api/v1/faturas/importacoes/{a.ImportacaoFaturaId}"),
    };

    [Theory]
    [MemberData(nameof(RotasDeLeituraPorId))]
    public async Task LeituraPorId_DeRecursoDeOutraFamilia_Retorna404(string rota)
    {
        var url = LeiturasPorId[rota](cenario.A);

        var deMaria = await cenario.Maria.GetAsync(url);
        deMaria.StatusCode.Should().Be(HttpStatusCode.OK, $"o recurso {url} existe na família A");

        var dePedro = await cenario.Pedro.GetAsync(url);
        dePedro.StatusCode.Should().Be(HttpStatusCode.NotFound, await dePedro.Content.ReadAsStringAsync());
    }

    [Theory]
    [MemberData(nameof(RotasDeListagem))]
    public async Task Listagens_E_Dashboards_DeOutraFamilia_NaoTrazemDadosDaFamiliaA(string rota)
    {
        var url = rota
            .Replace("/api/v1/contas-pagar/{contaPagarId}/historico", $"/api/v1/contas-pagar/{cenario.A.ContaPagarId}/historico", StringComparison.Ordinal)
            .Replace("{contaPagarId}", cenario.A.ContaPagarId.ToString(), StringComparison.Ordinal);

        var dePedro = await cenario.Pedro.GetAsync(url);
        var corpo = await dePedro.Content.ReadAsStringAsync();

        ((int)dePedro.StatusCode).Should().BeOneOf([200, 404], corpo);
        corpo.Should().NotContain(Marcador);
        foreach (var id in cenario.A.Todos())
        {
            corpo.Should().NotContain(id.ToString(), $"{url} não pode expor o id {id} da família A");
        }
    }

    [Fact]
    public async Task Listagens_DaPropriaFamilia_TrazemOsDadosDeA()
    {
        // Garante que o teste de listagem não passa por estar olhando para dados vazios.
        var contas = await cenario.Maria.GetStringAsync("/api/v1/contas-pagar");
        contas.Should().Contain(cenario.A.ContaPagarId.ToString());

        var resumo = await cenario.Maria.GetStringAsync("/api/v1/dashboard/central-previsao/itens");
        resumo.Should().Contain(Marcador);
    }

    [Theory]
    [MemberData(nameof(RotasDeEscrita))]
    public async Task Escrita_SobreRecursoDeOutraFamilia_Retorna404ENaoAlteraNada(string rota)
    {
        var escrita = Escritas[rota];
        var recurso = escrita.RecursoDeA(cenario.A);
        var antes = await cenario.Maria.GetStringAsync(recurso);

        using var request = new HttpRequestMessage(escrita.Metodo, escrita.Url(cenario.A));
        var corpo = escrita.Corpo(cenario.A, cenario.B);
        if (corpo is not null)
        {
            request.Content = JsonContent.Create(corpo, corpo.GetType());
        }

        var resposta = await cenario.Pedro.SendAsync(request);

        resposta.StatusCode.Should().Be(HttpStatusCode.NotFound, await resposta.Content.ReadAsStringAsync());
        var depois = await cenario.Maria.GetStringAsync(recurso);
        depois.Should().Be(antes, $"{rota} feito pela família B não pode alterar {recurso}");
    }

    [Fact]
    public async Task UploadDeAnexo_EmContaDeOutraFamilia_Retorna404()
    {
        var url = $"/api/v1/anexos/contas-pagar/{cenario.A.ContaPagarId}";
        var antes = await cenario.Maria.GetStringAsync(url);

        using var form = CenarioDuasFamilias.FormularioPdf();
        var resposta = await cenario.Pedro.PostAsync(url, form);

        resposta.StatusCode.Should().Be(HttpStatusCode.NotFound, await resposta.Content.ReadAsStringAsync());
        (await cenario.Maria.GetStringAsync(url)).Should().Be(antes);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ImportacaoDeFatura_ComCartaoOuFaturaDeOutraFamilia_Retorna404SemCriarNada(bool comCartao, bool comFatura)
    {
        var antes = await cenario.Maria.GetStringAsync($"/api/v1/faturas/{cenario.A.FaturaId}/conciliacoes");

        using var form = ImportacaoFaturaTestes.Formulario(
            Encoding.UTF8.GetBytes("data,descricao,valor\n2026-04-05,COMPRA DE B,\"10,00\""), "fatura.csv",
            faturaId: comFatura ? cenario.A.FaturaId : null, cartaoId: comCartao ? cenario.A.CartaoId : null);
        var resposta = await cenario.Pedro.PostAsync(ImportacaoFaturaTestes.Rota, form);

        resposta.StatusCode.Should().Be(HttpStatusCode.NotFound, await resposta.Content.ReadAsStringAsync());
        (await cenario.Services.GetRequiredService<ControleFinanceiro.Application.Conciliacao.ImportacaoFaturaExecutor>()
            .ProcessarPendentesAsync(CancellationToken.None)).Should().Be(0, "nada foi posto na fila");
        (await cenario.Maria.GetStringAsync($"/api/v1/faturas/{cenario.A.FaturaId}/conciliacoes")).Should().Be(antes);
    }

    [Fact]
    public async Task ImportacaoDeFatura_SemInformarCartao_SoEnxergaOsCartoesDaPropriaFamilia()
    {
        // O final 4242 é o do cartão de Maria e também o do cartão de Pedro (mesma semente): o envio de
        // Pedro só pode cair no cartão dele.
        using var form = ImportacaoFaturaTestes.Formulario(
            Encoding.UTF8.GetBytes("data,descricao,valor\n2026-04-05,COMPRA DE PEDRO,\"10,00\""), "fatura.csv");
        var enviado = await cenario.Pedro.PostAsync(ImportacaoFaturaTestes.Rota, form);
        enviado.StatusCode.Should().Be(HttpStatusCode.Accepted, await enviado.Content.ReadAsStringAsync());
        var id = (await enviado.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
        await cenario.Services.GetRequiredService<ControleFinanceiro.Application.Conciliacao.ImportacaoFaturaExecutor>()
            .ProcessarPendentesAsync(CancellationToken.None);

        var dePedro = (await cenario.Pedro.GetFromJsonAsync<JsonObject>($"{ImportacaoFaturaTestes.Rota}/{id}"))!;
        dePedro["status"]!.GetValue<string>().Should().Be("concluida", dePedro.ToJsonString());
        dePedro["cartaoDetectado"]!["id"]!.GetValue<Guid>().Should().Be(cenario.CadastrosB.CartaoId);
        (await cenario.Maria.GetAsync($"{ImportacaoFaturaTestes.Rota}/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var faturasDeMaria = await cenario.Maria.GetStringAsync("/api/v1/faturas?pageSize=100");
        faturasDeMaria.Should().NotContain(dePedro["faturaId"]!.GetValue<Guid>().ToString());
    }

    public sealed record IdsFamiliaA(
        Guid FamiliaId,
        Guid PessoaId,
        Guid ContaBancariaId,
        Guid CartaoId,
        Guid ContaGerencialId,
        Guid FormaPagamentoId,
        Guid ContaPagarId,
        Guid ContaPagarLiquidadaId,
        Guid ContaReceberId,
        Guid CompraCartaoId,
        Guid FaturaId,
        Guid MovimentacaoId,
        Guid TransferenciaId,
        Guid InvestimentoId,
        Guid PlanoId,
        Guid CompraPlanejadaId,
        Guid ConciliacaoId,
        Guid ConciliacaoItemId,
        Guid AnexoId)
    {
        public Guid ImportacaoFaturaId { get; init; }

        public Guid RevisaoFaturaId { get; init; }

        public Guid RevisaoFaturaItemId { get; init; }

        public IEnumerable<Guid> Todos() =>
        [
            ImportacaoFaturaId, RevisaoFaturaId, RevisaoFaturaItemId,
            FamiliaId, PessoaId, ContaBancariaId, CartaoId, ContaGerencialId, FormaPagamentoId, ContaPagarId,
            ContaPagarLiquidadaId, ContaReceberId, CompraCartaoId, FaturaId, MovimentacaoId, TransferenciaId,
            InvestimentoId, PlanoId, CompraPlanejadaId, ConciliacaoId, ConciliacaoItemId, AnexoId,
        ];
    }

    public sealed record IdsFamiliaB(Guid FamiliaId, Guid PessoaId, Guid ContaBancariaId, Guid FormaPagamentoId);

    /// <summary>Fábrica com autenticação SelfJwt: cada login Google cria uma família própria.</summary>
    public sealed class CenarioDuasFamilias : IAsyncLifetime
    {
        private const string SigningKey = "chave-de-teste-para-jwt-com-tamanho-suficiente-123456";
        private static readonly byte[] PdfMinimo = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF");

        private readonly CustomWebApplicationFactory _factory = new();
        private WebApplicationFactory<Program> _selfJwt = null!;

        public HttpClient Maria { get; private set; } = null!;

        public HttpClient Pedro { get; private set; } = null!;

        public IdsFamiliaA A { get; private set; } = null!;

        public IdsFamiliaB B { get; private set; } = null!;

        internal FinancialFixtureSeed.FixtureIds CadastrosA { get; private set; } = null!;

        internal FinancialFixtureSeed.FixtureIds CadastrosB { get; private set; } = null!;

        public IServiceProvider Services => _selfJwt.Services;

        public static MultipartFormDataContent FormularioPdf()
        {
            var arquivo = new ByteArrayContent(PdfMinimo);
            arquivo.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return new MultipartFormDataContent { { arquivo, "arquivo", "boleto.pdf" } };
        }

        public async Task InitializeAsync()
        {
            await _factory.InitializeAsync();
            _selfJwt = _factory.WithWebHostBuilder(builder =>
            {
                builder.UseSetting("Auth:Mode", "SelfJwt");
                builder.UseSetting("Auth:JwtSigningKey", SigningKey);
                builder.UseSetting("Auth:GoogleClientId", "test-client-id");
                builder.ConfigureServices(services => services.AddScoped<IGoogleTokenValidator, FakeGoogleTokenValidator>());
            });

            var loginMaria = await LoginAsync("token-maria");
            var loginPedro = await LoginAsync("token-pedro");
            loginMaria.Usuario.Familia.Id.Should().NotBe(loginPedro.Usuario.Familia.Id);

            Maria = ClienteAutenticado(loginMaria.AccessToken);
            Pedro = ClienteAutenticado(loginPedro.AccessToken);

            (A, CadastrosA) = await MontarCenarioDaFamiliaAAsync(Maria, loginMaria.Usuario.Familia.Id);
            A = await ImportarFaturaDaFamiliaAAsync(A);
            var fixtureB = await FinancialFixtureSeed.CreateAsync(Pedro);
            CadastrosB = fixtureB;
            B = new IdsFamiliaB(loginPedro.Usuario.Familia.Id, fixtureB.RecebedorId, fixtureB.ContaBancariaId, fixtureB.FormaPagamentoManualId);
        }

        /// <summary>Maria envia um arquivo de fatura; o processamento abre a revisão com um item pendente.</summary>
        private async Task<IdsFamiliaA> ImportarFaturaDaFamiliaAAsync(IdsFamiliaA a)
        {
            using var form = ImportacaoFaturaTestes.Formulario(
                Encoding.UTF8.GetBytes($"data,descricao,valor\n2026-04-05,{Marcador} compra importada,\"42,50\""), "fatura.csv", faturaId: a.FaturaId);
            var enviado = await (await Garantir(await Maria.PostAsync(ImportacaoFaturaTestes.Rota, form))).Content.ReadFromJsonAsync<JsonObject>();
            var importacaoId = enviado!["id"]!.GetValue<Guid>();
            await _selfJwt.Services.GetRequiredService<ControleFinanceiro.Application.Conciliacao.ImportacaoFaturaExecutor>()
                .ProcessarPendentesAsync(CancellationToken.None);
            var importacao = (await Maria.GetFromJsonAsync<JsonObject>($"{ImportacaoFaturaTestes.Rota}/{importacaoId}"))!;
            importacao["status"]!.GetValue<string>().Should().Be("concluida", importacao.ToJsonString());
            var revisaoId = importacao["conciliacaoId"]!.GetValue<Guid>();
            var revisao = (await Maria.GetFromJsonAsync<JsonObject>($"/api/v1/faturas/{a.FaturaId}/conciliacoes/{revisaoId}"))!;
            return a with
            {
                ImportacaoFaturaId = importacaoId,
                RevisaoFaturaId = revisaoId,
                RevisaoFaturaItemId = revisao["itens"]!.AsArray().First()!["id"]!.GetValue<Guid>()
            };
        }

        public async Task DisposeAsync()
        {
            Maria?.Dispose();
            Pedro?.Dispose();
            if (_selfJwt is not null)
            {
                await _selfJwt.DisposeAsync();
            }

            await _factory.DisposeAsync();
        }

        private HttpClient ClienteAutenticado(string accessToken)
        {
            var client = _selfJwt.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            return client;
        }

        private async Task<AuthTokenResponse> LoginAsync(string idToken)
        {
            using var client = _selfJwt.CreateClient();
            var response = await client.PostAsJsonAsync("/api/v1/auth/google", new GoogleLoginRequest(idToken));
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            return (await response.Content.ReadFromJsonAsync<AuthTokenResponse>())!;
        }

        private static async Task<(IdsFamiliaA, FinancialFixtureSeed.FixtureIds)> MontarCenarioDaFamiliaAAsync(HttpClient maria, Guid familiaId)
        {
            var f = await FinancialFixtureSeed.CreateAsync(maria);
            var hoje = DateOnly.FromDateTime(DateTime.UtcNow);

            var contaPagarId = await CriarContaPagarAsync(maria, f, $"{Marcador} conta a pagar", hoje.AddDays(20));
            var contaLiquidadaId = await CriarContaPagarAsync(maria, f, $"{Marcador} conta liquidada", hoje.AddDays(5));
            await EnviarAsync(maria, HttpMethod.Post, $"/api/v1/contas-pagar/{contaLiquidadaId}/liquidar", new
            {
                valorLiquidacao = 70m,
                dataLiquidacao = hoje.ToString("yyyy-MM-dd"),
                contaBancariaId = f.ContaBancariaId,
            });

            var contaReceberId = await IdAsync(await EnviarAsync(maria, HttpMethod.Post, "/api/v1/contas-receber", new
            {
                dataEmissao = hoje.ToString("yyyy-MM-dd"),
                pagadorId = f.PagadorId,
                dataVencimento = hoje.AddDays(15).ToString("yyyy-MM-dd"),
                formaPagamentoId = f.FormaPagamentoManualId,
                valorOriginal = 50m,
                quantidadeParcelas = 1,
                descricao = $"{Marcador} conta a receber",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 50m } },
            }));

            var compraCartaoId = await IdAsync(await EnviarAsync(maria, HttpMethod.Post, "/api/v1/contas-pagar", new
            {
                dataEmissao = hoje.ToString("yyyy-MM-dd"),
                pagadorId = f.PagadorId,
                recebedorId = f.RecebedorId,
                dataVencimento = hoje.AddDays(30).ToString("yyyy-MM-dd"),
                formaPagamentoId = f.FormaPagamentoCartaoId,
                cartaoId = f.CartaoId,
                valorOriginal = 120m,
                quantidadeParcelas = 1,
                descricao = $"{Marcador} compra no cartão",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 120m } },
            }));
            var faturas = await maria.GetFromJsonAsync<JsonObject>("/api/v1/faturas");
            var faturaId = faturas!["items"]!.AsArray().First()!["id"]!.GetValue<Guid>();

            var movimentacoes = await maria.GetFromJsonAsync<JsonObject>("/api/v1/movimentacoes");
            var movimentacaoId = movimentacoes!["items"]!.AsArray().First()!["id"]!.GetValue<Guid>();

            var segundaConta = await IdAsync(await EnviarAsync(maria, HttpMethod.Post, "/api/v1/contas-bancarias", new
            {
                nome = $"{Marcador} poupança",
                banco = "Banco Exemplo",
                agencia = "0001",
                numeroConta = "99999-9",
                tipoConta = "Poupanca",
                saldoInicial = 500m,
                dataSaldoInicial = "2026-01-01",
                ativo = true,
            }));
            var transferenciaId = await IdAsync(await EnviarAsync(maria, HttpMethod.Post, "/api/v1/transferencias",
                new CriarTransferenciaRequest(f.ContaBancariaId, segundaConta, 30m, hoje, $"{Marcador} transferência")));

            var investimentoId = await IdAsync(await EnviarAsync(maria, HttpMethod.Post, "/api/v1/investimentos",
                new CriarInvestimentoRequest($"{Marcador} CDB", "Banco", TipoInvestimento.RendaFixa,
                    LiquidezInvestimento.Diaria, 1000m, hoje, null, 10m, f.ContaBancariaId)));

            var planoId = await IdAsync(await EnviarAsync(maria, HttpMethod.Post, "/api/v1/planos",
                new CriarPlanoRequest($"{Marcador} plano", null, 100m, 12, f.ContaBancariaId)));

            var compraPlanejadaId = await IdAsync(await EnviarAsync(maria, HttpMethod.Post, "/api/v1/compras-planejadas", new
            {
                titulo = $"{Marcador} notebook",
                valorEstimado = 4500m,
                dataDesejada = hoje.AddDays(60).ToString("yyyy-MM-dd"),
                prioridade = "Alta",
                status = "Planejada",
                parcelavel = false,
                contaGerencialId = f.ContaGerencialDespesaId,
                pagadorId = f.PagadorId,
            }));

            using var extrato = new MultipartFormDataContent
            {
                { new StringContent(f.ContaBancariaId.ToString()), "contaBancariaId" },
                { new StringContent($"Data;Descricao;Valor;Documento\n01/09/2026;{Marcador} mercado;-10,50;123\n"), "arquivo", "extrato.csv" },
            };
            var conciliacao = await (await Garantir(await maria.PostAsync("/api/v1/conciliacoes", extrato)))
                .Content.ReadFromJsonAsync<JsonObject>();
            var conciliacaoId = conciliacao!["id"]!.GetValue<Guid>();
            var conciliacaoItemId = conciliacao["itens"]!.AsArray().First()!["id"]!.GetValue<Guid>();

            using var anexo = FormularioPdf();
            var anexoId = await IdAsync(await Garantir(await maria.PostAsync($"/api/v1/anexos/contas-pagar/{contaPagarId}", anexo)));

            return (new IdsFamiliaA(
                familiaId, f.RecebedorId, f.ContaBancariaId, f.CartaoId, f.ContaGerencialDespesaId,
                f.FormaPagamentoManualId, contaPagarId, contaLiquidadaId, contaReceberId, compraCartaoId, faturaId,
                movimentacaoId, transferenciaId, investimentoId, planoId, compraPlanejadaId, conciliacaoId,
                conciliacaoItemId, anexoId), f);
        }

        internal static async Task<Guid> CriarContaPagarAsync(
            HttpClient client, FinancialFixtureSeed.FixtureIds f, string descricao, DateOnly vencimento) =>
            await IdAsync(await EnviarAsync(client, HttpMethod.Post, "/api/v1/contas-pagar", new
            {
                dataEmissao = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd"),
                recebedorId = f.RecebedorId,
                dataVencimento = vencimento.ToString("yyyy-MM-dd"),
                formaPagamentoId = f.FormaPagamentoManualId,
                valorOriginal = 70m,
                quantidadeParcelas = 1,
                descricao,
                rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 70m } },
            }));

        private static async Task<HttpResponseMessage> EnviarAsync(HttpClient client, HttpMethod metodo, string url, object corpo)
        {
            using var request = new HttpRequestMessage(metodo, url) { Content = JsonContent.Create(corpo, corpo.GetType()) };
            return await Garantir(await client.SendAsync(request));
        }

        private static async Task<HttpResponseMessage> Garantir(HttpResponseMessage resposta)
        {
            resposta.IsSuccessStatusCode.Should().BeTrue(await resposta.Content.ReadAsStringAsync());
            return resposta;
        }

        private static async Task<Guid> IdAsync(HttpResponseMessage resposta) =>
            JsonSerializer.Deserialize<JsonObject>(await resposta.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>();
    }

    private sealed class FakeGoogleTokenValidator : IGoogleTokenValidator
    {
        public Task<GoogleUserInfo> ValidateAsync(string idToken, CancellationToken cancellationToken) =>
            idToken switch
            {
                "token-maria" => Task.FromResult(new GoogleUserInfo("google-sub-maria", "maria@example.com", "Maria", null)),
                "token-pedro" => Task.FromResult(new GoogleUserInfo("google-sub-pedro", "pedro@example.com", "Pedro", null)),
                _ => throw new AuthenticationFailedException("Token Google inválido."),
            };
    }
}
