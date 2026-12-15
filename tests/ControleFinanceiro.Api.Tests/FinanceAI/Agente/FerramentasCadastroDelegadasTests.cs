using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.PlanejamentoCompras;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// ARQ-01: as ferramentas gerenciar_* restantes delegam aos serviços de aplicação da tela —
/// mesmas validações, mesmos efeitos colaterais e o usuário vem do contexto da ferramenta.
/// </summary>
public sealed class FerramentasCadastroDelegadasTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    /// <summary>Resumo + chamada com o código; devolve a saída final, seja sucesso ou erro.</summary>
    private async Task<JsonObject> ExecutarConfirmadoAsync(IServiceProvider services, string ferramenta, object argumentos)
    {
        var resumo = await ChamarAsync(services, ferramenta, argumentos);
        Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());

        var comCodigo = JsonSerializer.SerializeToNode(argumentos)!.AsObject();
        comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
        return await ChamarAsync(services, ferramenta, comCodigo.ToJsonString());
    }

    private static void DeveTerSucesso(JsonObject saida) =>
        saida["sucesso"]?.GetValue<bool>().Should().BeTrue(saida.ToJsonString());

    private static void DeveFalharCom(JsonObject saida, string codigo) =>
        saida["codigo"]?.GetValue<string>().Should().Be(codigo, saida.ToJsonString());

    /// <summary>Operação inválida é recusada na primeira chamada, sem código de confirmação.</summary>
    private async Task<JsonObject> RecusadaAntesDeConfirmarAsync(IServiceProvider services, string ferramenta, object argumentos)
    {
        var saida = await ChamarAsync(services, ferramenta, argumentos);
        Status(saida).Should().NotBe("aguardando_confirmacao", saida.ToJsonString());
        saida.ContainsKey("confirmacao").Should().BeFalse(saida.ToJsonString());
        return saida;
    }

    [Fact]
    public async Task GerenciarFechamento_FecharEReabrir_GravaUsuarioDoContexto()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            DeveTerSucesso(await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_fechamento",
                new { acao = "fechar", competencia = "2031-09" }));

            await using (var novo = NovoEscopo())
            {
                DeveTerSucesso(await ExecutarConfirmadoAsync(novo.ServiceProvider, "gerenciar_fechamento",
                    new { acao = "reabrir", competencia = "2031-09", justificativa = "Ajuste de categoria" }));
            }

            await using var leitura = NovoEscopo();
            var db = leitura.ServiceProvider.GetRequiredService<IAppDbContext>();
            var fechamento = await db.FechamentosMensais.AsNoTracking().SingleAsync(x => x.Competencia == "2031-09");
            fechamento.FechadoPorUsuarioId.Should().Be(UsuarioId);
            fechamento.ReabertoPorUsuarioId.Should().Be(UsuarioId);
            fechamento.Status.Should().Be(StatusFechamentoMensal.Reaberto);
        }
    }

    [Fact]
    public async Task GerenciarFechamento_CompetenciaInvalida_RetornaValidacao()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var saida = await RecusadaAntesDeConfirmarAsync(scope.ServiceProvider, "gerenciar_fechamento",
                new { acao = "reabrir", competencia = "setembro", justificativa = "x" });
            DeveFalharCom(saida, CodigoErroFerramenta.Validacao);
        }
    }

    [Fact]
    public async Task GerenciarMetaOrcamento_CategoriaDeReceita_RecusadaComoNaTela()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var saida = await RecusadaAntesDeConfirmarAsync(scope.ServiceProvider, "gerenciar_meta_orcamento",
                new { acao = "criar", contaGerencialId = f.ContaGerencialReceitaId, competencia = "2031-01", valorMeta = 500m });
            DeveFalharCom(saida, CodigoErroFerramenta.Validacao);

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.MetasOrcamento.AsNoTracking().AnyAsync()).Should().BeFalse();
        }
    }

    [Fact]
    public async Task GerenciarMetaOrcamento_CriarEAtualizarPorId()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var criada = await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_meta_orcamento",
                new { acao = "criar", contaGerencialId = f.ContaGerencialDespesaId, competencia = "2031-01", valorMeta = 500m });
            DeveTerSucesso(criada);
            var metaId = criada["dados"]!["metaId"]!.GetValue<Guid>();

            await using var novo = NovoEscopo();
            DeveTerSucesso(await ExecutarConfirmadoAsync(novo.ServiceProvider, "gerenciar_meta_orcamento",
                new { acao = "atualizar", metaId, valorMeta = 750m }));

            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.MetasOrcamento.AsNoTracking().SingleAsync(m => m.Id == metaId)).ValorMeta.Should().Be(750m);
        }
    }

    [Fact]
    public async Task GerenciarCompraPlanejada_CategoriaDeReceita_RecusadaComoNaTela()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var saida = await RecusadaAntesDeConfirmarAsync(scope.ServiceProvider, "gerenciar_compra_planejada", new
            {
                acao = "criar",
                titulo = "Notebook",
                valorEstimado = 4000m,
                contaGerencialId = f.ContaGerencialReceitaId,
                pagadorId = f.PagadorId
            });
            DeveFalharCom(saida, CodigoErroFerramenta.Validacao);
        }
    }

    [Fact]
    public async Task GerenciarCompraPlanejada_CriarEComprar_UsaTransicoesDoAgregado()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var criada = await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_compra_planejada", new
            {
                acao = "criar",
                titulo = "Notebook",
                valorEstimado = 4000m,
                prioridade = "alta",
                contaGerencialId = f.ContaGerencialDespesaId,
                pagadorId = f.PagadorId
            });
            DeveTerSucesso(criada);
            var compraId = criada["dados"]!["compraId"]!.GetValue<Guid>();

            await using var novo = NovoEscopo();
            DeveTerSucesso(await ExecutarConfirmadoAsync(novo.ServiceProvider, "gerenciar_compra_planejada",
                new { acao = "comprar", compraId }));

            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var compra = await db.ComprasPlanejadas.AsNoTracking().SingleAsync(c => c.Id == compraId);
            compra.Status.Should().Be(StatusPlanejamentoCompra.Comprada);
            compra.Prioridade.Should().Be(PrioridadePlanejamentoCompra.Alta);
        }
    }

    [Fact]
    public async Task GerenciarInvestimento_CriarEAtualizarValor()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var criado = await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_investimento", new
            {
                acao = "criar",
                nome = "CDB Banco X",
                tipo = "renda_fixa",
                liquidez = "diaria",
                valorInvestido = 1000m,
                contaBancariaId = f.ContaBancariaId
            });
            DeveTerSucesso(criado);
            var investimentoId = criado["dados"]!["investimentoId"]!.GetValue<Guid>();

            await using var novo = NovoEscopo();
            var atualizado = await ExecutarConfirmadoAsync(novo.ServiceProvider, "gerenciar_investimento",
                new { acao = "atualizar_valor", investimentoId, valorAtual = 1100m });
            DeveTerSucesso(atualizado);

            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var investimento = await db.Investimentos.AsNoTracking().SingleAsync(i => i.Id == investimentoId);
            investimento.Tipo.Should().Be(TipoInvestimento.RendaFixa);
            investimento.ValorAtual.Should().Be(1100m);
            investimento.Rendimento.Should().Be(100m);
        }
    }

    [Fact]
    public async Task GerenciarInvestimento_TipoDesconhecido_RetornaValidacao()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var saida = await RecusadaAntesDeConfirmarAsync(scope.ServiceProvider, "gerenciar_investimento", new
            {
                acao = "criar",
                nome = "Ação X",
                tipo = "acoes",
                liquidez = "diaria",
                valorInvestido = 1000m,
                contaBancariaId = f.ContaBancariaId
            });
            DeveFalharCom(saida, CodigoErroFerramenta.Validacao);
        }
    }

    [Fact]
    public async Task GerenciarRecorrencia_Pausar_CancelaOcorrenciasFuturasComoNaTela()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var vencimento = DateTime.UtcNow.AddMonths(1);
            var resposta = await client.PostAsJsonAsync("/api/v1/contas-receber", new
            {
                dataEmissao = DateTime.UtcNow.ToString("yyyy-MM-dd"),
                recebedorId = f.RecebedorId,
                pagadorId = f.PagadorId,
                dataVencimento = vencimento.ToString("yyyy-MM-15"),
                formaPagamentoId = f.FormaPagamentoManualId,
                valorOriginal = 300m,
                quantidadeParcelas = 1,
                descricao = "Aluguel recebido",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 300m } },
                recorrencia = new
                {
                    tipoPeriodicidade = "Mensal",
                    tipoDia = "DiaFixo",
                    diaOrdemMensal = 15,
                    dataInicio = (string?)null,
                    dataFim = (string?)null,
                    permiteEdicaoOcorrenciaIndividual = false,
                    observacao = (string?)null
                }
            });
            resposta.StatusCode.Should().Be(HttpStatusCode.Created);
            var contaId = (await resposta.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();

            Guid regraId;
            await using (var leitura = NovoEscopo())
            {
                var db = leitura.ServiceProvider.GetRequiredService<IAppDbContext>();
                regraId = (await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Id == contaId)).RegraRecorrenciaId!.Value;
            }

            await using var novo = NovoEscopo();
            DeveTerSucesso(await ExecutarConfirmadoAsync(novo.ServiceProvider, "gerenciar_recorrencia",
                new { acao = "pausar", recorrenciaId = regraId }));

            await using var verificacao = NovoEscopo();
            var dbFinal = verificacao.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await dbFinal.RegrasRecorrencia.AsNoTracking().SingleAsync(r => r.Id == regraId)).Ativa.Should().BeFalse();
            (await dbFinal.ContasReceber.AsNoTracking()
                    .Where(c => c.RegraRecorrenciaId == regraId)
                    .AllAsync(c => c.StatusContaId == StatusConta.CanceladaId && c.CanceladaPorPausaRecorrencia))
                .Should().BeTrue("pausar pelo agente segue o serviço da tela e cancela as ocorrências futuras não pagas");
        }
    }
}
