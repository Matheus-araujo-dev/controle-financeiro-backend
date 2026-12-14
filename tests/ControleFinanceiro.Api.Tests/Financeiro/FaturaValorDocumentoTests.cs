using System.Net;
using System.Net.Http.Json;
using System.Text;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Application.Financeiro.Importacao;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Contracts.Financeiro.Faturas;
using ControleFinanceiro.Domain.Conciliacao;
using FluentAssertions;
using ControleFinanceiro.Application.Common.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Financeiro;

/// <summary>
/// O valor da fatura é o total do documento importado desde o processamento, mesmo sem revisão; a soma
/// dos lançamentos fica como "conferido". E o pagador preenchido vem do membro padrão da conta gerencial.
/// </summary>
public sealed class FaturaValorDocumentoTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly DateOnly Vencimento = new(2026, 4, 20);

    private async Task<(HttpClient Client, FinancialFixtureSeed.FixtureIds Fixture)> PrepararAsync()
    {
        await factory.ResetDatabaseAsync();
        var client = factory.CreateClient();
        return (client, await FinancialFixtureSeed.CreateAsync(client));
    }

    /// <summary>Abre a revisão como o processamento faz depois de ler um PDF com total impresso.</summary>
    private async Task<ResultadoAberturaRevisao> AbrirComTotalAsync(Guid cartaoId, string hash, decimal totalDocumento,
        bool leituraParcial = false, params (string Descricao, decimal Valor)[] itens)
    {
        using var scope = factory.Services.CreateWorkspaceScope();
        var abertura = scope.ServiceProvider.GetRequiredService<AberturaRevisaoFaturaAppService>();
        var lidos = itens.Select((x, i) => new CsvFaturaItem(new DateOnly(2026, 4, 1 + i), x.Descricao, x.Valor, Vencimento)).ToArray();
        var soma = lidos.Sum(x => x.Valor);
        var leitura = new CsvFaturaParser.ParseResult(lidos, null, totalDocumento,
            LeituraParcial: leituraParcial, DiferencaTotal: leituraParcial ? totalDocumento - soma : null);
        return await abertura.AbrirAsync(new PedidoAberturaRevisao($"{hash}.pdf", hash, FormatoArquivo.Pdf, leitura, cartaoId), CancellationToken.None);
    }

    private static async Task<FaturaDetalheResponse> FaturaAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<FaturaDetalheResponse>($"/api/v1/faturas/{id}"))!;

    [Fact]
    public async Task ImportacaoProcessada_SemRevisao_FaturaValeOTotalDoDocumento_EOConferidoAcompanhaOsLancamentos()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;

        // Leitura parcial: vale o total impresso (4.000), não a soma lida (150).
        var aberta = await AbrirComTotalAsync(f.CartaoId, "h1", 4000m, leituraParcial: true, ("LOJA A", 100m), ("LOJA B", 50m));
        var faturaId = aberta.FaturaId!.Value;

        var detalhe = await FaturaAsync(client, faturaId);
        detalhe.ValorTotal.Should().Be(4000m);
        detalhe.ValorDocumento.Should().Be(4000m);
        detalhe.ValorConferido.Should().Be(0m, "nenhum item foi revisado ainda");

        var lista = (await client.GetFromJsonAsync<FaturaListResponse>("/api/v1/faturas?pageSize=50"))!;
        var resumo = lista.Items.Single(x => x.Id == faturaId);
        (resumo.ValorTotal, resumo.ValorConferido, resumo.ValorDocumento).Should().Be((4000m, 0m, (decimal?)4000m));
        lista.Summary.ValorTotal.Should().Be(4000m);

        // Uma compra lançada manualmente depois entra no conferido; o valor continua o do documento.
        await client.CriarCompraCartaoAsync(f, new DateOnly(2026, 4, 8), Vencimento, 300m, "Compra manual", pagadorId: f.PagadorId);
        detalhe = await FaturaAsync(client, faturaId);
        (detalhe.ValorTotal, detalhe.ValorConferido).Should().Be((4000m, 300m));

        // Reimportação (PDF novo da mesma fatura) substitui o total do documento.
        await AbrirComTotalAsync(f.CartaoId, "h2", 4100m, false, ("LOJA A", 100m), ("LOJA B", 50m), ("LOJA C", 3950m));
        detalhe = await FaturaAsync(client, faturaId);
        (detalhe.ValorTotal, detalhe.ValorDocumento, detalhe.ValorConferido).Should().Be((4100m, (decimal?)4100m, 300m));
    }

    [Fact]
    public async Task FaturaComTotalDoDocumento_PodeSerPagaSemItens_EDepoisDePagaNaoMudaComNovaImportacao()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;
        var aberta = await AbrirComTotalAsync(f.CartaoId, "h1", 1234.56m, false, ("LOJA", 1234.56m));
        var faturaId = aberta.FaturaId!.Value;

        var pagar = await client.PostAsJsonAsync($"/api/v1/faturas/{faturaId}/pagar",
            new { dataPagamento = Vencimento, contaBancariaPagamentoId = f.ContaBancariaId, observacao = (string?)null });
        pagar.StatusCode.Should().Be(HttpStatusCode.OK, await pagar.Content.ReadAsStringAsync());
        var paga = (await pagar.Content.ReadFromJsonAsync<FaturaDetalheResponse>())!;
        (paga.StatusCodigo, paga.ValorTotal).Should().Be(("PAGA", 1234.56m));

        await AbrirComTotalAsync(f.CartaoId, "h2", 9999m, false, ("OUTRA LOJA", 9999m));
        (await FaturaAsync(client, faturaId)).ValorTotal.Should().Be(1234.56m, "fatura paga preserva o valor pago");
    }

    [Fact]
    public async Task FaturaFechada_AContaDaFaturaAcompanhaOTotalDoDocumento()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;
        using (var scope = factory.Services.CreateWorkspaceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var cartao = await db.Cartoes.SingleAsync(c => c.Id == f.CartaoId);
            cartao.Atualizar(cartao.Nome, cartao.Bandeira, cartao.NumeroFinal, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura,
                f.ContaBancariaId, 5000m, true, recebedorPadraoFaturaId: f.RecebedorId, formaPagamentoPadraoFaturaId: f.FormaPagamentoManualId);
            await db.SaveChangesAsync(CancellationToken.None);
        }

        await client.CriarCompraCartaoAsync(f, new DateOnly(2026, 4, 5), Vencimento, 100m, "Compra", pagadorId: f.PagadorId);
        var faturaId = (await client.GetFromJsonAsync<FaturaListResponse>("/api/v1/faturas"))!.Items.Single().Id;
        (await client.PostAsync($"/api/v1/faturas/{faturaId}/fechar", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        await AbrirComTotalAsync(f.CartaoId, "h1", 3999.90m, false, ("LOJA", 100m), ("OUTRA", 3899.90m));

        using var leitura = factory.Services.CreateWorkspaceScope();
        var contexto = leitura.ServiceProvider.GetRequiredService<IAppDbContext>();
        var conta = await contexto.ContasPagar.AsNoTracking().SingleAsync(x => x.FaturaCartaoId == faturaId && x.CartaoId == null);
        conta.ValorLiquido.Should().Be(3999.90m, "a conta a pagar da fatura é o total do documento");
        (await FaturaAsync(client, faturaId)).ValorConferido.Should().Be(100m);
    }

    [Fact]
    public async Task ArquivoSemTotal_MantemASomaDosItens()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;
        await client.CriarCompraCartaoAsync(f, new DateOnly(2026, 4, 5), Vencimento, 80m, "Compra", pagadorId: f.PagadorId);
        var revisao = await ImportacaoFaturaTestes.AbrirRevisaoAsync(factory, client,
            Encoding.UTF8.GetBytes("data,descricao,valor\n2026-04-06,LOJA,\"50,00\""), "fatura.csv", cartaoId: f.CartaoId);

        var detalhe = await FaturaAsync(client, revisao.FaturaId);
        detalhe.ValorDocumento.Should().BeNull();
        (detalhe.ValorTotal, detalhe.ValorConferido).Should().Be((80m, 80m));
    }

    [Fact]
    public async Task Revisao_PreencheOPagadorPeloMembroPadraoDaContaGerencial_AntesDoPadraoDoCartao()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;
        var cartao = await client.PutAsJsonAsync($"/api/v1/cartoes/{f.CartaoId}", new
        {
            nome = "Cartao Fase 3", bandeira = "Visa", numeroFinal = "4242", diaFechamentoFatura = 10, diaVencimentoFatura = 20,
            contaBancariaPagamentoPadraoId = f.ContaBancariaId, limiteCredito = 5000m, ativo = true, pagadorPadraoId = f.PagadorId
        });
        cartao.StatusCode.Should().Be(HttpStatusCode.OK, await cartao.Content.ReadAsStringAsync());
        var criada = await client.PostAsJsonAsync("/api/v1/contas-gerenciais", new
        {
            codigo = "PET", descricao = "Veterinario", tipo = "Despesa", contaPaiId = (Guid?)null, membroPadraoId = f.MembroId, ativo = true
        });
        criada.StatusCode.Should().Be(HttpStatusCode.Created, await criada.Content.ReadAsStringAsync());
        var contaPet = (await criada.Content.ReadFromJsonAsync<IdResposta>())!.Id;

        // Histórico do estabelecimento com a conta do pet e sem pagador.
        await client.CriarCompraCartaoAsync(f, new DateOnly(2026, 2, 5), new DateOnly(2026, 2, 20), 90m, "CLINICA VET", pagadorId: null,
            contaGerencialId: contaPet);

        var revisao = await ImportacaoFaturaTestes.AbrirRevisaoAsync(factory, client,
            Encoding.UTF8.GetBytes("data,descricao,valor\n2026-04-05,CLINICA VET,\"120,00\"\n2026-04-06,NUNCA VISTO,\"10,00\""), "fatura.csv", cartaoId: f.CartaoId);

        var vet = revisao.Itens.Single(x => x.Valor == 120m);
        vet.Preferencias!.Rateios.Should().ContainSingle().Which.ContaGerencialId.Should().Be(contaPet);
        (vet.PagadorSugeridoId, vet.OrigemPagador).Should().Be((f.MembroId, PagadorSugeridoFatura.Origem.ContaGerencial));

        var semConta = revisao.Itens.Single(x => x.Valor == 10m);
        (semConta.PagadorSugeridoId, semConta.OrigemPagador).Should().Be((f.PagadorId, PagadorSugeridoFatura.Origem.Padrao));
    }

    [Fact]
    public async Task RecebedorReconhecidoPeloCadastro_SemContaSugerida_UsaAContaPadraoDoRecebedor()
    {
        var (client, f) = await PrepararAsync();
        using var _ = client;
        var criado = await client.PostAsJsonAsync("/api/v1/pessoas", new
        {
            nome = "Campneus", tipoPessoa = "Juridica", ehRecebedor = true, ehPagador = false, contaGerencialDespesaId = f.ContaGerencialAdministrativaId
        });
        criado.StatusCode.Should().Be(HttpStatusCode.Created, await criado.Content.ReadAsStringAsync());
        var recebedorId = (await criado.Content.ReadFromJsonAsync<IdResposta>())!.Id;

        var revisao = await ImportacaoFaturaTestes.AbrirRevisaoAsync(factory, client,
            Encoding.UTF8.GetBytes("data,descricao,valor\n2026-04-05,CAMPNEUS,\"1026,16\""), "fatura.csv", cartaoId: f.CartaoId);

        var sugestao = revisao.Itens.Single().Sugestao!;
        sugestao.RecebedorId.Should().Be(recebedorId);
        sugestao.ContaGerencialId.Should().Be(f.ContaGerencialAdministrativaId);
    }

    private sealed record IdResposta(Guid Id);
}
