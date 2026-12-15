using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Cadastros.ContasGerenciais;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Paridade MCP × tela na criação de lançamento: rateio múltiplo, divisão entre
/// pagadores, desconto/juros/multa, conta vinculada (criar/propagar/cancelar),
/// número do documento e baixa com data/forma próprias — sempre pelo mesmo
/// serviço de criação da tela.
/// </summary>
public sealed class LancamentoCriacaoParidadeTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private static DateOnly Hoje => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3));

    private static string Data(DateOnly data) => data.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task Despesa_RateioPercentualComDescontoJurosMultaEDocumento_DeveGravarLiquidoERateios()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var args = new
            {
                descricao = "Compra rateada",
                valor = 200m,
                desconto = 20m,
                juros = 5m,
                multa = 5m,
                numeroDocumento = "NF-12345",
                recebedor = "Fornecedor Fase 3",
                formaPagamento = "Pix manual",
                rateios = new[]
                {
                    new { categoria = "Administrativo", valor = (decimal?)null, percentual = (decimal?)60m },
                    new { categoria = "Despesa Operacional", valor = (decimal?)null, percentual = (decimal?)40m }
                }
            };

            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", args);
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            Preenchido(resumo, "valorLiquido").Should().Contain("190");
            Preenchido(resumo, "rateios").Should().Contain("Administrativo").And.Contain("114");

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", args);
            var id = Guid.Parse(concluido["resultado"]!["id"]!.GetValue<string>());

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id);
            conta.ValorOriginal.Should().Be(200m);
            conta.ValorDesconto.Should().Be(20m);
            conta.ValorJuros.Should().Be(5m);
            conta.ValorMulta.Should().Be(5m);
            conta.ValorLiquido.Should().Be(190m);
            conta.NumeroDocumento.Should().Be("NF-12345");

            var rateios = await db.RateiosContaGerencial.AsNoTracking().Where(r => r.ContaPagarId == id).ToListAsync();
            rateios.Should().HaveCount(2);
            rateios.Single(r => r.ContaGerencialId == fixture.ContaGerencialAdministrativaId).Valor.Should().Be(114m);
            rateios.Single(r => r.ContaGerencialId == fixture.ContaGerencialDespesaId).Valor.Should().Be(76m);
        }
    }

    [Fact]
    public async Task Despesa_RateioQueNaoFecha_DeveVirarPendencia()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var porValor = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Rateio errado",
                valor = 100m,
                recebedor = "Fornecedor Fase 3",
                formaPagamento = "Pix manual",
                rateios = new[]
                {
                    new { categoria = "Administrativo", valor = (decimal?)60m, percentual = (decimal?)null },
                    new { categoria = "Despesa Operacional", valor = (decimal?)30m, percentual = (decimal?)null }
                }
            });
            Status(porValor).Should().Be("incompleto");
            Campos(porValor).Should().Contain("rateios");

            var porPercentual = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Rateio errado 2",
                valor = 100m,
                recebedor = "Fornecedor Fase 3",
                formaPagamento = "Pix manual",
                rateios = new[]
                {
                    new { categoria = "Administrativo", valor = (decimal?)null, percentual = (decimal?)60m },
                    new { categoria = "Despesa Operacional", valor = (decimal?)null, percentual = (decimal?)30m }
                }
            });
            Status(porPercentual).Should().Be("incompleto");
            Campos(porPercentual).Should().Contain("rateios");
            porPercentual["faltando"]!.AsArray()
                .Single(p => p!["campo"]!.GetValue<string>() == "rateios")!["mensagem"]!.GetValue<string>()
                .Should().Contain("100%");
        }
    }

    [Fact]
    public async Task Despesa_DivisaoEntrePagadoresComValores_DeveCriarUmaContaPorPagador()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var ana = Pessoa.Criar("Ana Membro", TipoPessoa.Fisica, null, null, null, null, [], true, ehPagador: true, ehRecebedor: true);
            var bruno = Pessoa.Criar("Bruno Membro", TipoPessoa.Fisica, null, null, null, null, [], true, ehPagador: true, ehRecebedor: true);
            db.Pessoas.AddRange(ana, bruno);
            await db.SaveChangesAsync();
            db.LimparChangeTracker();

            var args = new
            {
                descricao = "Aluguel dividido",
                valor = 300m,
                desconto = 30m,
                recebedor = "Fornecedor Fase 3",
                categoria = "Administrativo",
                formaPagamento = "Pix manual",
                modoDivisao = "cada",
                divisaoEntrePagadores = new[]
                {
                    new { pagador = "Ana Membro", valor = (decimal?)200m, percentual = (decimal?)null },
                    new { pagador = "Bruno Membro", valor = (decimal?)100m, percentual = (decimal?)null }
                }
            };

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", args);
            concluido["resultado"]!["divisaoEntrePagadores"]!.AsArray().Should().HaveCount(2);

            var contas = await db.ContasPagar.AsNoTracking().Where(c => c.Descricao == "Aluguel dividido").ToListAsync();
            contas.Should().HaveCount(2);
            contas.Select(c => c.PagadorId).Should().BeEquivalentTo([ana.Id, bruno.Id]);
            contas.Select(c => c.GrupoPagadoresId).Distinct().Should().ContainSingle().Which.Should().NotBeNull();
            contas.Sum(c => c.ValorOriginal).Should().Be(300m);
            contas.Sum(c => c.ValorLiquido).Should().Be(270m);

            // Soma da divisão diferente do total vira pendência, sem gravar.
            var errada = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Divisão errada",
                valor = 300m,
                recebedor = "Fornecedor Fase 3",
                categoria = "Administrativo",
                formaPagamento = "Pix manual",
                modoDivisao = "cada",
                divisaoEntrePagadores = new[]
                {
                    new { pagador = "Ana Membro", valor = (decimal?)200m, percentual = (decimal?)null },
                    new { pagador = "Bruno Membro", valor = (decimal?)50m, percentual = (decimal?)null }
                }
            });
            Status(errada).Should().Be("incompleto");
            Campos(errada).Should().Contain("divisaoEntrePagadores");
        }
    }

    [Fact]
    public async Task Despesa_BaixaComDataEFormaProprias_DeveLiquidarNaDataInformada()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var emissao = Hoje.AddDays(-10);
            var vencimento = Hoje.AddDays(-5);
            var pagamento = Hoje.AddDays(-2);
            var args = new
            {
                descricao = "Boleto pago via Pix",
                valor = 150m,
                recebedor = "Fornecedor Fase 3",
                categoria = "Administrativo",
                data = Data(emissao),
                vencimento = Data(vencimento),
                dataPagamento = Data(pagamento),
                formaPagamentoBaixa = "Pix manual"
            };

            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", args);
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            Preenchido(resumo, "dataPagamento").Should().Be(pagamento.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture));
            Preenchido(resumo, "formaPagamentoBaixa").Should().Be("Pix manual");

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", args);
            var id = Guid.Parse(concluido["resultado"]!["id"]!.GetValue<string>());

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id);
            conta.DataEmissao.Should().Be(emissao);
            conta.DataVencimento.Should().Be(vencimento);
            conta.DataLiquidacao.Should().Be(pagamento);
            conta.FormaPagamentoId.Should().Be(fixture.FormaPagamentoManualId);
            conta.StatusContaId.Should().Be(StatusConta.LiquidadaId);
            (await db.MovimentacoesFinanceiras.AsNoTracking().SingleAsync(m => m.ContaPagarId == id))
                .DataMovimentacao.Should().Be(pagamento);

            // Data de pagamento futura e duas formas divergentes são bloqueadas no planejamento.
            var futura = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Pagamento futuro",
                valor = 10m,
                recebedor = "Fornecedor Fase 3",
                categoria = "Administrativo",
                dataPagamento = Data(Hoje.AddDays(3)),
                formaPagamentoBaixa = "Pix manual"
            });
            Campos(futura).Should().Contain("dataPagamento");

            var duasFormas = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Duas formas",
                valor = 10m,
                recebedor = "Fornecedor Fase 3",
                categoria = "Administrativo",
                formaPagamento = "Debito automatico",
                pago = true,
                formaPagamentoBaixa = "Pix manual"
            });
            Campos(duasFormas).Should().Contain("formaPagamentoBaixa");
        }
    }

    [Fact]
    public async Task Despesa_DescontoQueZeraLiquidoOuNegativo_DeveVirarPendencia()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var zerado = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Desconto total",
                valor = 100m,
                desconto = 100m,
                recebedor = "Fornecedor Fase 3",
                categoria = "Administrativo",
                formaPagamento = "Pix manual"
            });
            Campos(zerado).Should().Contain("desconto");

            var negativo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Juros negativo",
                valor = 100m,
                juros = -5m,
                recebedor = "Fornecedor Fase 3",
                categoria = "Administrativo",
                formaPagamento = "Pix manual"
            });
            Campos(negativo).Should().Contain("juros");
        }
    }

    [Fact]
    public async Task ContaVinculada_CriarPropagarECancelar_DeveSeguirARegraDaTela()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

            async Task<(Guid ReceitaId, Guid DespesaId)> CriarParAsync(string descricao, decimal valor)
            {
                var receita = await ConfirmarAsync(scope.ServiceProvider, "criar_recebimento", new
                {
                    descricao = descricao + " (receber)",
                    valor,
                    pagador = "Cliente Fase 3",
                    formaPagamento = "Pix manual"
                });
                var receitaId = Guid.Parse(receita["resultado"]!["id"]!.GetValue<string>());
                var despesa = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", new
                {
                    descricao,
                    valor,
                    recebedor = "Fornecedor Fase 3",
                    categoria = "Administrativo",
                    formaPagamento = "Pix manual",
                    contaVinculadaOrigemId = receitaId.ToString()
                });
                var despesaId = Guid.Parse(despesa["resultado"]!["id"]!.GetValue<string>());
                despesa["resultado"]!["contaVinculada"]!["id"]!.GetValue<string>().Should().Be(receitaId.ToString());
                return (receitaId, despesaId);
            }

            var (receitaId, despesaId) = await CriarParAsync("Reembolso viagem", 500m);
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == despesaId)).ContaVinculadaId.Should().Be(receitaId);
            (await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Id == receitaId)).ContaVinculadaId.Should().Be(despesaId);

            // Origem já vinculada não pode ser roubada por outro lançamento.
            var roubo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Outra despesa",
                valor = 10m,
                recebedor = "Fornecedor Fase 3",
                categoria = "Administrativo",
                formaPagamento = "Pix manual",
                contaVinculadaOrigemId = receitaId.ToString()
            });
            Campos(roubo).Should().Contain("contaVinculadaOrigemId");

            // Propagar: descrição e valor novos chegam à conta vinculada.
            await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento", new
            {
                id = despesaId.ToString(),
                tipo = "pagar",
                descricao = "Reembolso viagem (ajustado)",
                valor = 550m,
                propagarParaVinculada = true
            });
            db.LimparChangeTracker();
            var receitaAjustada = await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Id == receitaId);
            receitaAjustada.Descricao.Should().Be("Reembolso viagem (ajustado)");
            receitaAjustada.ValorLiquido.Should().Be(550m);

            // Cancelar junto: as duas caem.
            await ConfirmarAsync(scope.ServiceProvider, "cancelar_lancamento", new
            {
                id = despesaId.ToString(),
                tipo = "pagar",
                cancelarContaVinculada = true
            });
            db.LimparChangeTracker();
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == despesaId)).StatusContaId.Should().Be(StatusConta.CanceladaId);
            (await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Id == receitaId)).StatusContaId.Should().Be(StatusConta.CanceladaId);

            // Sem a opção, só a principal é cancelada (padrão da tela).
            var (receita2Id, despesa2Id) = await CriarParAsync("Reembolso hotel", 200m);
            await ConfirmarAsync(scope.ServiceProvider, "cancelar_lancamento", new { id = despesa2Id.ToString(), tipo = "pagar" });
            db.LimparChangeTracker();
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == despesa2Id)).StatusContaId.Should().Be(StatusConta.CanceladaId);
            (await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Id == receita2Id)).StatusContaId.Should().NotBe(StatusConta.CanceladaId);
        }
    }

    [Fact]
    public async Task ContaVinculada_PropagarOuCancelarSemVinculo_DeveVirarPendencia()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var criada = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Sem vínculo",
                valor = 80m,
                recebedor = "Fornecedor Fase 3",
                categoria = "Administrativo",
                formaPagamento = "Pix manual"
            });
            var id = criada["resultado"]!["id"]!.GetValue<string>();

            var propagar = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento",
                new { id, tipo = "pagar", valor = 90m, propagarParaVinculada = true });
            Campos(propagar).Should().Contain("propagarParaVinculada");

            var cancelar = await ChamarAsync(scope.ServiceProvider, "cancelar_lancamento",
                new { id, tipo = "pagar", cancelarContaVinculada = true });
            Campos(cancelar).Should().Contain("cancelarContaVinculada");
        }
    }

    [Fact]
    public async Task Receita_RateioPorValorComBaixaPropriaEDocumento_DeveGravar()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var extra = ContaGerencial.Criar("REC2", "Receita Extra", TipoContaGerencial.Receita, null, null, true, false);
            db.ContasGerenciais.Add(extra);
            await db.SaveChangesAsync();
            db.LimparChangeTracker();

            var recebimento = Hoje.AddDays(-1);
            var args = new
            {
                descricao = "Consultoria rateada",
                valor = 1000m,
                desconto = 100m,
                numeroDocumento = "REC-77",
                pagador = "Cliente Fase 3",
                data = Data(Hoje.AddDays(-5)),
                vencimento = Data(Hoje.AddDays(5)),
                dataRecebimento = Data(recebimento),
                formaRecebimentoBaixa = "Pix manual",
                rateios = new[]
                {
                    new { categoria = "Receita de Servicos", valor = (decimal?)540m, percentual = (decimal?)null },
                    new { categoria = "Receita Extra", valor = (decimal?)360m, percentual = (decimal?)null }
                }
            };

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "criar_recebimento", args);
            var id = Guid.Parse(concluido["resultado"]!["id"]!.GetValue<string>());

            var conta = await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Id == id);
            conta.ValorLiquido.Should().Be(900m);
            conta.NumeroDocumento.Should().Be("REC-77");
            conta.DataLiquidacao.Should().Be(recebimento);
            conta.StatusContaId.Should().Be(StatusConta.LiquidadaId);

            var rateios = await db.RateiosContaGerencial.AsNoTracking().Where(r => r.ContaReceberId == id).ToListAsync();
            rateios.Single(r => r.ContaGerencialId == fixture.ContaGerencialReceitaId).Valor.Should().Be(540m);
            rateios.Single(r => r.ContaGerencialId == extra.Id).Valor.Should().Be(360m);
        }
    }

    [Fact]
    public async Task Receita_DivisaoPercentualEntrePagadores_DeveCriarUmaContaPorPagador()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var empresa = Pessoa.Criar("Empresa Divisao", TipoPessoa.Juridica, null, null, null, null, [], true, ehPagador: true, ehRecebedor: false);
            db.Pessoas.Add(empresa);
            await db.SaveChangesAsync();
            db.LimparChangeTracker();

            var args = new
            {
                descricao = "Projeto dividido",
                valor = 1000m,
                formaPagamento = "Pix manual",
                modoDivisao = "cada",
                divisaoEntrePagadores = new[]
                {
                    new { pagador = "Cliente Fase 3", valor = (decimal?)null, percentual = (decimal?)70m },
                    new { pagador = "Empresa Divisao", valor = (decimal?)null, percentual = (decimal?)30m }
                }
            };

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "criar_recebimento", args);
            concluido["resultado"]!["divisaoEntrePagadores"]!.AsArray().Should().HaveCount(2);

            var contas = await db.ContasReceber.AsNoTracking().Where(c => c.Descricao == "Projeto dividido").ToListAsync();
            contas.Should().HaveCount(2);
            contas.Single(c => c.PagadorId == fixture.PagadorId).ValorLiquido.Should().Be(700m);
            contas.Single(c => c.PagadorId == empresa.Id).ValorLiquido.Should().Be(300m);
            contas.Select(c => c.GrupoRecebedoresId).Distinct().Should().ContainSingle().Which.Should().NotBeNull();
        }
    }

    [Fact]
    public async Task Schema_CriarLancamentoERecebimento_DevemExporListasDeRateioEDivisao()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            foreach (var nome in new[] { "criar_lancamento", "criar_recebimento" })
            {
                var tool = scope.ServiceProvider.GetServices<IFinanceTool>().Single(t => t.Name == nome);
                var schema = System.Text.Json.Nodes.JsonNode.Parse(tool.InputSchema)!.AsObject();
                var propriedades = schema["properties"]!.AsObject();

                foreach (var campo in new[] { "rateios", "divisaoEntrePagadores" })
                {
                    propriedades[campo]!["type"]!.GetValue<string>().Should().Be("array", $"{nome}.{campo}");
                    propriedades[campo]!["items"]!["properties"]!.AsObject().Should().ContainKey("percentual");
                }

                propriedades.Should().ContainKeys("desconto", "juros", "multa", "numeroDocumento", "contaVinculadaOrigemId");
            }
        }
    }
}
