using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>Código de pagamento pelas ferramentas do agente (chat/MCP), com a confirmação em dois passos.</summary>
public sealed class CodigoPagamentoAgenteTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private const string Pix =
        "00020126580014br.gov.bcb.pix0136123e4567-e12b-12d1-a456-4266554400005204000053039865802BR5913Fulano de Tal6008BRASILIA62070503***63041D3D";
    private const string Boleto = "00190500954014481606906809350314337370000000100";

    private async Task<JsonObject> ExecutarConfirmadoAsync(IServiceProvider services, string ferramenta, object argumentos)
    {
        var resumo = await ChamarAsync(services, ferramenta, argumentos);
        Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
        var comCodigo = System.Text.Json.JsonSerializer.SerializeToNode(argumentos)!.AsObject();
        comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
        var saida = await ChamarAsync(services, ferramenta, comCodigo.ToJsonString());
        saida["sucesso"]?.GetValue<bool>().Should().BeTrue(saida.ToJsonString());
        return saida;
    }

    private static DateOnly Hoje => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3));

    [Fact]
    public async Task CriarEAlterar_ComCodigo_ListaMostraCodigoEfetivo()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var args = new
            {
                descricao = "Internet",
                valor = 100,
                recebedor = "Fornecedor Fase 3",
                categoria = "despesa operacional",
                formaPagamento = "pix",
                codigoPagamento = "00190.50095 40144.816069 06809.350314 3 37370000000100"
            };
            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", args);
            resumo["resumo"]!.GetValue<string>().Should().Contain("Código de pagamento: Boleto");

            var criado = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", args);
            var id = criado["resultado"]!["id"]!.GetValue<string>();
            criado["resultado"]!["codigoPagamento"]!["codigo"]!.GetValue<string>().Should().Be(Boleto);

            var invalido = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", new { id, tipo = "pagar", codigoPagamento = "abc" });
            Campos(invalido).Should().Contain("codigoPagamento");

            var alterado = await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento", new { id, tipo = "pagar", codigoPagamento = Pix });
            alterado["resultado"]!["codigoPagamento"]!["tipo"]!.GetValue<string>().Should().Be("Pix copia e cola");

            var lista = await ChamarAsync(scope.ServiceProvider, "buscar_contas_a_pagar", new { });
            lista["contas"]!.AsArray().Single(c => c!["id"]!.GetValue<string>() == id)!["codigoPagamento"]!["codigoEfetivo"]!
                .GetValue<string>().Should().Be(Pix);

            await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento", new JsonObject
            {
                ["id"] = id, ["tipo"] = "pagar", ["codigoPagamento"] = null
            });
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == Guid.Parse(id))).CodigoPagamento.Should().BeNull();
        }
    }

    [Fact]
    public async Task Recorrencia_CodigosPorCompetencia_NaCriacaoENaFerramentaDeRecorrencia()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var mes = new DateOnly(Hoje.Year, Hoje.Month, 1);
            var proximo = mes.AddMonths(1).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
            var seguinte = mes.AddMonths(2).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
            var semRecorrencia = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Condomínio", valor = 100, recebedor = "Fornecedor Fase 3",
                categoria = "despesa operacional", formaPagamento = "pix",
                codigosPorCompetencia = new[] { new { competencia = proximo, codigo = Pix } }
            });
            Campos(semRecorrencia).Should().Contain("codigosPorCompetencia");

            var criado = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Condomínio", valor = 100, recebedor = "Fornecedor Fase 3",
                categoria = "despesa operacional", formaPagamento = "pix", recorrente = true, pagador = "Membro Fase 3",
                vencimento = mes.AddDays(9).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                data = mes.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                codigosPorCompetencia = new[] { new { competencia = proximo, codigo = Pix } }
            });
            var regraId = criado["resultado"]!["recorrencia"]!["id"]!.GetValue<string>();

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking()
                    .SingleAsync(c => c.RegraRecorrenciaId == Guid.Parse(regraId) && c.CompetenciaRecorrencia == mes.AddMonths(1)))
                .CodigoPagamento.Should().Be(Pix);

            var definido = await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_recorrencia", new
            {
                acao = "definir_codigos_pagamento",
                recorrenciaId = regraId,
                codigosPorCompetencia = new[] { new { competencia = seguinte, codigo = Boleto } }
            });
            definido["dados"]!["ocorrenciasAtualizadas"]!.GetValue<int>().Should().Be(1);

            await using var verificacao = NovoEscopo();
            var dbFinal = verificacao.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await dbFinal.ContasPagar.AsNoTracking()
                    .SingleAsync(c => c.RegraRecorrenciaId == Guid.Parse(regraId) && c.CompetenciaRecorrencia == mes.AddMonths(2)))
                .TipoCodigoPagamento.Should().Be(TipoCodigoPagamento.BoletoBancario);

            var listadas = await ChamarAsync(verificacao.ServiceProvider, "listar_recorrencias", new { });
            listadas["recorrencias"]!.AsArray().Single(r => r!["id"]!.GetValue<string>() == regraId)!
                ["codigosPagamentoPorCompetencia"]![seguinte]!.GetValue<string>().Should().Be(Boleto);
        }
    }

    [Fact]
    public async Task Pessoa_ChavePixPadrao_PeloAgente()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var feito = await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_pessoa", new
            {
                acao = "atualizar",
                pessoaId = fixture.RecebedorId,
                chavesPix = new object[]
                {
                    new { tipo = "email", chave = "loja@exemplo.com", padrao = true },
                    new { tipo = "cpfCnpj", chave = "11.444.777/0001-61" }
                }
            });
            feito["dados"]!.ToJsonString().Should().Contain("\"padrao\":true");

            var lista = await ChamarAsync(scope.ServiceProvider, "listar_pessoas", new { busca = "Fornecedor Fase 3" });
            lista.ToJsonString().Should().Contain("\"padrao\":true");
        }
    }
}
