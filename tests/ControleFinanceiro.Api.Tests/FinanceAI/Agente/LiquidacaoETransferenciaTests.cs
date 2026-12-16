using System.Net.Http.Json;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

public sealed class LiquidacaoETransferenciaTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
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

    [Fact]
    public async Task Liquidar_PelaDescricao_DeveBaixarSaldoTotalNaContaUnica()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var id = await CriarDespesaAsync(scope.ServiceProvider, "Conta de luz", 180.50m);

            var args = new { lancamento = "conta de luz" };
            var resumo = await ChamarAsync(scope.ServiceProvider, "liquidar_lancamento", args);
            Preenchido(resumo, "valor").Should().Be("R$ 180,50");
            Origem(resumo, "contaBancaria").Should().NotBeNull();

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "liquidar_lancamento", args);
            concluido["resultado"]!["id"]!.GetValue<string>().Should().Be(id.ToString());

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id);
            conta.StatusContaId.Should().Be(StatusConta.LiquidadaId);
            (await db.MovimentacoesFinanceiras.AsNoTracking().AnyAsync(m => m.ContaPagarId == id && m.ContaBancariaId == fixture.ContaBancariaId))
                .Should().BeTrue();
        }
    }

    [Fact]
    public async Task Liquidar_LancamentoForaDaJanelaDeVencimento_AindaDeveSerEncontrado()
    {
        // PERF-07: a busca começa pela janela de vencimento, mas não pode perder um lançamento distante.
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var id = await CriarDespesaAsync(scope.ServiceProvider, "Seguro anual do carro", 2400m,
                new { vencimento = DateTime.UtcNow.AddDays(200).ToString("yyyy-MM-dd") });
            await CriarDespesaAsync(scope.ServiceProvider, "Mensalidade academia", 120m);

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "liquidar_lancamento", new { lancamento = "seguro anual do carro" });

            concluido["resultado"]!["id"]!.GetValue<string>().Should().Be(id.ToString());
        }
    }

    [Fact]
    public async Task Liquidar_ValorMenor_DeveSerParcialEDepoisLimitarAoSaldo()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var id = await CriarDespesaAsync(scope.ServiceProvider, "Escola", 1000m);

            var parcial = new { lancamento = id.ToString(), valor = 400 };
            var resumo = await ChamarAsync(scope.ServiceProvider, "liquidar_lancamento", parcial);
            resumo["avisos"]!.AsArray().Select(a => a!.GetValue<string>()).Should().Contain(a => a.Contains("restará R$ 600,00"));
            await ConfirmarAsync(scope.ServiceProvider, "liquidar_lancamento", parcial);

            await using var novo = NovoEscopo();
            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id)).StatusContaId.Should().Be(StatusConta.ParcialId);

            var saldo = await ChamarAsync(novo.ServiceProvider, "liquidar_lancamento", new { lancamento = "escola" });
            Preenchido(saldo, "valor").Should().Be("R$ 600,00");

            var aMais = await ChamarAsync(novo.ServiceProvider, "liquidar_lancamento", new { lancamento = "escola", valor = 700 });
            Campos(aMais).Should().Contain("valor");
        }
    }

    [Fact]
    public async Task Liquidar_ValorMaiorSemBaixas_DeveAvisarJuros()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            await CriarDespesaAsync(scope.ServiceProvider, "Condomínio", 500m);

            var resumo = await ChamarAsync(scope.ServiceProvider, "liquidar_lancamento", new { lancamento = "condominio", valor = 520, tipo = "despesa" });

            resumo["avisos"]!.AsArray().Select(a => a!.GetValue<string>()).Should().Contain(a => a.Contains("juros/multa"));
        }
    }

    [Fact]
    public async Task Liquidar_SerieParcelada_DeveEscolherAMaisAntiga()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            await CriarDespesaAsync(scope.ServiceProvider, "Curso de inglês", 300m, new { parcelas = 3 });

            var resumo = await ChamarAsync(scope.ServiceProvider, "liquidar_lancamento", new { lancamento = "curso de ingles" });

            resumo["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            Preenchido(resumo, "valor").Should().Be("R$ 100,00");
            resumo["avisos"]!.AsArray().Select(a => a!.GetValue<string>()).Should().Contain(a => a.Contains("ocorrências em aberto"));
        }
    }

    [Fact]
    public async Task Liquidar_DescricoesDiferentes_DevePerguntarQual()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            await CriarDespesaAsync(scope.ServiceProvider, "Aluguel apartamento", 2000m);
            await CriarDespesaAsync(scope.ServiceProvider, "Aluguel garagem", 200m);

            var resposta = await ChamarAsync(scope.ServiceProvider, "liquidar_lancamento", new { lancamento = "aluguel" });

            resposta["status"]!.GetValue<string>().Should().Be("incompleto", resposta.ToJsonString());
            resposta["faltando"]![0]!["opcoes"]!.AsArray().Should().HaveCount(2);
        }
    }

    [Fact]
    public async Task Liquidar_EntradasInvalidas_DevemVirarPendencias()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var semLancamento = await ChamarAsync(scope.ServiceProvider, "liquidar_lancamento", new { tipo = "outro" });
            Campos(semLancamento).Should().Contain(["tipo", "lancamento"]);

            var naoEncontrado = await ChamarAsync(scope.ServiceProvider, "liquidar_lancamento", new { lancamento = Guid.NewGuid().ToString() });
            naoEncontrado["faltando"]![0]!["mensagem"]!.GetValue<string>().Should().StartWith("Não encontrei lançamento com ID");

            var semParecido = await ChamarAsync(scope.ServiceProvider, "liquidar_lancamento", new { lancamento = "xyzw inexistente" });
            semParecido["faltando"]![0]!["mensagem"]!.GetValue<string>().Should().Contain("buscar_contas_a_pagar");
        }
    }

    [Fact]
    public async Task Liquidar_CompraNoCartaoOuJaLiquidada_DeveExplicarMotivo()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var cartao = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento",
                new { descricao = "Fone", valor = 90, recebedor = "Fornecedor Fase 3", categoria = "Administrativo", cartao = "4242" });
            var idCartao = cartao["resultado"]!["id"]!.GetValue<string>();
            var paga = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento",
                new { descricao = "Padaria", valor = 9, recebedor = "Fornecedor Fase 3", categoria = "Administrativo", formaPagamento = "Pix manual", pago = true });
            var idPaga = paga["resultado"]!["id"]!.GetValue<string>();

            var respostaCartao = await ChamarAsync(scope.ServiceProvider, "liquidar_lancamento", new { lancamento = idCartao });
            respostaCartao["faltando"]![0]!["mensagem"]!.GetValue<string>().Should().Contain("fatura");

            var respostaPaga = await ChamarAsync(scope.ServiceProvider, "liquidar_lancamento", new { lancamento = idPaga });
            respostaPaga["faltando"]![0]!["mensagem"]!.GetValue<string>().Should().Contain("já está liquidado");
        }
    }

    [Fact]
    public async Task Liquidar_Recebimento_DeveBaixarContaAReceber()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var criada = await ConfirmarAsync(scope.ServiceProvider, "criar_recebimento",
                new { descricao = "Honorários", valor = 750, pagador = "Cliente Fase 3", formaPagamento = "Pix manual" });
            var id = Guid.Parse(criada["resultado"]!["id"]!.GetValue<string>());

            await ConfirmarAsync(scope.ServiceProvider, "liquidar_lancamento", new { lancamento = "honorarios", tipo = "receber", data = "hoje" });

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Id == id)).StatusContaId.Should().Be(StatusConta.LiquidadaId);
        }
    }

    [Fact]
    public async Task Transferencia_EntreContas_DeveGravarComNomes()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            using (var client = Factory.CreateClient())
            {
                var resposta = await client.PostAsJsonAsync("/api/v1/contas-bancarias", new
                {
                    nome = "Poupança reserva",
                    banco = "Banco Exemplo",
                    agencia = "0001",
                    numeroConta = "99999-9",
                    tipoConta = "Poupanca",
                    saldoInicial = 0m,
                    dataSaldoInicial = "2026-04-01",
                    ativo = true
                });
                resposta.EnsureSuccessStatusCode();
            }

            await using var novo = NovoEscopo();
            var args = new { contaOrigem = "conta operacional", contaDestino = "poupanca reserva", valor = "250", descricao = "Reserva" };
            var resumo = await ChamarAsync(novo.ServiceProvider, "criar_transferencia", args);
            Preenchido(resumo, "contaDestino").Should().Be("Poupança reserva");

            var concluido = await ConfirmarAsync(novo.ServiceProvider, "criar_transferencia", args);
            concluido["resultado"]!["para"]!.GetValue<string>().Should().Be("Poupança reserva");
            concluido["resultado"]!["valor"]!.GetValue<decimal>().Should().Be(250m);
        }
    }

    [Fact]
    public async Task Transferencia_MesmaContaOuIncompleta_DeveTerPendencias()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var mesma = await ChamarAsync(scope.ServiceProvider, "criar_transferencia",
                new { contaOrigem = "Conta operacional", contaDestino = "Conta operacional", valor = 10 });
            Campos(mesma).Should().Contain("contaDestino");

            var incompleta = await ChamarAsync(scope.ServiceProvider, "criar_transferencia", new { valor = -5 });
            Campos(incompleta).Should().Contain("valor");
        }
    }

    [Fact]
    public async Task EditarTransferencia_PeloIdDaPerna_DeveAtualizarAsDuasMovimentacoes()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            using (var client = Factory.CreateClient())
                await client.CriarContaBancariaAsync("Poupanca edicao", saldoInicial: 0m);

            await using var novo = NovoEscopo();
            var criada = await ConfirmarAsync(novo.ServiceProvider, "criar_transferencia",
                new { contaOrigem = "conta operacional", contaDestino = "poupanca edicao", valor = "100", data = "2026-06-10" });
            var transferenciaId = Guid.Parse(criada["resultado"]!["id"]!.GetValue<string>());

            var db = novo.ServiceProvider.GetRequiredService<IAppDbContext>();
            var entradaId = await db.MovimentacoesFinanceiras.AsNoTracking()
                .Where(m => m.TransferenciaId == transferenciaId && m.Tipo == TipoMovimentacao.Entrada)
                .Select(m => m.Id).SingleAsync();

            var semCampos = await ChamarAsync(novo.ServiceProvider, "editar_transferencia", new { id = entradaId.ToString() });
            Campos(semCampos).Should().Contain("valor");

            var mesma = await ChamarAsync(novo.ServiceProvider, "editar_transferencia",
                new { id = entradaId.ToString(), contaDestino = "conta operacional" });
            Campos(mesma).Should().Contain("contaDestino");

            var args = new { id = entradaId.ToString(), valor = "180", data = "2026-06-11", observacao = "Ajuste" };
            var resumo = await ChamarAsync(novo.ServiceProvider, "editar_transferencia", args);
            Preenchido(resumo, "valor").Should().Be("R$ 180,00");

            var concluido = await ConfirmarAsync(novo.ServiceProvider, "editar_transferencia", args);
            concluido["resultado"]!["valor"]!.GetValue<decimal>().Should().Be(180m);

            await using var leitura = NovoEscopo();
            var pernas = await leitura.ServiceProvider.GetRequiredService<IAppDbContext>().MovimentacoesFinanceiras.AsNoTracking()
                .Where(m => m.TransferenciaId == transferenciaId).ToListAsync();
            pernas.Should().HaveCount(2).And.OnlyContain(m => m.Valor == 180m && m.DataMovimentacao == new DateOnly(2026, 6, 11) && m.Observacao == "Ajuste");
            pernas.Single(m => m.Tipo == TipoMovimentacao.Saida).ContaBancariaId.Should().Be(fixture.ContaBancariaId);
        }
    }

    [Fact]
    public async Task EditarTransferencia_IdInvalidoOuDeContaAPagar_DeveTerPendenciaNoId()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var contaId = await CriarDespesaAsync(scope.ServiceProvider, "Conta de agua", 80m);
            await ConfirmarAsync(scope.ServiceProvider, "liquidar_lancamento", new { lancamento = "conta de agua" });
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var movId = await db.MovimentacoesFinanceiras.AsNoTracking().Where(m => m.ContaPagarId == contaId).Select(m => m.Id).FirstAsync();

            var vinculada = await ChamarAsync(scope.ServiceProvider, "editar_transferencia", new { id = movId.ToString(), valor = 10 });
            Campos(vinculada).Should().Contain("id");
            vinculada.ToJsonString().Should().Contain("use o estorno");

            Campos(await ChamarAsync(scope.ServiceProvider, "editar_transferencia", new { id = Guid.NewGuid().ToString(), valor = 10 }))
                .Should().Contain("id");
            Campos(await ChamarAsync(scope.ServiceProvider, "editar_transferencia", new { id = "abc", valor = 10 }))
                .Should().Contain("id");
        }
    }
}
