using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.PlanejamentoCompras;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Lote 3 da paridade MCP × telas: vínculo com parcela divergente, realizar compra
/// planejada gerando o lançamento, schema recusando campo desconhecido e escrita
/// genérica validando (simulação com rollback) antes de pedir confirmação.
/// </summary>
public sealed class ParidadeMcpLote3Tests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private async Task<JsonObject> ConfirmadoAsync(IServiceProvider services, string ferramenta, object argumentos)
    {
        var resumo = await ChamarAsync(services, ferramenta, argumentos);
        Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
        var comCodigo = JsonSerializer.SerializeToNode(argumentos)!.AsObject();
        comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
        return await ChamarAsync(services, ferramenta, comCodigo.ToJsonString());
    }

    private static void DeveTerSucesso(JsonObject saida) =>
        saida["sucesso"]?.GetValue<bool>().Should().BeTrue(saida.ToJsonString());

    [Fact]
    public async Task CampoComTypo_EhRecusadoNaPrimeiraChamada_SemCodigoESemGravar()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var saida = await ChamarAsync(scope.ServiceProvider, "gerenciar_compra_planejada", new
            {
                acao = "criar",
                titulo = "Notebook",
                valorEstimaddo = 4000m,
                contaGerencialId = f.ContaGerencialDespesaId,
                pagadorId = f.PagadorId
            });

            saida["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.EntradaInvalida);
            saida["campo"]!.GetValue<string>().Should().Be("valorEstimaddo");
            saida["erro"]!.GetValue<string>().Should().Contain("valorEstimado");
            saida.ContainsKey("confirmacao").Should().BeFalse();

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ComprasPlanejadas.AsNoTracking().AnyAsync()).Should().BeFalse();
        }
    }

    [Fact]
    public async Task EscritaGenericaValida_SimulaSemGravarNaPrimeiraChamada_EGravaNaConfirmada()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var argumentos = new
            {
                acao = "criar",
                titulo = "Notebook",
                valorEstimado = 4000m,
                contaGerencialId = f.ContaGerencialDespesaId,
                pagadorId = f.PagadorId
            };

            var resumo = await ChamarAsync(scope.ServiceProvider, "gerenciar_compra_planejada", argumentos);
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());

            await using (var leitura = NovoEscopo())
            {
                var db = leitura.ServiceProvider.GetRequiredService<IAppDbContext>();
                (await db.ComprasPlanejadas.AsNoTracking().AnyAsync())
                    .Should().BeFalse("a simulação de validação faz rollback");
            }

            var comCodigo = JsonSerializer.SerializeToNode(argumentos)!.AsObject();
            comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
            DeveTerSucesso(await ChamarAsync(scope.ServiceProvider, "gerenciar_compra_planejada", comCodigo.ToJsonString()));

            await using var novo = NovoEscopo();
            var db2 = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db2.ComprasPlanejadas.AsNoTracking().CountAsync()).Should().Be(1);
        }
    }

    [Fact]
    public async Task RealizarCompraPlanejada_GeraLancamentoParcelado_EBloqueiaRepeticao()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var criada = await ConfirmadoAsync(scope.ServiceProvider, "gerenciar_compra_planejada", new
            {
                acao = "criar",
                titulo = "Notebook",
                valorEstimado = 4000m,
                parcelavel = true,
                quantidadeParcelasDesejada = 4,
                contaGerencialId = f.ContaGerencialDespesaId,
                pagadorId = f.PagadorId
            });
            DeveTerSucesso(criada);
            var compraId = criada["dados"]!["compraId"]!.GetValue<Guid>();

            var realizada = await ConfirmadoAsync(scope.ServiceProvider, "gerenciar_compra_planejada", new
            {
                acao = "realizar",
                compraId,
                dataCompra = "2026-12-10",
                dataVencimento = "2027-01-10",
                recebedorId = f.RecebedorId,
                formaPagamentoId = f.FormaPagamentoManualId,
                contaBancariaId = f.ContaBancariaId,
                valorCompra = 3600m,
                numeroDocumento = "NF-123"
            });
            DeveTerSucesso(realizada);
            realizada["dados"]!["status"]!.GetValue<string>().Should().Be("Comprada");
            realizada["dados"]!["contaPagarGeradaId"].Should().NotBeNull();

            await using var leitura = NovoEscopo();
            var db = leitura.ServiceProvider.GetRequiredService<IAppDbContext>();
            var compra = await db.ComprasPlanejadas.AsNoTracking().SingleAsync(c => c.Id == compraId);
            compra.Status.Should().Be(StatusPlanejamentoCompra.Comprada);
            compra.ContaPagarGeradaId.Should().NotBeNull();

            var parcelas = await db.ContasPagar.AsNoTracking()
                .Where(c => c.OrigemCompraPlanejadaId == compraId)
                .OrderBy(c => c.NumeroParcela)
                .ToListAsync();
            parcelas.Should().HaveCount(4, "quantidadeParcelas padrão = parcelas desejadas");
            parcelas.Sum(c => c.ValorOriginal).Should().Be(3600m, "valor real, não o estimado");
            parcelas[0].Descricao.Should().Be("Notebook 1/4");

            // Realizar de novo: bloqueio da tela, recusado já na primeira chamada (sem código).
            var repetida = await ChamarAsync(scope.ServiceProvider, "gerenciar_compra_planejada", new
            {
                acao = "realizar",
                compraId,
                recebedorId = f.RecebedorId,
                formaPagamentoId = f.FormaPagamentoManualId,
                dataVencimento = "2027-01-10"
            });
            repetida["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.Validacao);
            repetida.ContainsKey("confirmacao").Should().BeFalse(repetida.ToJsonString());
        }
    }

    [Fact]
    public async Task RealizarCompraNaoParcelavel_ComParcelas_EhRecusadaAntesDeConfirmar()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var criada = await ConfirmadoAsync(scope.ServiceProvider, "gerenciar_compra_planejada", new
            {
                acao = "criar",
                titulo = "Cadeira",
                valorEstimado = 900m,
                contaGerencialId = f.ContaGerencialDespesaId,
                pagadorId = f.PagadorId
            });
            var compraId = criada["dados"]!["compraId"]!.GetValue<Guid>();

            var saida = await ChamarAsync(scope.ServiceProvider, "gerenciar_compra_planejada", new
            {
                acao = "realizar",
                compraId,
                recebedorId = f.RecebedorId,
                formaPagamentoId = f.FormaPagamentoManualId,
                dataVencimento = "2027-01-10",
                quantidadeParcelas = 3
            });

            saida["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.Validacao);
            saida["erro"]!.GetValue<string>().Should().Contain("parcelável");
            saida.ContainsKey("confirmacao").Should().BeFalse();

            await using var leitura = NovoEscopo();
            var db = leitura.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().AnyAsync(c => c.OrigemCompraPlanejadaId == compraId)).Should().BeFalse();
            (await db.ComprasPlanejadas.AsNoTracking().SingleAsync(c => c.Id == compraId)).Status
                .Should().Be(StatusPlanejamentoCompra.Planejada);
        }
    }

    [Fact]
    public async Task VincularItem_ParcelaDivergente_ExigeAceiteExplicito_IgualATela()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            // Lançada à vista; o banco parcelou em 5 (mesmo cenário do teste da tela).
            var compraId = await client.CriarCompraCartaoAsync(f, new DateOnly(2026, 4, 5), new DateOnly(2026, 4, 20),
                200m, "Loja de moveis", pagadorId: f.PagadorId);
            var csv = Encoding.UTF8.GetBytes("data,descricao,valor\n2026-04-05,LOJA DE MOVEIS 01/05,\"200,00\"");
            var revisao = await ImportacaoFaturaTestes.AbrirRevisaoAsync(Factory, client, csv, "fatura.csv");
            var item = revisao.Itens.Single();

            object Argumentos(bool aceitar) => new
            {
                faturaId = revisao.FaturaId,
                conciliacaoId = revisao.Id,
                itemId = item.Id,
                contaPagarId = compraId,
                valorEsperadoSistema = 200m,
                usarValorFatura = false,
                aceitarParcelaDivergente = aceitar
            };

            // Sem o aceite: recusado na validação prévia, sem código de confirmação.
            var semAceite = await ChamarAsync(scope.ServiceProvider, "vincular_item_conciliacao", Argumentos(false));
            semAceite["sucesso"]?.GetValue<bool>().Should().BeFalse(semAceite.ToJsonString());
            semAceite["erro"]!.GetValue<string>().Should().Contain("parcela");
            semAceite.ContainsKey("confirmacao").Should().BeFalse(semAceite.ToJsonString());

            // Com o aceite: confirma e vincula, sem alterar a parcela registrada.
            var vinculado = await ConfirmadoAsync(scope.ServiceProvider, "vincular_item_conciliacao", Argumentos(true));
            DeveTerSucesso(vinculado);

            await using var leitura = NovoEscopo();
            var db = leitura.ServiceProvider.GetRequiredService<IAppDbContext>();
            var itemDb = await db.ItensConciliacao.AsNoTracking().SingleAsync(i => i.Id == item.Id);
            itemDb.StatusItem.Should().Be(StatusItemConciliacao.Conciliado);
            itemDb.ContaPagarVinculadaId.Should().Be(compraId);
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == compraId);
            conta.NumeroParcela.Should().Be(1);
            conta.QuantidadeParcelas.Should().Be(1);
        }
    }
}
