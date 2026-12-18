using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.FinanceAI.Agente;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Cadastros.Pessoas;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Auditoria;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Conciliacao;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Cadastros;

/// <summary>
/// Pessoa avulsa: criação/reaproveitamento por nome normalizado (tela, MCP e importação), fora da
/// lista e das opções mas na busca, promoção, mesclagem com contagens, sugestão de promover,
/// promoção automática pela recorrência, candidatas a arquivar e auditoria.
/// </summary>
public sealed class PessoaAvulsaTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private static readonly DateOnly Hoje = DateOnly.FromDateTime(DateTime.UtcNow);

    private static async Task<PessoaAvulsaResponse> UsarAvulsaAsync(HttpClient client, string nome, bool comoPagador = false)
    {
        var resposta = await client.PostAsJsonAsync("/api/v1/pessoas/avulsas",
            new { nome, comoPagador, comoRecebedor = !comoPagador });
        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        return (await resposta.Content.ReadFromJsonAsync<PessoaAvulsaResponse>(JsonApi))!;
    }

    private static readonly JsonSerializerOptions JsonApi = CriarJsonApi();

    private static JsonSerializerOptions CriarJsonApi()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        o.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        return o;
    }

    private static async Task<Guid> CriarContaPagarAsync(
        HttpClient client, FinancialFixtureSeed.FixtureIds f, Guid recebedorId, DateOnly? data = null, object? recorrencia = null)
    {
        var emissao = data ?? Hoje;
        var resposta = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
        {
            dataEmissao = emissao,
            recebedorId,
            pagadorId = recorrencia is null ? (Guid?)null : f.MembroId,
            dataVencimento = emissao.AddDays(5),
            formaPagamentoId = f.FormaPagamentoManualId,
            valorOriginal = 10m,
            quantidadeParcelas = 1,
            descricao = "Compra avulsa",
            rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 10m } },
            recorrencia,
            // Contas iguais de propósito (contagem de contas da avulsa): confirma o aviso de duplicata.
            criarMesmoAssim = true
        });
        resposta.StatusCode.Should().Be(HttpStatusCode.Created, await resposta.Content.ReadAsStringAsync());
        return (await resposta.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
    }

    private async Task<Pessoa> PessoaAsync(Guid id, bool incluirLixeira = false)
    {
        await using var escopo = NovoEscopo();
        var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
        var consulta = db.Pessoas.AsNoTracking();
        if (incluirLixeira)
            consulta = consulta.IgnoreQueryFilters().Where(p => p.FamiliaId != Guid.Empty);
        return await consulta.SingleAsync(p => p.Id == id);
    }

    [Fact]
    public async Task UsarAvulsa_CriaUmaVez_EReaproveitaPeloNomeNormalizado_ECadastradaDeMesmoNome()
    {
        await PrepararAsync();
        using var client = Factory.CreateClient();

        var primeira = await UsarAvulsaAsync(client, "Padaria do Zé");
        primeira.Criada.Should().BeTrue();
        primeira.Status.Should().Be(PessoaStatus.Avulsa);

        var mesma = await UsarAvulsaAsync(client, "  PADARIA   do  ze ");
        mesma.Id.Should().Be(primeira.Id);
        mesma.Criada.Should().BeFalse();

        // Reaproveitada como pagador: ganha o papel sem virar outra pessoa.
        var comoPagador = await UsarAvulsaAsync(client, "padaria do zé", comoPagador: true);
        comoPagador.Id.Should().Be(primeira.Id);
        (await PessoaAsync(primeira.Id)).EhPagador.Should().BeTrue();

        // Nome de uma cadastrada: devolve a cadastrada, sem criar avulsa.
        var cadastrada = await UsarAvulsaAsync(client, "fornecedor fase 3");
        cadastrada.Status.Should().Be(PessoaStatus.Cadastrada);
        cadastrada.Criada.Should().BeFalse();

        (await client.PostAsJsonAsync("/api/v1/pessoas/avulsas", new { nome = " " }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Lista_EscondeAvulsasNoCadastro_MostraNaBuscaENoFiltro_EContaNoResumo()
    {
        await PrepararAsync();
        using var client = Factory.CreateClient();
        var avulsa = await UsarAvulsaAsync(client, "Chaveiro Avulso");

        var cadastro = (await client.GetFromJsonAsync<PessoaListResponse>("/api/v1/pessoas?incluirAvulsas=false&pageSize=100", JsonApi))!;
        cadastro.Items.Should().NotContain(p => p.Id == avulsa.Id);

        var filtro = (await client.GetFromJsonAsync<PessoaListResponse>("/api/v1/pessoas?status=Avulsa&incluirAvulsas=false", JsonApi))!;
        filtro.Items.Should().ContainSingle(p => p.Id == avulsa.Id && p.Status == PessoaStatus.Avulsa);

        // Compatibilidade: sem o parâmetro, a lista continua completa (combos marcam a avulsa).
        var todas = (await client.GetFromJsonAsync<PessoaListResponse>("/api/v1/pessoas?search=chaveiro", JsonApi))!;
        todas.Items.Should().ContainSingle(p => p.Id == avulsa.Id && p.Status == PessoaStatus.Avulsa);
        todas.Summary.Avulsas.Should().Be(1);

        var ordenada = await client.GetAsync("/api/v1/pessoas?sortBy=status&sortDirection=Desc");
        ordenada.StatusCode.Should().Be(HttpStatusCode.OK);

        // MCP: sem busca, fora; com busca, marcada como avulsa.
        var (scope, _) = (NovoEscopo(), 0);
        await using (scope)
        {
            var semBusca = await ChamarAsync(scope.ServiceProvider, "listar_pessoas", new { });
            semBusca["pessoas"]!.AsArray().Should().NotContain(p => p!["id"]!.GetValue<Guid>() == avulsa.Id);
            var comBusca = await ChamarAsync(scope.ServiceProvider, "listar_pessoas", new { nome = "Chaveiro" });
            var item = comBusca["pessoas"]!.AsArray().Single()!;
            item["status"]!.GetValue<string>().Should().Be("avulsa");
            item["avulsa"]!.GetValue<bool>().Should().BeTrue();
            var porStatus = await ChamarAsync(scope.ServiceProvider, "listar_pessoas", new { status = "avulsa" });
            porStatus["total"]!.GetValue<int>().Should().Be(1);
        }
    }

    [Fact]
    public async Task Promover_MantemIdEVinculos_EApareceNaAuditoria()
    {
        var (_, f) = await PrepararAsync();
        using var client = Factory.CreateClient();
        var avulsa = await UsarAvulsaAsync(client, "Encanador Avulso");
        var contaId = await CriarContaPagarAsync(client, f, avulsa.Id);

        var resposta = await client.PostAsync($"/api/v1/pessoas/{avulsa.Id}/promover", null);
        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        var detalhe = (await resposta.Content.ReadFromJsonAsync<PessoaDetalheResponse>(JsonApi))!;
        detalhe.Id.Should().Be(avulsa.Id);
        detalhe.Status.Should().Be(PessoaStatus.Cadastrada);

        await using (var escopo = NovoEscopo())
        {
            var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == contaId)).RecebedorId.Should().Be(avulsa.Id);
        }

        var historico = (await client.GetFromJsonAsync<List<AuditoriaEntradaResponse>>($"/api/v1/auditoria/pessoas/{avulsa.Id}"))!;
        historico.SelectMany(h => h.Alteracoes)
            .Should().Contain(a => a.Campo == "Situação do cadastro" && a.Antes == "Avulsa" && a.Depois == "Cadastrada");

        (await client.PostAsync($"/api/v1/pessoas/{Guid.NewGuid()}/promover", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Arquivada não se promove.
        (await client.PatchAsync($"/api/v1/pessoas/{avulsa.Id}/inativar", null)).EnsureSuccessStatusCode();
        (await client.PostAsync($"/api/v1/pessoas/{avulsa.Id}/promover", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Mesclar_SimulaContagens_DepoisMoveVinculosEMandaAvulsaParaLixeira()
    {
        var (_, f) = await PrepararAsync();
        using var client = Factory.CreateClient();
        var avulsa = await UsarAvulsaAsync(client, "fornecedor fase três");
        var contaId = await CriarContaPagarAsync(client, f, avulsa.Id);

        Guid memoriaId;
        await using (var escopo = NovoEscopo())
        {
            var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var memoria = MemoriaEstabelecimento.Criar(f.CartaoId, "FORNEC3");
            memoria.AplicarDecisao(new Dictionary<string, string> { ["recebedorId"] = $"\"{avulsa.Id}\"" });
            db.MemoriasEstabelecimento.Add(memoria);
            await db.SaveChangesAsync();
            memoriaId = memoria.Id;
        }

        var simulado = await client.PostAsJsonAsync($"/api/v1/pessoas/{avulsa.Id}/mesclar?simular=true", new { destinoId = f.RecebedorId });
        simulado.StatusCode.Should().Be(HttpStatusCode.OK, await simulado.Content.ReadAsStringAsync());
        var previa = (await simulado.Content.ReadFromJsonAsync<MesclagemPessoaResponse>(JsonApi))!;
        previa.Simulado.Should().BeTrue();
        previa.ContasPagar.Should().Be(1);
        previa.MemoriasEstabelecimento.Should().Be(1);
        previa.Total.Should().Be(2);
        (await PessoaAsync(avulsa.Id)).Status.Should().Be(StatusPessoa.Avulsa, "a simulação não grava");

        var executado = await client.PostAsJsonAsync($"/api/v1/pessoas/{avulsa.Id}/mesclar", new { destinoId = f.RecebedorId });
        executado.StatusCode.Should().Be(HttpStatusCode.OK, await executado.Content.ReadAsStringAsync());

        await using (var escopo = NovoEscopo())
        {
            var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == contaId)).RecebedorId.Should().Be(f.RecebedorId);
            (await db.MemoriasEstabelecimento.AsNoTracking().SingleAsync(m => m.Id == memoriaId)).PreferenciasJson
                .Should().Contain(f.RecebedorId.ToString()).And.NotContain(avulsa.Id.ToString());
            (await db.Pessoas.AsNoTracking().AnyAsync(p => p.Id == avulsa.Id)).Should().BeFalse("a avulsa vai para a lixeira");
        }

        // Destino igual ou inexistente: recusado (origem cadastrada é aceita: junção de cadastro duplicado).
        var outra = await UsarAvulsaAsync(client, "Outra Avulsa");
        (await client.PostAsJsonAsync($"/api/v1/pessoas/{outra.Id}/mesclar", new { destinoId = outra.Id }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.PostAsJsonAsync($"/api/v1/pessoas/{outra.Id}/mesclar", new { destinoId = Guid.NewGuid() }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.PostAsJsonAsync($"/api/v1/pessoas/{Guid.NewGuid()}/mesclar", new { destinoId = outra.Id }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Mesclar_PeloMcp_MostraPreviaComContagensAntesDeConfirmar()
    {
        var (scope, f) = await PrepararAsync();
        await using var _s = scope;
        using var client = Factory.CreateClient();
        var avulsa = await UsarAvulsaAsync(client, "Mercadinho Avulso");
        await CriarContaPagarAsync(client, f, avulsa.Id);
        await CriarContaPagarAsync(client, f, avulsa.Id);

        var argumentos = new { acao = "mesclar", pessoaId = avulsa.Id.ToString(), destinoPessoaId = "Fornecedor Fase 3" };
        var resumo = await ChamarAsync(scope.ServiceProvider, "gerenciar_pessoa", argumentos);
        Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
        resumo["previa"]!.GetValue<string>().Should().Contain("2 conta(s) a pagar").And.Contain("Fornecedor Fase 3");
        (await PessoaAsync(avulsa.Id)).Status.Should().Be(StatusPessoa.Avulsa, "nada é gravado antes do sim");

        var comCodigo = JsonSerializer.SerializeToNode(argumentos)!.AsObject();
        comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
        var feito = await ChamarAsync(scope.ServiceProvider, "gerenciar_pessoa", comCodigo.ToJsonString());
        feito["sucesso"]!.GetValue<bool>().Should().BeTrue(feito.ToJsonString());

        await using var escopo = NovoEscopo();
        var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.ContasPagar.AsNoTracking().CountAsync(c => c.RecebedorId == f.RecebedorId)).Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task GerenciarPessoa_PromoverArquivarEDispensarPeloMcp()
    {
        var (scope, _) = await PrepararAsync();
        await using var _s = scope;
        using var client = Factory.CreateClient();
        var avulsa = await UsarAvulsaAsync(client, "Jardineiro Avulso");
        var outra = await UsarAvulsaAsync(client, "Pintor Avulso");

        var dispensa = await ConfirmarGenericoAsync(scope.ServiceProvider, "gerenciar_pessoa",
            new { acao = "dispensar_sugestao", pessoaId = outra.Id.ToString() });
        dispensa["sucesso"]!.GetValue<bool>().Should().BeTrue(dispensa.ToJsonString());
        (await PessoaAsync(outra.Id)).SugestaoPromocaoDispensadaEmUtc.Should().NotBeNull();

        var promovida = await ConfirmarGenericoAsync(scope.ServiceProvider, "gerenciar_pessoa",
            new { acao = "promover", pessoaId = "Jardineiro Avulso" });
        promovida["sucesso"]!.GetValue<bool>().Should().BeTrue(promovida.ToJsonString());
        (await PessoaAsync(avulsa.Id)).Status.Should().Be(StatusPessoa.Cadastrada);

        var arquivada = await ConfirmarGenericoAsync(scope.ServiceProvider, "gerenciar_pessoa",
            new { acao = "arquivar", pessoaId = avulsa.Id.ToString() });
        arquivada["sucesso"]!.GetValue<bool>().Should().BeTrue(arquivada.ToJsonString());
        var pessoa = await PessoaAsync(avulsa.Id);
        pessoa.Status.Should().Be(StatusPessoa.Arquivada);
        pessoa.Ativo.Should().BeFalse();

        // Dispensar cadastrada é recusado já na prévia.
        var recusa = await ChamarAsync(scope.ServiceProvider, "gerenciar_pessoa",
            new { acao = "dispensar_sugestao", pessoaId = "Fornecedor Fase 3" });
        Status(recusa).Should().NotBe("aguardando_confirmacao", recusa.ToJsonString());
    }

    [Fact]
    public async Task Sugestao_AposTresContas_SomeAoDispensar_NaoVoltaSemNovasContas()
    {
        var (_, f) = await PrepararAsync();
        using var client = Factory.CreateClient();
        var avulsa = await UsarAvulsaAsync(client, "Feirante Avulso");
        await CriarContaPagarAsync(client, f, avulsa.Id);
        await CriarContaPagarAsync(client, f, avulsa.Id);

        (await client.GetFromJsonAsync<List<SugestaoPromocaoPessoaResponse>>("/api/v1/pessoas/sugestoes-promocao", JsonApi))!
            .Should().NotContain(s => s.Id == avulsa.Id, "só 2 contas");

        await CriarContaPagarAsync(client, f, avulsa.Id);
        var sugestoes = (await client.GetFromJsonAsync<List<SugestaoPromocaoPessoaResponse>>("/api/v1/pessoas/sugestoes-promocao", JsonApi))!;
        sugestoes.Should().ContainSingle(s => s.Id == avulsa.Id && s.ContasUltimos90Dias == 3 && s.TotalContas == 3);

        (await client.PostAsync($"/api/v1/pessoas/{avulsa.Id}/sugestao-promocao/dispensar", null))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await PessoaAsync(avulsa.Id)).ContasNaDispensaSugestao.Should().Be(3);

        // 3 contas novas, mas ainda dentro dos 90 dias: continua dispensada.
        for (var i = 0; i < 3; i++)
            await CriarContaPagarAsync(client, f, avulsa.Id);
        (await client.GetFromJsonAsync<List<SugestaoPromocaoPessoaResponse>>("/api/v1/pessoas/sugestoes-promocao", JsonApi))!
            .Should().NotContain(s => s.Id == avulsa.Id);

        (await client.PostAsync($"/api/v1/pessoas/{Guid.NewGuid()}/sugestao-promocao/dispensar", null))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PostAsync($"/api/v1/pessoas/{f.RecebedorId}/sugestao-promocao/dispensar", null))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await using var escopo = NovoEscopo();
        var mcp = await ChamarAsync(escopo.ServiceProvider, "listar_pessoas", new { modo = "sugestoes_promocao" });
        mcp["total"]!.GetValue<int>().Should().Be(0);
    }

    [Fact]
    public async Task Recorrencia_ComAvulsa_PromoveAutomaticamente_NaTelaENoMcpComAviso()
    {
        var (scope, f) = await PrepararAsync();
        await using var _s = scope;
        using var client = Factory.CreateClient();
        var avulsa = await UsarAvulsaAsync(client, "Diarista Avulsa");
        await CriarContaPagarAsync(client, f, avulsa.Id, Hoje, new
        {
            tipoPeriodicidade = "Mensal", tipoDia = "DiaFixo", diaOrdemMensal = Math.Min(Hoje.AddDays(5).Day, 28),
            dataInicio = Hoje.AddDays(5), permiteEdicaoOcorrenciaIndividual = true
        });
        (await PessoaAsync(avulsa.Id)).Status.Should().Be(StatusPessoa.Cadastrada);

        var argumentos = new
        {
            descricao = "Academia",
            valor = 99,
            recebedorNome = "Academia Avulsa Nova",
            categoria = "Despesa Operacional",
            formaPagamento = "Pix manual",
            pagador = "Membro Fase 3",
            recorrente = true
        };
        var resumo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", argumentos);
        resumo["avisos"]!.AsArray().Select(a => a!.GetValue<string>()).Should().Contain(a => a.Contains("será promovida a cadastrada"));
        var concluido = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", argumentos);
        concluido.ToJsonString().Should().Contain("pessoaPromovida").And.Contain("Academia Avulsa Nova");

        await using var escopo = NovoEscopo();
        var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.Pessoas.AsNoTracking().SingleAsync(p => p.Nome == "Academia Avulsa Nova")).Status.Should().Be(StatusPessoa.Cadastrada);
    }

    [Fact]
    public async Task CriarLancamento_PeloMcp_ComRecebedorNomeNovo_CriaAvulsa_EReaproveitaDepois()
    {
        var (scope, _) = await PrepararAsync();
        await using var _s = scope;

        object Args(string nome) => new
        {
            descricao = "Conserto",
            valor = 60,
            recebedorNome = nome,
            categoria = "Despesa Operacional",
            formaPagamento = "Pix manual",
            // A segunda conta é igual à primeira de propósito (mesma pessoa reaproveitada).
            criarMesmoAssim = true
        };

        var resumo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", Args("Bicicletaria do Jorge"));
        resumo["avisos"]!.AsArray().Select(a => a!.GetValue<string>()).Should().Contain(a => a.Contains("pessoa avulsa"));
        var primeiro = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", Args("Bicicletaria do Jorge"));
        primeiro.ToJsonString().Should().Contain("recebedorAvulsa");
        await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", Args("BICICLETARIA DO JORGE"));

        await using var escopo = NovoEscopo();
        var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
        var pessoas = await db.Pessoas.AsNoTracking().Where(p => p.Nome.ToLower() == "bicicletaria do jorge").ToListAsync();
        pessoas.Should().ContainSingle().Which.Status.Should().Be(StatusPessoa.Avulsa);
        (await db.ContasPagar.AsNoTracking().CountAsync(c => c.RecebedorId == pessoas[0].Id)).Should().Be(2);
    }

    [Fact]
    public async Task CriarRecebimento_PeloMcp_ComPagadorNomeNovo_CriaAvulsaPagadora()
    {
        var (scope, _) = await PrepararAsync();
        await using var _s = scope;
        var argumentos = new
        {
            descricao = "Venda do sofá",
            valor = 400,
            pagadorNome = "Vizinho do 302",
            categoria = "Receita de Servicos",
            formaPagamento = "Pix manual"
        };
        await ConfirmarAsync(scope.ServiceProvider, "criar_recebimento", argumentos);

        await using var escopo = NovoEscopo();
        var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
        var pessoa = await db.Pessoas.AsNoTracking().SingleAsync(p => p.Nome == "Vizinho do 302");
        pessoa.Status.Should().Be(StatusPessoa.Avulsa);
        pessoa.EhPagador.Should().BeTrue();
    }

    [Fact]
    public async Task ImportacaoFatura_PeloMcp_RecebedorNovoViraAvulsa_NuncaCadastrada()
    {
        var (scope, _) = await PrepararAsync();
        await using var _s = scope;
        var data = DateOnly.Parse(DateTime.UtcNow.AddMonths(2).ToString("yyyy-MM-05"));
        var vencimento = new DateOnly(data.Year, data.Month, 20);
        var resposta = await ConfirmarGenericoAsync(scope.ServiceProvider, "confirmar_importacao_fatura", new
        {
            cartaoNome = "Cartao Fase 3",
            dataVencimentoFatura = vencimento.ToString("dd/MM/yyyy"),
            itens = new[]
            {
                new
                {
                    dataTransacao = data.ToString("dd/MM/yyyy"),
                    descricao = "LOJA NOVA XYZ",
                    valor = 50m,
                    recebedorNome = "Loja Nova Xyz",
                    pagadorNome = "Cliente Fase 3",
                    rateios = new[] { new { contaGerencialNome = "Despesa Operacional", valor = 50m } }
                }
            }
        });
        resposta["criadas"]!.GetValue<int>().Should().Be(1, resposta.ToJsonString());

        await using var escopo = NovoEscopo();
        var db = escopo.ServiceProvider.GetRequiredService<IAppDbContext>();
        (await db.Pessoas.AsNoTracking().SingleAsync(p => p.Nome == "Loja Nova Xyz")).Status.Should().Be(StatusPessoa.Avulsa);
    }

    [Fact]
    public async Task CandidatasArquivamento_SoSemUsoSemPixSemRecorrenciaEForaDaFamilia_EArquivaEmLote()
    {
        var (_, f) = await PrepararAsync();
        using var client = Factory.CreateClient();

        async Task<Guid> CriarAsync(string nome, object? chavesPix = null, bool membro = false)
        {
            var r = await client.PostAsJsonAsync("/api/v1/pessoas", new
            {
                nome, tipoPessoa = "Juridica", chavesPix, ehPagador = membro, ehRecebedor = true
            });
            r.StatusCode.Should().Be(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
            return (await r.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
        }

        var semUso = await CriarAsync("Sem Uso Ltda");
        var antiga = await CriarAsync("Uso Antigo Ltda");
        await CriarContaPagarAsync(client, f, antiga, Hoje.AddMonths(-14));
        var recente = await CriarAsync("Uso Recente Ltda");
        await CriarContaPagarAsync(client, f, recente, Hoje.AddMonths(-2));
        var comPix = await CriarAsync("Com Pix Ltda", new[] { new { tipo = "Email", chave = "pix@exemplo.com" } });
        var membro = await CriarAsync("Membro Novo", membro: true);
        var comRecorrencia = await CriarAsync("Recorrente Ltda");
        await CriarContaPagarAsync(client, f, comRecorrencia, Hoje.AddMonths(-13), new
        {
            tipoPeriodicidade = "Mensal", tipoDia = "DiaFixo", diaOrdemMensal = 10,
            dataInicio = Hoje.AddMonths(-13), permiteEdicaoOcorrenciaIndividual = true
        });
        var avulsaSemUso = (await UsarAvulsaAsync(client, "Avulsa Parada")).Id;

        var candidatas = (await client.GetFromJsonAsync<List<PessoaInativaCandidataResponse>>("/api/v1/pessoas/candidatas-arquivamento", JsonApi))!;
        var ids = candidatas.Select(c => c.Id).ToList();
        ids.Should().Contain([semUso, antiga, avulsaSemUso]);
        ids.Should().NotContain([recente, comPix, membro, comRecorrencia]);
        candidatas.Single(c => c.Id == antiga).UltimaContaEm.Should().Be(Hoje.AddMonths(-14));

        var lote = await client.PostAsJsonAsync("/api/v1/pessoas/lote", new
        {
            itens = new[] { new { acao = "arquivar", id = semUso }, new { acao = "arquivar", id = antiga } }
        });
        lote.StatusCode.Should().Be(HttpStatusCode.OK, await lote.Content.ReadAsStringAsync());
        (await PessoaAsync(semUso)).Status.Should().Be(StatusPessoa.Arquivada);
        (await PessoaAsync(antiga)).Status.Should().Be(StatusPessoa.Arquivada);

        var promoverLote = await client.PostAsJsonAsync("/api/v1/pessoas/lote", new
        {
            itens = new[] { new { acao = "promover", id = avulsaSemUso } }
        });
        promoverLote.StatusCode.Should().Be(HttpStatusCode.OK);
        (await PessoaAsync(avulsaSemUso)).Status.Should().Be(StatusPessoa.Cadastrada);

        await using var escopo = NovoEscopo();
        var mcp = await ChamarAsync(escopo.ServiceProvider, "listar_pessoas", new { modo = "candidatas_arquivamento" });
        mcp["pessoas"]!.AsArray().Select(p => p!["id"]!.GetValue<Guid>()).Should().NotContain([semUso, antiga, recente]);
    }

    private async Task<JsonObject> ConfirmarGenericoAsync(IServiceProvider services, string ferramenta, object argumentos)
    {
        var resumo = await ChamarAsync(services, ferramenta, argumentos);
        Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
        var comCodigo = JsonSerializer.SerializeToNode(argumentos)!.AsObject();
        comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
        return await ChamarAsync(services, ferramenta, comCodigo.ToJsonString());
    }
}
