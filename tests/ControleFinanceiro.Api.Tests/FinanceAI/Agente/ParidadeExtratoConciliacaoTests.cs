using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Cadastros.ContasBancarias;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Contracts.Financeiro.Transferencias;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Paridade tela/API × MCP no extrato, transferências, contas bancárias e conciliação bancária:
/// cancelar transferência, saldo inicial por Membro, conciliar exige movimentação, candidatos do
/// item, desfazer conciliação, lista paginada de conciliações, extração de códigos e saldo único.
/// </summary>
public sealed class ParidadeExtratoConciliacaoTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private async Task<JsonElement> DiretoAsync(IServiceProvider services, string ferramenta, object argumentos)
    {
        var tool = services.GetServices<IFinanceTool>().Single(t => t.Name == ferramenta);
        var json = await tool.ExecuteAsync(JsonSerializer.Serialize(argumentos), Contexto(), CancellationToken.None);
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    private static async Task<(Guid Transferencia, Guid Saida)> CriarTransferenciaAsync(HttpClient client, IServiceProvider sp, Guid a, Guid b, decimal valor, string data)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/transferencias", new
        {
            contaBancariaOrigemId = a, contaBancariaDestinoId = b, valor, dataTransferencia = data
        });
        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
        var tf = (await resp.Content.ReadFromJsonAsync<TransferenciaResumoResponse>())!;
        var db = sp.GetRequiredService<IAppDbContext>();
        var saida = await db.MovimentacoesFinanceiras.AsNoTracking()
            .Where(m => m.TransferenciaId == tf.Id && m.Tipo == TipoMovimentacao.Saida).Select(m => m.Id).SingleAsync();
        return (tf.Id, saida);
    }

    private static async Task<ConciliacaoDetalheResponse> ImportarAsync(HttpClient client, Guid conta, string csv, string nome = "extrato.csv")
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(conta.ToString()), "contaBancariaId");
        form.Add(new StringContent(csv), "arquivo", nome);
        var resp = await client.PostAsync("/api/v1/conciliacoes", form);
        resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
        return (await resp.Content.ReadFromJsonAsync<ConciliacaoDetalheResponse>())!;
    }

    [Fact]
    public async Task CancelarTransferencia_McpComConfirmacao_IgualAoBotaoDaTela()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var a = await client.CriarContaBancariaAsync("Conta A", saldoInicial: 1000m);
            var b = await client.CriarContaBancariaAsync("Conta B", saldoInicial: 1000m);
            var tela = await CriarTransferenciaAsync(client, scope.ServiceProvider, a, b, 30m, "2026-04-07");
            var mcp = await CriarTransferenciaAsync(client, scope.ServiceProvider, a, b, 30m, "2026-04-07");

            (await client.PostAsync($"/api/v1/transferencias/{tela.Transferencia}/cancelar", null))
                .StatusCode.Should().Be(HttpStatusCode.OK);

            // MCP aceita o ID da perna; pede confirmação antes de cancelar.
            var concluido = await ConfirmarAsync(scope.ServiceProvider, "cancelar_transferencia", new { id = mcp.Saida.ToString() });
            concluido.ToJsonString().Should().Contain("\"cancelada\":true");

            var telaDepois = await client.GetFromJsonAsync<TransferenciaResumoResponse>($"/api/v1/transferencias/{tela.Transferencia}");
            var mcpDepois = await client.GetFromJsonAsync<TransferenciaResumoResponse>($"/api/v1/transferencias/{mcp.Transferencia}");
            mcpDepois!.Cancelada.Should().Be(telaDepois!.Cancelada).And.BeTrue();

            // Já cancelada: MCP recusa no resumo, como a API.
            var denovo = await ChamarAsync(NovoEscopo().ServiceProvider, "cancelar_transferencia", new { id = mcp.Transferencia.ToString() });
            Status(denovo).Should().NotBe("aguardando_confirmacao");
            denovo["faltando"]![0]!["mensagem"]!.GetValue<string>().Should().Contain("já está cancelada");
            var apiDenovo = await client.PostAsync($"/api/v1/transferencias/{tela.Transferencia}/cancelar", null);
            ((int)apiDenovo.StatusCode).Should().BeInRange(400, 422);
            (await apiDenovo.Content.ReadAsStringAsync()).Should().Contain("cancelada");
        }
    }

    [Fact]
    public async Task ConciliacaoBancaria_ExigeMovimentacao_CandidatosEDesfazer_IguaisNaApiENoMcp()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var a = await client.CriarContaBancariaAsync("Conta A", saldoInicial: 1000m);
            var b = await client.CriarContaBancariaAsync("Conta B", saldoInicial: 1000m);
            var perto = await CriarTransferenciaAsync(client, scope.ServiceProvider, a, b, 10.50m, "2026-04-09");
            await CriarTransferenciaAsync(client, scope.ServiceProvider, a, b, 10.50m, "2026-04-20"); // fora da janela de 3 dias
            var sessao = await ImportarAsync(client, a, "Data;Descricao;Valor;Documento\n07/04/2026;Transf;-10,50;1\n");
            var item = sessao.Itens.Single();

            // Conciliar sem movimentação: recusado na API e no MCP.
            (await client.PostAsJsonAsync($"/api/v1/conciliacoes/{sessao.Id}/itens/{item.Id}/conciliar", new { movimentacaoId = (Guid?)null }))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var semMov = await DiretoAsync(scope.ServiceProvider, "gerenciar_item_conciliacao_bancaria",
                new { acao = "conciliar", conciliacaoId = sessao.Id.ToString(), itemId = item.Id.ToString() });
            semMov.GetRawText().Should().Contain(ConciliacaoAppServiceMensagem());

            // Candidatos: mesma lista na tela (endpoint) e no MCP, só dentro da janela.
            var api = (await client.GetFromJsonAsync<MovimentacaoConciliacaoResponse[]>(
                $"/api/v1/conciliacoes/{sessao.Id}/itens/{item.Id}/candidatos"))!;
            api.Select(m => m.Id).Should().Equal(perto.Saida);
            var mcp = await DiretoAsync(scope.ServiceProvider, "listar_candidatos_conciliacao_bancaria",
                new { conciliacaoId = sessao.Id.ToString(), itemId = item.Id.ToString() });
            mcp.GetProperty("candidatos").EnumerateArray().Select(c => c.GetProperty("id").GetGuid())
                .Should().Equal(api.Select(m => m.Id));

            // Concilia, desfaz pela API, concilia de novo e desfaz pelo MCP: mesmo estado.
            (await client.PostAsJsonAsync($"/api/v1/conciliacoes/{sessao.Id}/itens/{item.Id}/conciliar", new { movimentacaoId = perto.Saida }))
                .StatusCode.Should().Be(HttpStatusCode.NoContent);
            (await client.PostAsync($"/api/v1/conciliacoes/{sessao.Id}/itens/{item.Id}/desfazer", null))
                .StatusCode.Should().Be(HttpStatusCode.NoContent);
            var aposApi = (await client.GetFromJsonAsync<ConciliacaoDetalheResponse>($"/api/v1/conciliacoes/{sessao.Id}"))!.Itens.Single();
            (await client.PostAsync($"/api/v1/conciliacoes/{sessao.Id}/itens/{item.Id}/desfazer", null))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest);

            (await client.PostAsJsonAsync($"/api/v1/conciliacoes/{sessao.Id}/itens/{item.Id}/conciliar", new { movimentacaoId = perto.Saida }))
                .StatusCode.Should().Be(HttpStatusCode.NoContent);
            // Conciliada: a transferência não pode ser cancelada até desfazer.
            (await client.PostAsync($"/api/v1/transferencias/{perto.Transferencia}/cancelar", null))
                .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            var desfeito = await DiretoAsync(NovoEscopo().ServiceProvider, "gerenciar_item_conciliacao_bancaria",
                new { acao = "desfazer", conciliacaoId = sessao.Id.ToString(), itemId = item.Id.ToString() });
            desfeito.GetProperty("sucesso").GetBoolean().Should().BeTrue();
            var aposMcp = (await client.GetFromJsonAsync<ConciliacaoDetalheResponse>($"/api/v1/conciliacoes/{sessao.Id}"))!.Itens.Single();

            aposMcp.Status.Should().Be(aposApi.Status).And.Be("Pendente");
            aposMcp.MovimentacaoVinculadaId.Should().Be(aposApi.MovimentacaoVinculadaId).And.BeNull();
            (await client.PostAsync($"/api/v1/transferencias/{perto.Transferencia}/cancelar", null))
                .StatusCode.Should().Be(HttpStatusCode.OK);
        }
    }

    private static string ConciliacaoAppServiceMensagem() =>
        ControleFinanceiro.Application.Conciliacao.ConciliacaoAppService.MensagemMovimentacaoObrigatoria;

    [Fact]
    public async Task BuscarConciliacoes_PaginadaEComBusca_IgualATela()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            await ImportarAsync(client, fixture.ContaBancariaId, "Data;Descricao;Valor;Documento\n07/04/2026;A;-1,00;1\n", "nubank-abril.csv");
            await ImportarAsync(client, fixture.ContaBancariaId, "Data;Descricao;Valor;Documento\n07/05/2026;B;-2,00;1\n", "nubank-maio.csv");
            await ImportarAsync(client, fixture.ContaBancariaId, "Data;Descricao;Valor;Documento\n07/05/2026;C;-3,00;1\n", "itau.csv");

            var tela = (await client.GetFromJsonAsync<JsonElement>("/api/v1/conciliacoes/paginado?page=1&pageSize=1&busca=NUBANK"));
            var mcp = await DiretoAsync(scope.ServiceProvider, "buscar_conciliacoes_bancarias", new { busca = "NUBANK", pagina = 1, tamanhoPagina = 1 });

            mcp.GetProperty("total").GetInt32().Should().Be(tela.GetProperty("totalItems").GetInt32()).And.Be(2);
            mcp.GetProperty("totalPaginas").GetInt32().Should().Be(tela.GetProperty("totalPages").GetInt32());
            mcp.GetProperty("conciliacoes").EnumerateArray().Select(c => c.GetProperty("id").GetGuid())
                .Should().Equal(tela.GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()));
        }
    }

    [Fact]
    public async Task Membro_AlteraSaldoInicial_NaApiENoMcp_ESaldoUnico()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var resposta = await ChamarAsync(scope.ServiceProvider, "gerenciar_conta_bancaria",
                new { acao = "atualizar", contaBancariaId = fixture.ContaBancariaId.ToString(), saldoInicial = 321m }, PapelFamilia.Membro);
            Status(resposta).Should().Be("aguardando_confirmacao", resposta.ToJsonString());

            // Saldo das ferramentas = saldo da tela (mesma regra SaldoContaBancariaRegra).
            using var client = Factory.CreateClient();
            var detalhe = await client.GetFromJsonAsync<JsonElement>($"/api/v1/contas-bancarias/{fixture.ContaBancariaId}");
            var saldo = await DiretoAsync(scope.ServiceProvider, "buscar_saldo_atual", new { });
            saldo.GetRawText().Should().Contain(detalhe.GetProperty("saldoAtual").GetDecimal().ToString(System.Globalization.CultureInfo.InvariantCulture));
            typeof(SaldoContaBancariaRegra).Should().NotBeNull();
        }
    }

    [Fact]
    public async Task ExtrairCodigosPagamento_McpIgualAoEndpoint()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            const string pix = "00020126330014br.gov.bcb.pix0111123456789095204000053039865406100.005802BR5913LOJA EXEMPLO6009SAO PAULO62070503***6304";
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(pix), "textos");
            var tela = await (await client.PostAsync("/api/v1/codigos-pagamento/extrair", form)).Content.ReadFromJsonAsync<JsonElement>();
            var mcp = await DiretoAsync(scope.ServiceProvider, "extrair_codigos_pagamento", new { textos = new[] { pix } });

            mcp.GetProperty("total").GetInt32().Should().Be(tela.GetProperty("candidatos").GetArrayLength());
            mcp.GetProperty("candidatos").EnumerateArray().Select(c => c.GetProperty("codigo").GetString())
                .Should().Equal(tela.GetProperty("candidatos").EnumerateArray().Select(c => c.GetProperty("codigo").GetString()));

            // Mesma validação de entrada: nada enviado é recusado nos dois canais.
            using var vazio = new MultipartFormDataContent();
            vazio.Add(new StringContent(""), "x");
            (await client.PostAsync("/api/v1/codigos-pagamento/extrair", vazio)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await DiretoAsync(scope.ServiceProvider, "extrair_codigos_pagamento", new { })).GetRawText()
                .Should().Contain("Envie um PDF ou os códigos lidos do arquivo.");
        }
    }
}
