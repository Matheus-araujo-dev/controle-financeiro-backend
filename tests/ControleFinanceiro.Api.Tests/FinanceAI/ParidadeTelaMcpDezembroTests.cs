using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.FinanceAI.Manual;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Contracts.Cadastros.ContasBancarias;
using ControleFinanceiro.Contracts.Financeiro.Transferencias;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

/// <summary>
/// Paridade tela × MCP das entregas de 16/12: lista de pessoas (papel, contas gerenciais padrão,
/// chave Pix padrão), itens da fatura com "Gerou reembolso", extrato com responsável/transferência
/// e detalhe da transferência, responsável da conta bancária e rota do manual completo.
/// </summary>
public sealed class ParidadeTelaMcpDezembroTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly ToolContext Contexto =
        new(Guid.NewGuid(), Guid.NewGuid(), PapelFamilia.Administrador, "Família Teste");

    private async Task<JsonElement> ExecutarAsync(string ferramenta, string input)
    {
        await using var scope = factory.Services.CreateWorkspaceAsyncScope();
        var tool = scope.ServiceProvider.GetServices<IFinanceTool>().Single(t => t.Name == ferramenta);
        var json = await tool.ExecuteAsync(input, Contexto, CancellationToken.None);
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    [Fact]
    public async Task ListarPessoas_TrazPapelContasGerenciaisEChavePixPadrao()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        var put = await client.PutAsJsonAsync($"/api/v1/pessoas/{f.RecebedorId}", new
        {
            nome = "Fornecedor Pix",
            tipoPessoa = "Juridica",
            ehPagador = false,
            ehRecebedor = true,
            contaGerencialDespesaId = f.ContaGerencialDespesaId,
            chavesPix = new object[]
            {
                new { tipo = "Email", chave = "outra@loja.com" },
                new { tipo = "CpfCnpj", chave = "11.444.777/0001-61", padrao = true }
            }
        });
        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());

        var tela = await client.GetFromJsonAsync<JsonElement>("/api/v1/pessoas?pageSize=100");
        var linhaTela = tela.GetProperty("items").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == f.RecebedorId);

        var saida = await ExecutarAsync("listar_pessoas", "{}");
        var pessoa = saida.GetProperty("pessoas").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == f.RecebedorId);

        pessoa.GetProperty("papel").GetString().Should().Be("recebedor");
        pessoa.GetProperty("contaGerencialDespesaId").GetGuid().Should().Be(f.ContaGerencialDespesaId);
        pessoa.GetProperty("contaGerencialDespesa").GetString().Should().NotBeNullOrWhiteSpace()
            .And.Be(linhaTela.GetProperty("contaGerencialDespesaNome").GetString());
        var pix = pessoa.GetProperty("chavePixPadrao");
        pix.GetProperty("chave").GetString().Should().Be(linhaTela.GetProperty("chavePixPadrao").GetProperty("chave").GetString());
        pix.GetProperty("padrao").GetBoolean().Should().BeTrue();

        var membro = saida.GetProperty("pessoas").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == f.MembroId);
        membro.GetProperty("chavePixPadrao").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task BuscarFaturasCartao_ComLancamentos_InformaGerouReembolso()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        var comReembolso = await client.CriarCompraCartaoAsync(
            f, new DateOnly(2026, 4, 5), new DateOnly(2026, 4, 20), 100m, "Compra reembolsada", pagadorId: f.PagadorId);
        var semReembolso = await client.CriarCompraCartaoAsync(
            f, new DateOnly(2026, 4, 7), new DateOnly(2026, 4, 20), 50m, "Compra normal", pagadorId: f.PagadorId);
        var criar = await client.PostAsJsonAsync("/api/v1/reembolsos/contas-pagar", new
        {
            contaOrigemId = comReembolso, parcelarIgual = false, valorTotal = 100m,
            pagadoresIds = new[] { f.PagadorId }, formaPagamentoId = f.FormaPagamentoManualId,
            dataVencimento = "2026-05-10",
            descricao = "Reembolso compra",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 100m } }
        });
        criar.StatusCode.Should().Be(HttpStatusCode.Created, await criar.Content.ReadAsStringAsync());

        // Abre a lista de faturas como a tela faz (materializa a fatura da competência).
        (await client.GetAsync("/api/v1/faturas")).EnsureSuccessStatusCode();
        var saida = await ExecutarAsync("buscar_faturas_cartao", """{"mes":4,"ano":2026,"incluirLancamentos":true}""");
        saida.GetProperty("totalFaturas").GetInt32().Should().BeGreaterThan(0, saida.ToString());
        var lancamentos = saida.GetProperty("lancamentos").EnumerateArray().ToList();
        lancamentos.Should().Contain(l => l.GetProperty("id").GetGuid() == comReembolso, saida.ToString());

        var item = lancamentos.Single(l => l.GetProperty("id").GetGuid() == comReembolso);
        item.GetProperty("gerouReembolso").GetBoolean().Should().BeTrue();
        item.GetProperty("reembolsoContaReceberIds").GetArrayLength().Should().Be(1);
        var normal = lancamentos.Single(l => l.GetProperty("id").GetGuid() == semReembolso);
        normal.GetProperty("gerouReembolso").GetBoolean().Should().BeFalse();
        normal.GetProperty("reembolsoContaReceberIds").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Extrato_ResponsavelDaTransferenciaDetalheEContasBancarias()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        var f = await FinancialFixtureSeed.CreateAsync(client);
        var origem = await CriarContaAsync(client, "Conta Origem", f.MembroId);
        var destino = await CriarContaAsync(client, "Conta Destino", f.PagadorId);
        var resp = await client.PostAsJsonAsync("/api/v1/transferencias", new
        {
            contaBancariaOrigemId = origem,
            contaBancariaDestinoId = destino,
            valor = 75m,
            dataTransferencia = "2026-06-10",
            descricao = "Entre contas"
        });
        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
        var tf = (await resp.Content.ReadFromJsonAsync<TransferenciaResumoResponse>())!;

        var lista = await ExecutarAsync("buscar_movimentacoes", """{"mes":6,"ano":2026}""");
        var pernas = lista.GetProperty("movimentacoes").EnumerateArray()
            .Where(m => m.GetProperty("transferenciaId").ValueKind == JsonValueKind.String
                && m.GetProperty("transferenciaId").GetGuid() == tf.Id)
            .ToList();
        pernas.Should().HaveCount(2);
        var saida = pernas.Single(m => m.GetProperty("tipo").GetString() == "Saída");
        saida.GetProperty("responsavelId").GetGuid().Should().Be(f.MembroId);
        pernas.Single(m => m.GetProperty("tipo").GetString() == "Entrada")
            .GetProperty("responsavelId").GetGuid().Should().Be(f.PagadorId);

        var doMembro = await ExecutarAsync("buscar_movimentacoes", $$"""{"mes":6,"ano":2026,"responsavelId":"{{f.MembroId}}"}""");
        doMembro.GetProperty("movimentacoes").EnumerateArray().Select(m => m.GetProperty("id").GetGuid())
            .Should().ContainSingle().Which.Should().Be(saida.GetProperty("id").GetGuid());

        var detalhe = await ExecutarAsync("buscar_movimentacoes", $$"""{"movimentacaoId":"{{saida.GetProperty("id").GetGuid()}}"}""");
        detalhe.GetProperty("podeEditar").GetBoolean().Should().BeTrue();
        detalhe.GetProperty("comoEditar").GetString().Should().Be("editar_transferencia");
        detalhe.GetProperty("responsavelId").GetGuid().Should().Be(f.MembroId);
        var transferencia = detalhe.GetProperty("transferencia");
        transferencia.GetProperty("contaOrigemId").GetGuid().Should().Be(origem);
        transferencia.GetProperty("contaDestino").GetString().Should().Be("Conta Destino");
        transferencia.GetProperty("movimentacaoVinculadaId").GetGuid().Should().NotBe(saida.GetProperty("id").GetGuid());

        var naoExiste = async () => await ExecutarAsync("buscar_movimentacoes", $$"""{"movimentacaoId":"{{Guid.NewGuid()}}"}""");
        await naoExiste.Should().ThrowAsync<Exception>();

        var contas = await ExecutarAsync("listar_contas_bancarias", "{}");
        var contaOrigem = contas.GetProperty("contas").EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == origem);
        contaOrigem.GetProperty("responsavelPessoaId").GetGuid().Should().Be(f.MembroId);
        contaOrigem.GetProperty("responsavelNome").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task ManualCompleto_ServidoPelaRotaDoSistema()
    {
        await factory.ResetDatabaseAsync();
        using var client = factory.CreateClient();
        await FinancialFixtureSeed.CreateAsync(client);

        var resp = await client.GetAsync("/api/v1/mcp/manual/completo");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        resp.Content.Headers.ContentType!.MediaType.Should().Be(ManualCompleto.MimeType);
        var texto = await resp.Content.ReadAsStringAsync();
        texto.Should().Be(ManualCompleto.Texto);
        texto.Should().Contain("chavePixPadrao").And.Contain("gerouReembolso").And.Contain("editar_transferencia");
    }

    private static async Task<Guid> CriarContaAsync(HttpClient client, string nome, Guid responsavel)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/contas-bancarias", new CriarContaBancariaRequest(
            nome, "Banco", null, null, null, 1000m, new DateOnly(2026, 1, 1), null, true, ResponsavelPessoaId: responsavel));
        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
        return (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
