using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Paridade MCP × tela (lote 1): estorno de baixa como ferramenta, alterar_lancamento
/// com todos os campos do formulário e liquidar_lancamento com as opções do modal.
/// Tudo delega aos mesmos serviços da tela, com confirmação em duas etapas.
/// </summary>
public sealed class ParidadeLancamentoOperacoesTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private async Task<Guid> CriarDespesaAsync(IServiceProvider services, string descricao, decimal valor, object? extras = null)
    {
        var args = new Dictionary<string, object?>
        {
            ["descricao"] = descricao,
            ["valor"] = valor,
            ["recebedor"] = "Fornecedor Fase 3",
            ["categoria"] = "Administrativo",
            ["formaPagamento"] = "Pix manual",
            ["vencimento"] = DateTime.UtcNow.AddDays(5).ToString("yyyy-MM-dd")
        };
        if (extras is not null)
        {
            foreach (var p in extras.GetType().GetProperties())
                args[p.Name] = p.GetValue(extras);
        }

        var concluido = await ConfirmarAsync(services, "criar_lancamento", args);
        return Guid.Parse(concluido["resultado"]!["id"]!.GetValue<string>());
    }

    private async Task<Guid> CriarContaBancariaExtraAsync(string nome)
    {
        using var client = Factory.CreateClient();
        var resposta = await client.PostAsJsonAsync("/api/v1/contas-bancarias", new
        {
            nome,
            banco = "Banco Exemplo",
            agencia = "0001",
            numeroConta = "99999-9",
            tipoConta = "Poupanca",
            saldoInicial = 0m,
            dataSaldoInicial = "2026-04-01",
            ativo = true
        });
        resposta.EnsureSuccessStatusCode();
        var payload = await resposta.Content.ReadFromJsonAsync<IdResponse>();
        return payload!.Id;
    }

    private sealed record IdResponse(Guid Id);

    // ── Estorno de baixa ─────────────────────────────────────────────────────

    [Fact]
    public async Task Estornar_BaixaTotal_DeveReabrirContaECancelarMovimentacao()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var id = await CriarDespesaAsync(scope.ServiceProvider, "Conta de luz", 180.50m);
            await ConfirmarAsync(scope.ServiceProvider, "liquidar_lancamento", new { lancamento = id.ToString() });

            var resumo = await ChamarAsync(scope.ServiceProvider, "estornar_lancamento", new { id = id.ToString() });
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            Preenchido(resumo, "valorBaixado").Should().Be("R$ 180,50");

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "estornar_lancamento", new { id = id.ToString() });
            concluido["resultado"]!["id"]!.GetValue<string>().Should().Be(id.ToString());

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id);
            conta.StatusContaId.Should().NotBe(StatusConta.LiquidadaId);
            conta.DataLiquidacao.Should().BeNull();
            (await db.MovimentacoesFinanceiras.AsNoTracking()
                .Where(m => m.ContaPagarId == id && m.Natureza == NaturezaMovimentacao.Realizada)
                .AllAsync(m => m.StatusMovimentacaoId == StatusMovimentacao.CanceladaId)).Should().BeTrue();

            // Depois do estorno, alterar volta a ser possível (era o bloqueio "pela tela").
            var alteracao = await ConfirmarAsync(novo.ServiceProvider, "alterar_lancamento",
                new { id = id.ToString(), descricao = "Conta de luz corrigida" });
            alteracao["resultado"]!["descricao"]!.GetValue<string>().Should().Be("Conta de luz corrigida");
        }
    }

    [Fact]
    public async Task Estornar_ParcialERecebimento_DevemReabrir()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var id = await CriarDespesaAsync(scope.ServiceProvider, "Escola", 1000m);
            await ConfirmarAsync(scope.ServiceProvider, "liquidar_lancamento", new { lancamento = id.ToString(), valor = 400 });

            var resumo = await ChamarAsync(scope.ServiceProvider, "estornar_lancamento", new { id = id.ToString(), tipo = "pagar" });
            Preenchido(resumo, "valorBaixado").Should().Be("R$ 400,00");
            await ConfirmarAsync(scope.ServiceProvider, "estornar_lancamento", new { id = id.ToString(), tipo = "pagar" });

            var criada = await ConfirmarAsync(scope.ServiceProvider, "criar_recebimento",
                new { descricao = "Honorários", valor = 750, pagador = "Cliente Fase 3", formaPagamento = "Pix manual" });
            var idReceber = criada["resultado"]!["id"]!.GetValue<string>();
            await ConfirmarAsync(scope.ServiceProvider, "liquidar_lancamento", new { lancamento = idReceber, tipo = "receber" });
            await ConfirmarAsync(scope.ServiceProvider, "estornar_lancamento", new { id = idReceber, tipo = "receber" });

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id)).StatusContaId
                .Should().NotBe(StatusConta.ParcialId).And.NotBe(StatusConta.LiquidadaId);
            (await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Id == Guid.Parse(idReceber))).StatusContaId
                .Should().NotBe(StatusConta.LiquidadaId);
        }
    }

    [Fact]
    public async Task Estornar_SemBaixaOuCancelado_DeveExplicarBloqueio()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var aberta = await CriarDespesaAsync(scope.ServiceProvider, "Internet", 120m);
            var semBaixa = await ChamarAsync(scope.ServiceProvider, "estornar_lancamento", new { id = aberta.ToString() });
            Status(semBaixa).Should().Be("incompleto");
            semBaixa["faltando"]![0]!["mensagem"]!.GetValue<string>().Should().Contain("liquidada ou com pagamento parcial");

            await ConfirmarAsync(scope.ServiceProvider, "cancelar_lancamento", new { id = aberta.ToString() });
            var cancelada = await ChamarAsync(scope.ServiceProvider, "estornar_lancamento", new { id = aberta.ToString() });
            Status(cancelada).Should().Be("incompleto");

            var inexistente = await ChamarAsync(scope.ServiceProvider, "estornar_lancamento", new { id = Guid.NewGuid().ToString() });
            Campos(inexistente).Should().Contain("id");
        }
    }

    // ── Alterar completo ─────────────────────────────────────────────────────

    [Fact]
    public async Task Alterar_TodosOsCamposDoFormulario_DeveGravarPeloServicoDaTela()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var id = await CriarDespesaAsync(scope.ServiceProvider, "Serviço avulso", 1000m);

            var args = new
            {
                id = id.ToString(),
                descricao = "Serviço avulso corrigido",
                valor = 1200,
                desconto = 100,
                juros = 30,
                multa = 20,
                dataEmissao = "2026-12-01",
                dataVencimento = DateTime.UtcNow.AddDays(10).ToString("yyyy-MM-dd"),
                numeroDocumento = "NF-123",
                recebedor = "Cliente Fase 3",
                pagador = "Membro Fase 3",
                formaPagamento = "Debito automatico",
                contaBancaria = "Conta operacional",
                observacao = "corrigido pelo assistente",
                rateios = new[]
                {
                    new { categoria = "Administrativo", valor = 700 },
                    new { categoria = "Despesa Operacional", valor = 450 }
                }
            };

            var resumo = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", args);
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            Preenchido(resumo, "rateios").Should().Contain("Administrativo").And.Contain("Despesa Operacional");
            Preenchido(resumo, "recebedor").Should().Contain("Cliente Fase 3");

            await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento", args);

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id);
            conta.Descricao.Should().Be("Serviço avulso corrigido");
            conta.ValorOriginal.Should().Be(1200m);
            conta.ValorDesconto.Should().Be(100m);
            conta.ValorJuros.Should().Be(30m);
            conta.ValorMulta.Should().Be(20m);
            conta.ValorLiquido.Should().Be(1150m);
            conta.DataEmissao.Should().Be(new DateOnly(2026, 12, 1));
            conta.NumeroDocumento.Should().Be("NF-123");
            conta.RecebedorId.Should().Be(fixture.PagadorId);
            conta.PagadorId.Should().Be(fixture.MembroId);
            conta.FormaPagamentoId.Should().Be(fixture.FormaPagamentoAutoId);
            conta.ContaBancariaId.Should().Be(fixture.ContaBancariaId);
            conta.Observacao.Should().Be("corrigido pelo assistente");

            var rateios = await db.RateiosContaGerencial.AsNoTracking()
                .Where(r => r.ContaPagarId == id).ToListAsync();
            rateios.Should().HaveCount(2);
            rateios.Sum(r => r.Valor).Should().Be(1150m);
            rateios.Should().Contain(r => r.ContaGerencialId == fixture.ContaGerencialAdministrativaId && r.Valor == 700m);
            rateios.Should().Contain(r => r.ContaGerencialId == fixture.ContaGerencialDespesaId && r.Valor == 450m);
        }
    }

    [Fact]
    public async Task Alterar_Receber_ContraparteFormaEDocumento()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var criada = await ConfirmarAsync(scope.ServiceProvider, "criar_recebimento",
                new { descricao = "Consultoria", valor = 900, pagador = "Cliente Fase 3", formaPagamento = "Pix manual" });
            var id = criada["resultado"]!["id"]!.GetValue<string>();

            await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento", new
            {
                id,
                tipo = "receber",
                pagador = "Fornecedor Fase 3",
                recebedor = "Membro Fase 3",
                desconto = 50,
                numeroDocumento = "REC-9",
                dataEmissao = "2026-12-02"
            });

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Id == Guid.Parse(id));
            conta.PagadorId.Should().Be(fixture.RecebedorId);
            conta.RecebedorId.Should().Be(fixture.MembroId);
            conta.ValorDesconto.Should().Be(50m);
            conta.ValorLiquido.Should().Be(850m);
            conta.NumeroDocumento.Should().Be("REC-9");
            conta.DataEmissao.Should().Be(new DateOnly(2026, 12, 2));
        }
    }

    [Fact]
    public async Task Alterar_Cartao_EntrarETirarDoCartao()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var id = await CriarDespesaAsync(scope.ServiceProvider, "Fone", 300m);

            // Sem forma de cartão, só o cartão não basta (regra da tela).
            var semForma = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento",
                new { id = id.ToString(), cartao = "4242" });
            Campos(semForma).Should().Contain("formaPagamento");

            await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento", new
            {
                id = id.ToString(),
                formaPagamento = "Cartao de credito",
                cartao = "4242",
                dataCompra = DateTime.UtcNow.ToString("yyyy-MM-dd")
            });

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var noCartao = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id);
            noCartao.CartaoId.Should().Be(fixture.CartaoId);
            noCartao.StatusContaId.Should().Be(StatusConta.EmFaturaId);

            await ConfirmarAsync(novo.ServiceProvider, "alterar_lancamento", new
            {
                id = id.ToString(),
                removerCartao = true,
                formaPagamento = "Pix manual",
                dataVencimento = DateTime.UtcNow.AddDays(7).ToString("yyyy-MM-dd")
            });

            await using var outro = NovoEscopo();
            var db2 = outro.ServiceProvider.GetRequiredService<IAppDbContext>();
            var foraDoCartao = await db2.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id);
            foraDoCartao.CartaoId.Should().BeNull();
            foraDoCartao.FormaPagamentoId.Should().Be(fixture.FormaPagamentoManualId);
            foraDoCartao.StatusContaId.Should().NotBe(StatusConta.EmFaturaId);
        }
    }

    [Fact]
    public async Task Alterar_BloqueiosEValidacoes_DevemVirarPendencias()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var id = await CriarDespesaAsync(scope.ServiceProvider, "Curso", 600m, new { parcelas = 3 });

            // Parcelamento não muda na edição (mesmo bloqueio do serviço da tela).
            var parcelas = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento",
                new { id = id.ToString(), parcelas = 6 });
            Campos(parcelas).Should().Contain("parcelas");
            parcelas["faltando"]![0]!["mensagem"]!.GetValue<string>().Should().Contain("Não é permitido alterar o parcelamento");

            // Rateio que não fecha o líquido.
            var rateio = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", new
            {
                id = id.ToString(),
                rateios = new[] { new { categoria = "Administrativo", valor = 100 } }
            });
            Campos(rateio).Should().Contain("rateios");

            // Categoria e rateios ao mesmo tempo.
            var ambos = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", new
            {
                id = id.ToString(),
                categoria = "Administrativo",
                rateios = new[] { new { categoria = "Administrativo", valor = 200 } }
            });
            Campos(ambos).Should().Contain("rateios");

            // Desconto maior que o valor: líquido não positivo.
            var liquido = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento",
                new { id = id.ToString(), desconto = 500 });
            Campos(liquido).Should().Contain("valor");

            // Liquidado continua bloqueado, agora apontando para o estorno.
            var avulsa = await CriarDespesaAsync(scope.ServiceProvider, "Padaria", 50m);
            await ConfirmarAsync(scope.ServiceProvider, "liquidar_lancamento", new { lancamento = avulsa.ToString() });
            var liquidada = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento",
                new { id = avulsa.ToString(), descricao = "Padaria 2" });
            liquidada["faltando"]![0]!["mensagem"]!.GetValue<string>().Should().Contain("estornar_lancamento");
        }
    }

    [Fact]
    public async Task Alterar_LimparDocumentoEObservacao_ComTraco()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var id = await CriarDespesaAsync(scope.ServiceProvider, "Assinatura", 80m);
            await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento",
                new { id = id.ToString(), numeroDocumento = "DOC-1", observacao = "obs" });
            await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento",
                new { id = id.ToString(), numeroDocumento = "-", observacao = "-" });

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id);
            conta.NumeroDocumento.Should().BeNull();
            conta.Observacao.Should().BeNull();
        }
    }

    // ── Liquidar completo ────────────────────────────────────────────────────

    [Fact]
    public async Task Liquidar_CancelarRestante_DeveLiquidarPeloValorBaixado()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var id = await CriarDespesaAsync(scope.ServiceProvider, "Escola", 1000m);

            var resumo = await ChamarAsync(scope.ServiceProvider, "liquidar_lancamento",
                new { lancamento = id.ToString(), valor = 400, cancelarRestante = true });
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            resumo["avisos"]!.AsArray().Select(a => a!.GetValue<string>())
                .Should().Contain(a => a.Contains("restante de R$ 600,00 será cancelado"));

            await ConfirmarAsync(scope.ServiceProvider, "liquidar_lancamento",
                new { lancamento = id.ToString(), valor = 400, cancelarRestante = true });

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id);
            conta.StatusContaId.Should().Be(StatusConta.LiquidadaId);
            conta.ValorLiquido.Should().Be(400m);
        }
    }

    [Fact]
    public async Task Liquidar_MeiosDivididos_DeveGerarMovimentacaoPorConta()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var poupancaId = await CriarContaBancariaExtraAsync("Poupança reserva");
            var id = await CriarDespesaAsync(scope.ServiceProvider, "Geladeira", 1000m);

            await using var novo = NovoEscopo();
            var args = new
            {
                lancamento = id.ToString(),
                formaPagamento = "Pix manual",
                meiosPagamento = new[]
                {
                    new { contaBancaria = "Conta operacional", valor = 600, formaPagamento = (string?)"Pix manual" },
                    new { contaBancaria = "Poupança reserva", valor = 400, formaPagamento = (string?)null }
                }
            };

            var resumo = await ChamarAsync(novo.ServiceProvider, "liquidar_lancamento", args);
            Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            Preenchido(resumo, "meiosPagamento").Should().Contain("Conta operacional").And.Contain("Poupança reserva");
            Preenchido(resumo, "formaPagamento").Should().Be("Pix manual");

            await ConfirmarAsync(novo.ServiceProvider, "liquidar_lancamento", args);

            await using var outro = NovoEscopo();
            var db = outro.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id);
            conta.StatusContaId.Should().Be(StatusConta.LiquidadaId);
            var movimentos = await db.MovimentacoesFinanceiras.AsNoTracking()
                .Where(m => m.ContaPagarId == id && m.Natureza == NaturezaMovimentacao.Realizada
                    && m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
                .ToListAsync();
            movimentos.Should().HaveCount(2);
            movimentos.Should().Contain(m => m.ContaBancariaId == fixture.ContaBancariaId && m.Valor == 600m);
            movimentos.Should().Contain(m => m.ContaBancariaId == poupancaId && m.Valor == 400m);
        }
    }

    [Fact]
    public async Task Liquidar_MeiosQueNaoFechamEDataFutura_DevemVirarPendencias()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var id = await CriarDespesaAsync(scope.ServiceProvider, "TV", 2000m);

            var meios = await ChamarAsync(scope.ServiceProvider, "liquidar_lancamento", new
            {
                lancamento = id.ToString(),
                meiosPagamento = new[] { new { contaBancaria = "Conta operacional", valor = 1500 } }
            });
            Campos(meios).Should().Contain("meiosPagamento");

            var futura = await ChamarAsync(scope.ServiceProvider, "liquidar_lancamento", new
            {
                lancamento = id.ToString(),
                data = DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd")
            });
            Campos(futura).Should().Contain("data");

            var cancelarSemRestante = await ChamarAsync(scope.ServiceProvider, "liquidar_lancamento", new
            {
                lancamento = id.ToString(),
                cancelarRestante = true
            });
            Campos(cancelarSemRestante).Should().Contain("cancelarRestante");
        }
    }

    [Fact]
    public async Task Liquidar_AtualizarValorConta_ComDescontoNaBaixa()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var id = await CriarDespesaAsync(scope.ServiceProvider, "Condomínio", 500m);

            await ConfirmarAsync(scope.ServiceProvider, "liquidar_lancamento", new
            {
                lancamento = id.ToString(),
                valor = 450,
                atualizarValorConta = true,
                formaPagamento = "Debito automatico"
            });

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id);
            conta.StatusContaId.Should().Be(StatusConta.LiquidadaId);
            conta.ValorLiquido.Should().Be(450m);
        }
    }

    [Fact]
    public async Task Liquidar_AtualizarRecorrencia_LevaNovoValorParaFuturas()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var hoje = DateOnly.FromDateTime(DateTime.UtcNow);
            var emissao = new DateOnly(hoje.Year, hoje.Month, 1);
            var vencimento = emissao.AddDays(14);
            var comandos = scope.ServiceProvider.GetRequiredService<IContaPagarCommandService>();
            var criada = await comandos.CriarAsync(
                ApiTestClient.NovaContaPagar(fixture, 100m, emissao, vencimento, "Assinatura recorrente",
                    recorrencia: new RecorrenciaConfigRequest(
                        Contracts.Financeiro.Common.TipoPeriodicidadeRecorrencia.Mensal, Contracts.Financeiro.Common.TipoDiaRecorrencia.DiaFixo, 15, emissao, null, true, null)),
                CancellationToken.None);

            await ConfirmarAsync(scope.ServiceProvider, "liquidar_lancamento", new
            {
                lancamento = criada.Id.ToString(),
                valor = 120,
                atualizarRecorrencia = true
            });

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var futuras = await db.ContasPagar.AsNoTracking()
                .Where(c => c.Descricao == "Assinatura recorrente" && c.Id != criada.Id
                    && c.StatusContaId != StatusConta.CanceladaId && c.StatusContaId != StatusConta.LiquidadaId)
                .ToListAsync();
            futuras.Should().NotBeEmpty();
            futuras.Should().OnlyContain(c => c.ValorLiquido == 120m);
        }
    }
}
