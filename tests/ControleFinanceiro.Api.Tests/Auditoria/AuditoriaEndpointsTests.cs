using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Contracts.Auditoria;
using ControleFinanceiro.Contracts.Auth;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.SharedKernel.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Auditoria;

/// <summary>
/// Histórico genérico (GET /api/v1/auditoria/{tipo}/{id}) e consulta geral (GET /api/v1/auditoria):
/// origem gravada, nomes resolvidos, ordem (mais recente primeiro) e autorização por família e papel.
/// </summary>
public sealed class AuditoriaEndpointsTests
{
    private static async Task<Guid> CriarPessoaAsync(HttpClient cliente, string nome)
    {
        var resposta = await cliente.PostAsJsonAsync("/api/v1/pessoas",
            new { nome, tipoPessoa = "Fisica" });
        resposta.StatusCode.Should().Be(HttpStatusCode.Created, await resposta.Content.ReadAsStringAsync());
        return (await resposta.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
    }

    [Fact]
    public async Task HistoricoDePessoa_MostraOrigemTela_AutorPeloNome_ReferenciaPeloNome_EMaisRecentePrimeiro()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (admin, sessao) = await host.EntrarAsync("ana");
        var fixture = await FinancialFixtureSeed.CreateAsync(admin);
        var pessoaId = await CriarPessoaAsync(admin, "Fornecedor Auditado");

        var atualizar = await admin.PutAsJsonAsync($"/api/v1/pessoas/{pessoaId}", new
        {
            nome = "Fornecedor Auditado",
            tipoPessoa = "Fisica",
            telefone = (string?)null,
            observacao = "Agora com categoria",
            ehPagador = true,
            ehRecebedor = true,
            contaGerencialDespesaId = fixture.ContaGerencialDespesaId
        });
        atualizar.StatusCode.Should().Be(HttpStatusCode.OK, await atualizar.Content.ReadAsStringAsync());

        var historico = (await admin.GetFromJsonAsync<List<AuditoriaEntradaResponse>>($"/api/v1/auditoria/pessoas/{pessoaId}"))!;

        historico.Should().HaveCountGreaterThanOrEqualTo(2);
        historico.Should().BeInDescendingOrder(h => h.OcorreuEmUtc);
        historico.Last().Acao.Should().Be("Criação");
        historico.Should().AllSatisfy(h =>
        {
            h.Origem.Should().Be(OrigemAuditoria.Tela);
            h.OrigemRotulo.Should().Be("Tela");
            h.RealizadoPor.Should().Be(sessao.Usuario.Nome);
            h.TipoEntidade.Should().Be("pessoas");
            h.EntidadeDescricao.Should().Be("Fornecedor Auditado");
        });

        var edicao = historico.First(h => h.Acao == "Edição");
        var categoria = edicao.Alteracoes.Single(a => a.Campo == "Categoria de despesa padrão");
        categoria.Antes.Should().BeNull();
        categoria.Depois.Should().NotBeNullOrWhiteSpace();
        Guid.TryParse(categoria.Depois, out _).Should().BeFalse("referências aparecem pelo nome, nunca pelo id");
        // Observação de pessoa é dado protegido (LGPD): aparece só que mudou.
        edicao.Alteracoes.Should().Contain(a => a.Campo == "Observações" && a.Depois == "alterado (dado protegido)");
    }

    [Fact]
    public async Task HistoricoPaginado_DevolvePaginasETotal_EValidaTipo()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (admin, _) = await host.EntrarAsync("ana");
        var pessoaId = await CriarPessoaAsync(admin, "Pessoa Paginada");
        for (var i = 0; i < 3; i++)
        {
            var r = await admin.PutAsJsonAsync($"/api/v1/pessoas/{pessoaId}", new
            {
                nome = $"Pessoa Paginada {i}",
                tipoPessoa = "Fisica",
                ehPagador = true,
                ehRecebedor = true
            });
            r.StatusCode.Should().Be(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        }

        var completo = (await admin.GetFromJsonAsync<List<AuditoriaEntradaResponse>>($"/api/v1/auditoria/pessoas/{pessoaId}"))!;
        completo.Should().HaveCount(4);

        var p1 = (await admin.GetFromJsonAsync<AuditoriaListResponse>($"/api/v1/auditoria/pessoas/{pessoaId}/paginado?page=1&pageSize=3"))!;
        p1.TotalItems.Should().Be(4);
        p1.TotalPages.Should().Be(2);
        p1.Items.Select(i => i.Id).Should().Equal(completo.Take(3).Select(i => i.Id));

        var p2 = (await admin.GetFromJsonAsync<AuditoriaListResponse>($"/api/v1/auditoria/pessoas/{pessoaId}/paginado?page=2&pageSize=3"))!;
        p2.Items.Select(i => i.Id).Should().Equal(completo.Skip(3).Select(i => i.Id));

        var padrao = (await admin.GetFromJsonAsync<AuditoriaListResponse>($"/api/v1/auditoria/pessoas/{pessoaId}/paginado?page=0&pageSize=0"))!;
        padrao.Page.Should().Be(1);
        padrao.PageSize.Should().Be(1);

        var invalido = await admin.GetAsync($"/api/v1/auditoria/nada/{pessoaId}/paginado");
        invalido.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ConsultaGeral_SoAdministrador_FiltraEPagina_EMembroVeHistorico()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (admin, sessao) = await host.EntrarAsync("ana");
        var familiaId = sessao.Usuario.Familia.Id;
        var (membro, _) = await host.EntrarNaFamiliaAsync(admin, familiaId, "bia", "Membro");
        var pessoaId = await CriarPessoaAsync(admin, "Pessoa Um");
        await CriarPessoaAsync(admin, "Pessoa Dois");

        (await membro.GetAsync("/api/v1/auditoria")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await membro.GetAsync("/api/v1/auditoria/opcoes")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var historicoMembro = await membro.GetAsync($"/api/v1/auditoria/pessoas/{pessoaId}");
        historicoMembro.StatusCode.Should().Be(HttpStatusCode.OK);
        (await historicoMembro.Content.ReadFromJsonAsync<List<AuditoriaEntradaResponse>>())!.Should().NotBeEmpty();

        var pagina = (await admin.GetFromJsonAsync<AuditoriaListResponse>("/api/v1/auditoria?tipo=pessoas&acao=criacao&pageSize=1"))!;
        pagina.TotalItems.Should().BeGreaterThanOrEqualTo(2);
        pagina.Items.Should().ContainSingle();
        pagina.TotalPages.Should().Be(pagina.TotalItems);
        pagina.Items[0].EntidadeDescricao.Should().Be("Pessoa Dois", "a mais recente vem primeiro");

        var opcoes = (await admin.GetFromJsonAsync<AuditoriaOpcoesResponse>("/api/v1/auditoria/opcoes"))!;
        opcoes.TiposEntidade.Should().Contain(t => t.Codigo == "faturas");
        opcoes.Origens.Should().Contain(o => o.Codigo == OrigemAuditoria.Mcp);
        var autorAdmin = opcoes.Autores.Single(a => a.Id == sessao.Usuario.Id);

        var doAdmin = (await admin.GetFromJsonAsync<AuditoriaListResponse>($"/api/v1/auditoria?autorId={autorAdmin.Id}&origem=Tela"))!;
        doAdmin.TotalItems.Should().BeGreaterThan(0);
        doAdmin.Items.Should().AllSatisfy(i => i.RealizadoPor.Should().Be(sessao.Usuario.Nome));

        var futuro = DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd");
        (await admin.GetFromJsonAsync<AuditoriaListResponse>($"/api/v1/auditoria?de={futuro}"))!.TotalItems.Should().Be(0);
        (await admin.GetFromJsonAsync<AuditoriaListResponse>("/api/v1/auditoria?origem=Mcp"))!.TotalItems.Should().Be(0);
        (await admin.GetAsync("/api/v1/auditoria?origem=Inventada")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await admin.GetAsync("/api/v1/auditoria/inexistente/" + pessoaId)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task OutraFamilia_NaoVeHistoricoNemConsultaGeral()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (ana, _) = await host.EntrarAsync("ana");
        var (pedro, _) = await host.EntrarAsync("pedro");
        var pessoaId = await CriarPessoaAsync(ana, "Segredo da Ana");

        var historico = (await pedro.GetFromJsonAsync<List<AuditoriaEntradaResponse>>($"/api/v1/auditoria/pessoas/{pessoaId}"))!;
        historico.Should().BeEmpty();

        var corpo = await pedro.GetStringAsync("/api/v1/auditoria?pageSize=100");
        corpo.Should().NotContain(pessoaId.ToString()).And.NotContain("Segredo da Ana");
    }

    [Fact]
    public async Task OrigemExplicita_DeJob_EGravadaEExibidaComoRecorrenciaAutomatica()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (admin, sessao) = await host.EntrarAsync("ana");
        var familiaId = sessao.Usuario.Familia.Id;
        var pessoaId = await CriarPessoaAsync(admin, "Pessoa do Job");

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.DefinirWorkspaceCorrente(familiaId);
            db.DefinirOrigemAuditoria(OrigemAuditoria.Recorrencia);
            var pessoa = await db.Pessoas.SingleAsync(p => p.Id == pessoaId);
            pessoa.Inativar();
            await db.SaveChangesAsync();

            var gravada = await db.AuditTrailEntries.AsNoTracking()
                .Where(e => e.EntityId == pessoaId && e.Action == "Updated")
                .SingleAsync();
            gravada.Origem.Should().Be(OrigemAuditoria.Recorrencia);
            gravada.FamiliaId.Should().Be(familiaId);
        }

        var historico = (await admin.GetFromJsonAsync<List<AuditoriaEntradaResponse>>($"/api/v1/auditoria/pessoas/{pessoaId}"))!;
        var inativacao = historico.First();
        inativacao.Acao.Should().Be("Inativação");
        inativacao.OrigemRotulo.Should().Be("Recorrência automática");
        inativacao.RealizadoPor.Should().Be("Recorrência automática");
        inativacao.Alteracoes.Should().Contain(a => a.Campo == "Ativo" && a.Antes == "Sim" && a.Depois == "Não");
    }

    [Fact]
    public void OrigemDesconhecida_NaoPodeSerDefinida()
    {
        var acao = () => new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().Options).DefinirOrigemAuditoria("Qualquer");
        acao.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task Mcp_BuscarHistoricoEBuscarAuditoria_DevolvemNomes_EAuditoriaExigeAdministrador()
    {
        await using var host = await HostVariasFamilias.CriarAsync();
        var (admin, sessao) = await host.EntrarAsync("ana");
        var familiaId = sessao.Usuario.Familia.Id;
        var pessoaId = await CriarPessoaAsync(admin, "Pessoa via MCP");

        var chave = await admin.PostAsJsonAsync("/api/v1/api-keys", new CriarApiKeyRequest("Agente", null, null));
        chave.StatusCode.Should().Be(HttpStatusCode.Created);
        using var agente = host.ClienteCom((await chave.Content.ReadFromJsonAsync<ApiKeyCriadaResponse>())!.Key);

        var historico = await ChamarMcpAsync(agente, "buscar_historico", new { tipo = "pessoas", id = "Pessoa via MCP" });
        historico["isError"]!.GetValue<bool>().Should().BeFalse(historico.ToJsonString());
        var entradas = historico["structuredContent"]!["historico"]!.AsArray();
        entradas.Should().NotBeEmpty();
        entradas[0]!["autor"]!.GetValue<string>().Should().Be(sessao.Usuario.Nome);
        entradas[0]!["origem"]!.GetValue<string>().Should().Be("Tela");

        var auditoria = await ChamarMcpAsync(agente, "buscar_auditoria", new { tipo = "pessoas", limite = 5 });
        auditoria["isError"]!.GetValue<bool>().Should().BeFalse(auditoria.ToJsonString());
        auditoria["structuredContent"]!["total"]!.GetValue<int>().Should().BeGreaterThan(0);
        auditoria.ToJsonString().Should().NotContain(sessao.Usuario.Id.ToString());

        var (_, sessaoMembro) = await host.EntrarNaFamiliaAsync(admin, familiaId, "bia", "Membro");
        using var membro = host.ClienteCom(sessaoMembro.AccessToken);
        var negado = await ChamarMcpAsync(membro, "buscar_auditoria", new { });
        negado["isError"]!.GetValue<bool>().Should().BeTrue();
        var permitido = await ChamarMcpAsync(membro, "buscar_historico", new { tipo = "pessoas", id = pessoaId.ToString() });
        permitido["isError"]!.GetValue<bool>().Should().BeFalse(permitido.ToJsonString());
    }

    private static async Task<JsonNode> ChamarMcpAsync(HttpClient cliente, string ferramenta, object argumentos)
    {
        var corpo = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "tools/call",
            ["params"] = new JsonObject
            {
                ["name"] = ferramenta,
                ["arguments"] = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(argumentos))
            }
        }.ToJsonString();
        var resposta = await cliente.PostAsync("/api/v1/mcp", new StringContent(corpo, Encoding.UTF8, "application/json"));
        var texto = await resposta.Content.ReadAsStringAsync();
        resposta.StatusCode.Should().Be(HttpStatusCode.OK, texto);
        return JsonNode.Parse(texto)!["result"]!;
    }
}
