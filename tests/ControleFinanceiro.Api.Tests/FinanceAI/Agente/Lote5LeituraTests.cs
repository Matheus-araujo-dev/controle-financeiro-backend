using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Lote 5 da paridade MCP × telas (leitura): filtros ricos + paginação nas buscas de
/// lançamentos, detalhe individual, filtros de pessoas/categorias, agenda/pendências/
/// alertas, simulador e família (somente leitura).
/// </summary>
public sealed class Lote5LeituraTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    [Fact]
    public async Task BuscarContas_FiltrosRicosEPaginacao_SemTetoDe50()
    {
        var (scope, _) = await PrepararAsync();
        await using var _scope = scope;
        var services = scope.ServiceProvider;
        var dataVencimento = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(1);
        var vencimento = dataVencimento.ToString("dd/MM/yyyy");

        for (var i = 1; i <= 3; i++)
        {
            await ConfirmarAsync(services, "criar_lancamento", new
            {
                descricao = $"Assinatura leitura {i}",
                valor = 10m * i,
                vencimento,
                recebedor = "Fornecedor Fase 3",
                pagador = "Cliente Fase 3",
                categoria = "Despesa Operacional",
                formaPagamento = "Pix manual"
            });
        }

        var pagina1 = await ChamarAsync(services, "buscar_contas_a_pagar", new
        {
            mes = dataVencimento.Month,
            ano = dataVencimento.Year,
            busca = "Assinatura leitura",
            pessoaNome = "Fornecedor",
            categoriaNome = "Operacional",
            valorMinimo = 15m,
            // Padrão da tela é Pendente+Vencida; o mês que vem está Futuro.
            statuses = new[] { "pendente", "vencida", "futuro" },
            limite = 1,
            pagina = 1
        });
        pagina1["totalRegistros"]!.GetValue<int>().Should().Be(2, pagina1.ToJsonString());
        pagina1["totalPaginas"]!.GetValue<int>().Should().Be(2);
        pagina1["temProximaPagina"]!.GetValue<bool>().Should().BeTrue();
        pagina1["contas"]!.AsArray().Should().HaveCount(1);

        var pagina2 = await ChamarAsync(services, "buscar_contas_a_pagar", new
        {
            mes = dataVencimento.Month,
            ano = dataVencimento.Year,
            busca = "Assinatura leitura",
            valorMinimo = 15m,
            statuses = new[] { "pendente", "vencida", "futuro" },
            limite = 1,
            pagina = 2
        });
        pagina2["contas"]!.AsArray().Should().HaveCount(1);
        pagina2["temProximaPagina"]!.GetValue<bool>().Should().BeFalse();

        // Detalhe individual pelo ID da busca.
        var id = pagina1["contas"]!.AsArray()[0]!["id"]!.GetValue<string>();
        var detalhe = await ChamarAsync(services, "buscar_detalhe", new { tipo = "conta_pagar", id });
        detalhe["detalhe"]!["descricao"]!.GetValue<string>().Should().Contain("Assinatura leitura", detalhe.ToJsonString());
        detalhe["detalhe"]!["recebedorNome"]!.GetValue<string>().Should().Be("Fornecedor Fase 3");
    }

    [Fact]
    public async Task ListarPessoasECategorias_ComFiltrosDaTela()
    {
        var (scope, _) = await PrepararAsync();
        await using var _scope = scope;
        var services = scope.ServiceProvider;

        var pessoas = await ChamarAsync(services, "listar_pessoas", new { tipo = "juridica", ehRecebedor = true });
        pessoas["pessoas"]!.AsArray().Select(p => p!["nome"]!.GetValue<string>())
            .Should().Contain("Fornecedor Fase 3").And.NotContain("Cliente Fase 3");

        var categorias = await ChamarAsync(services, "listar_categorias", new { tipo = "receita", aceitaLancamentos = true });
        categorias["categorias"]!.AsArray().Select(c => c!["descricao"]!.GetValue<string>())
            .Should().Contain("Receita de Servicos").And.NotContain("Despesa Operacional");
    }

    [Fact]
    public async Task AgendaPendenciasAlertasSimuladorEFamilia()
    {
        var (scope, _) = await PrepararAsync();
        await using var _scope = scope;
        var services = scope.ServiceProvider;

        var agenda = await ChamarAsync(services, "buscar_agenda", new { modo = "agenda" });
        agenda["modo"]!.GetValue<string>().Should().Be("agenda", agenda.ToJsonString());
        agenda["porDia"].Should().NotBeNull();

        var pendencias = await ChamarAsync(services, "buscar_agenda", new { modo = "pendencias", dias = 30 });
        pendencias["aPagar"].Should().NotBeNull(pendencias.ToJsonString());
        pendencias["importacoesWhatsappAguardandoRevisao"].Should().NotBeNull();

        var alertas = await ChamarAsync(services, "buscar_agenda", new { modo = "alertas" });
        alertas["configuracao"].Should().NotBeNull(alertas.ToJsonString());

        var simulacao = await ChamarAsync(services, "simular_compra", new
        {
            valor = 1200m,
            parcelas = 12,
            jurosMensalPercent = 1m,
            rendaMensal = 5000m
        });
        simulacao["valorParcela"]!.GetValue<decimal>().Should().BeApproximately(106.62m, 0.05m, simulacao.ToJsonString());
        simulacao["custoJuros"]!.GetValue<decimal>().Should().BeGreaterThan(0);
        simulacao["recomendado"]!.GetValue<string>().Should().Be("a_vista");

        // A fixture usa o workspace de desenvolvimento sem linha em Familias; a ferramenta
        // lê a família do contexto, então o registro precisa existir como em produção.
        var db = services.GetRequiredService<AppDbContext>();
        var familiaId = services.GetRequiredService<IOptions<AuthOptions>>().Value.DevelopmentFamiliaId;
        if (!await db.Familias.AnyAsync(f => f.Id == familiaId))
        {
            var registro = Familia.Criar("Família Teste");
            db.Familias.Add(registro);
            db.Entry(registro).Property(f => f.Id).CurrentValue = familiaId;
            await db.SaveChangesAsync(CancellationToken.None);
        }

        var familia = await ChamarAsync(services, "buscar_familia", new { });
        familia["nome"].Should().NotBeNull(familia.ToJsonString());
        familia["membros"].Should().NotBeNull();
        familia.ToJsonString().Should().NotContain("token", "convite não expõe token");
    }
}
