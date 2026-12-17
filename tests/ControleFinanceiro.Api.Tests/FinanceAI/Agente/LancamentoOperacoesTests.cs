using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

public sealed class LancamentoOperacoesTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    private static DateOnly Hoje => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3));

    [Fact]
    public async Task Despesa_ComNomes_DeveResolverConfirmarEGravarPeloServicoDaTela()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var args = new
            {
                descricao = "Mercado da esquina",
                valor = "45,90",
                recebedor = "fornecedor fase 3",
                categoria = "despesa operacional",
                formaPagamento = "pix"
            };

            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", args);
            resumo["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao");
            resumo["resumo"]!.GetValue<string>().Should().Contain("Recebedor: Fornecedor Fase 3").And.Contain("Forma de pagamento: Pix manual");
            Origem(resumo, "data").Should().Be("padrão");

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", args);
            var id = Guid.Parse(concluido["resultado"]!["id"]!.GetValue<string>());

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id);
            conta.Origem.Should().Be(OrigemLancamento.AgenteIA);
            conta.ValorLiquido.Should().Be(45.90m);
            conta.RecebedorId.Should().Be(fixture.RecebedorId);
            conta.FormaPagamentoId.Should().Be(fixture.FormaPagamentoManualId);
            conta.StatusContaId.Should().NotBe(StatusConta.LiquidadaId);
            (await db.RateiosContaGerencial.AsNoTracking().Where(r => r.ContaPagarId == id).ToListAsync())
                .Should().ContainSingle(r => r.ContaGerencialId == fixture.ContaGerencialDespesaId && r.Valor == 45.90m);
        }
    }

    [Fact]
    public async Task Despesa_ComDataFutura_DeveAvisarQueAEmissaoFicaHoje()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var data = Hoje.AddDays(5);
            var args = new
            {
                descricao = "Conserto agendado",
                valor = 80,
                data = data.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                recebedor = "Fornecedor Fase 3",
                categoria = "Administrativo",
                formaPagamento = "pix"
            };

            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", args);
            resumo["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            resumo["avisos"]!.AsArray().Select(a => a!.GetValue<string>())
                .Should().Contain(a => a.Contains("emissão hoje") && a.Contains(data.ToString("dd/MM", System.Globalization.CultureInfo.InvariantCulture)));

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", args);
            var id = Guid.Parse(concluido["resultado"]!["id"]!.GetValue<string>());
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id);
            conta.DataEmissao.Should().BeOnOrBefore(Hoje.AddDays(1));
            conta.DataVencimento.Should().Be(data);
        }
    }

    [Fact]
    public async Task Despesa_NoCartao_DeveInferirFormaEMostrarFatura()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var args = new { descricao = "Tênis", valor = 300, parcelas = 3, recebedor = "Fornecedor Fase 3", categoria = "Administrativo", cartao = "4242" };

            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", args);
            resumo["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            Preenchido(resumo, "formaPagamento").Should().Be("Cartao de credito");
            Preenchido(resumo, "fatura").Should().Contain("vence");
            Preenchido(resumo, "parcelas").Should().Contain("3x de");

            await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", args);

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var parcelas = await db.ContasPagar.AsNoTracking().Where(c => c.Descricao.StartsWith("Tênis")).ToListAsync();
            parcelas.Should().HaveCount(3);
            parcelas.Should().OnlyContain(c => c.CartaoId == fixture.CartaoId && c.StatusContaId == StatusConta.EmFaturaId);
        }
    }

    [Fact]
    public async Task Despesa_Incompleta_DeveListarSoOQueFaltaComOpcoes()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var resposta = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new { descricao = "Padaria do Zé", valor = 12 });

            resposta["status"]!.GetValue<string>().Should().Be("incompleto");
            Campos(resposta).Should().BeEquivalentTo("recebedor", "categoria", "formaPagamento");
            var categoria = resposta["faltando"]!.AsArray().Single(p => p!["campo"]!.GetValue<string>() == "categoria");
            categoria!["opcoes"]!.AsArray().Select(o => o!["rotulo"]!.GetValue<string>()).Should().BeEquivalentTo("Administrativo", "Despesa Operacional");
        }
    }

    [Fact]
    public async Task Despesa_ComFornecedorNovo_DeveCadastrarComoRecebedor()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var args = new { descricao = "Pão", valor = 12, recebedor = "Padaria do Zé", categoria = "Administrativo", formaPagamento = "Pix manual" };

            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", args);
            resumo["avisos"]!.AsArray().Select(a => a!.GetValue<string>()).Should().Contain(a => a.Contains("será registrado como pessoa avulsa (fornecedor)"));

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", args);
            concluido["resultado"]!["recebedorCadastrado"]!.GetValue<bool>().Should().BeTrue();

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var pessoa = await db.Pessoas.AsNoTracking().SingleAsync(p => p.Nome == "Padaria do Zé");
            pessoa.EhRecebedor.Should().BeTrue();
            pessoa.EhPagador.Should().BeFalse();
            pessoa.TipoPessoa.Should().Be(TipoPessoa.Juridica);
            // Nome novo num lançamento vira avulsa (nunca cadastrada); a categoria fica no histórico da conta.
            pessoa.Status.Should().Be(StatusPessoa.Avulsa);
            var contaId = (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.RecebedorId == pessoa.Id)).Id;
            (await db.RateiosContaGerencial.AsNoTracking().Where(r => r.ContaPagarId == contaId).Select(r => r.ContaGerencialId).ToListAsync())
                .Should().ContainSingle().Which.Should().Be(fixture.ContaGerencialAdministrativaId);
        }
    }

    [Fact]
    public async Task Despesa_ComNomeParecido_DevePerguntarAntesDeCadastrar()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var args = new { descricao = "Serviço", valor = 99, recebedor = "Fornecedor Fase 4", categoria = "Administrativo", formaPagamento = "Pix manual" };

            var resposta = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", args);
            resposta["status"]!.GetValue<string>().Should().Be("incompleto");
            var pendencia = resposta["faltando"]![0]!;
            pendencia["campo"]!.GetValue<string>().Should().Be("recebedor");
            pendencia["mensagem"]!.GetValue<string>().Should().Contain("cadastrarRecebedor=true");
            pendencia["opcoes"]!.AsArray().Select(o => o!["rotulo"]!.GetValue<string>()).Should().Contain("Fornecedor Fase 3");

            var confirmado = await ChamarAsync(scope.ServiceProvider, "criar_lancamento",
                new { args.descricao, args.valor, args.recebedor, args.categoria, args.formaPagamento, cadastrarRecebedor = true });
            confirmado["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao");
            Preenchido(confirmado, "recebedor").Should().Be("Fornecedor Fase 4 (avulsa)");
        }
    }

    [Fact]
    public async Task Despesa_SemCategoriaEForma_DeveUsarHistoricoDoFornecedor()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento",
                new { descricao = "Primeira compra", valor = 50, recebedor = "Fornecedor Fase 3", categoria = "Administrativo", formaPagamento = "Pix manual" });

            await using var novo = NovoEscopo();
            var resumo = await ChamarAsync(novo.ServiceProvider, "criar_lancamento", new { descricao = "Segunda compra", valor = 10, recebedor = "Fornecedor Fase 3" });

            resumo["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            Preenchido(resumo, "categoria").Should().Be("Administrativo");
            Origem(resumo, "categoria").Should().Be("sugerido pelo histórico");
            Preenchido(resumo, "formaPagamento").Should().Be("Pix manual");
        }
    }

    [Fact]
    public async Task Despesa_JaPaga_DeveLiquidarNaContaUnica()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var args = new { descricao = "Farmácia", valor = 30, recebedor = "Fornecedor Fase 3", categoria = "Administrativo", formaPagamento = "Pix manual", pago = true };

            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", args);
            Origem(resumo, "contaBancaria").Should().Be("única opção cadastrada");

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", args);
            concluido["resultado"]!["liquidada"]!.GetValue<bool>().Should().BeTrue();

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var id = Guid.Parse(concluido["resultado"]!["id"]!.GetValue<string>());
            (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == id)).StatusContaId.Should().Be(StatusConta.LiquidadaId);
            (await db.MovimentacoesFinanceiras.AsNoTracking().AnyAsync(m => m.ContaPagarId == id && m.ContaBancariaId == fixture.ContaBancariaId))
                .Should().BeTrue();
        }
    }

    [Fact]
    public async Task Despesa_FaturaFechada_DevePerguntarEDepoisLancarNaProxima()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var competencia = FaturaCartaoCompetencia.Calcular(Hoje, 10, 20);
            var fatura = FaturaCartao.Criar(fixture.CartaoId, competencia.Competencia, competencia.DataFechamento, competencia.DataVencimento, 1m, null);
            fatura.Fechar();
            db.FaturasCartao.Add(fatura);
            await db.SaveChangesAsync();
            db.LimparChangeTracker();

            var args = new { descricao = "Livro", valor = 80, recebedor = "Fornecedor Fase 3", categoria = "Administrativo", cartao = "Cartao Fase 3" };
            var pergunta = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", args);
            Campos(pergunta).Should().Equal("forcarProximaFatura");

            var comForca = new { args.descricao, args.valor, args.recebedor, args.categoria, args.cartao, forcarProximaFatura = "sim" };
            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", comForca);
            Preenchido(resumo, "fatura").Should().Contain("já está fechada");

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", comForca);
            var proxima = FaturaCartaoCompetencia.Calcular(competencia.DataFechamento.AddDays(1), 10, 20);
            concluido["resultado"]!["primeiroVencimento"]!.GetValue<string>().Should().Be(proxima.DataVencimento.ToString("yyyy-MM-dd"));
        }
    }

    [Fact]
    public async Task Despesa_RegrasDeEntrada_DevemVirarPendencias()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var resposta = await ChamarAsync(scope.ServiceProvider, "criar_lancamento",
                new { descricao = new string('x', 201), valor = 0, parcelas = 500, observacao = new string('o', 1001), data = "32/13/2026", recebedor = "Fornecedor Fase 3", categoria = "Administrativo", formaPagamento = "Pix manual", cartao = "4242" });

            Campos(resposta).Should().Contain(["descricao", "valor", "parcelas", "observacao", "data", "formaPagamento"]);
        }
    }

    [Fact]
    public async Task Despesa_RecebedorQueNaoRecebe_DeveExplicar()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            db.Pessoas.Add(Pessoa.Criar("Só Pagador", TipoPessoa.Fisica, null, null, null, null, [], true, ehPagador: true, ehRecebedor: false));
            await db.SaveChangesAsync();

            var resposta = await ChamarAsync(scope.ServiceProvider, "criar_lancamento",
                new { descricao = "x", valor = 1, recebedor = "Só Pagador", categoria = "Administrativo", formaPagamento = "Pix manual" });

            resposta["faltando"]![0]!["mensagem"]!.GetValue<string>().Should().Contain("não está marcado como recebedor");
        }
    }

    [Fact]
    public async Task Despesa_ComoVisualizador_DeveSerNegada()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var resposta = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", new { descricao = "x", valor = 1 }, PapelFamilia.Visualizador);

            resposta["codigo"]!.GetValue<string>().Should().Be(CodigoErroFerramenta.Permissao);
        }
    }

    [Fact]
    public async Task Receita_Recebida_DeveInferirCategoriaUnicaELiquidar()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var args = new { descricao = "Consultoria", valor = "1.500,00", pagador = "Cliente Fase 3", formaPagamento = "pix", recebido = "sim" };

            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_recebimento", args);
            Origem(resumo, "categoria").Should().Be("única opção cadastrada");

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "criar_recebimento", args);
            concluido["resultado"]!["liquidada"]!.GetValue<bool>().Should().BeTrue();

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasReceber.AsNoTracking().SingleAsync();
            conta.PagadorId.Should().Be(fixture.PagadorId);
            conta.ValorLiquido.Should().Be(1500m);
            conta.Origem.Should().Be(OrigemLancamento.AgenteIA);
            conta.StatusContaId.Should().Be(StatusConta.LiquidadaId);
        }
    }

    [Fact]
    public async Task Receita_PagadorNovo_DeveCadastrarComoPagador()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var args = new { descricao = "Venda bicicleta", valor = 800, pagador = "Empresa XPTO", formaPagamento = "Pix manual", vencimento = Hoje.AddDays(10).ToString("dd/MM/yyyy"), parcelas = 2 };

            await ConfirmarAsync(scope.ServiceProvider, "criar_recebimento", args);

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var pessoa = await db.Pessoas.AsNoTracking().SingleAsync(p => p.Nome == "Empresa XPTO");
            pessoa.EhPagador.Should().BeTrue();
            pessoa.EhRecebedor.Should().BeFalse();
            (await db.ContasReceber.AsNoTracking().CountAsync(c => c.PagadorId == pessoa.Id)).Should().Be(2);
        }
    }

    [Fact]
    public async Task Receita_ComFormaCartaoESemPagador_DeveTerPendencias()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var resposta = await ChamarAsync(scope.ServiceProvider, "criar_recebimento",
                new { descricao = "Reembolso", valor = 10, formaPagamento = "Cartao de credito" });

            Campos(resposta).Should().Contain(["pagador", "formaPagamento"]);
        }
    }

    [Fact]
    public async Task Receita_DescricaoComNomeDoPagador_DeveIdentificarPelaDescricao()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var resposta = await ChamarAsync(scope.ServiceProvider, "criar_recebimento",
                new { descricao = "Cliente Fase 3", valor = 10, formaPagamento = "Pix manual" });

            Origem(resposta, "pagador").Should().Be("identificado pela descrição");
        }
    }

    [Fact]
    public async Task SugestaoPorDescricao_DeveIgnorarPalavrasGenericasEAcentos()
    {
        // PRD-03: "Conta de luz" não pode casar com "Conta de água" pela palavra "conta"; "agua" acha "Água".
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento",
                new { descricao = "Conta de Água", valor = 80, recebedor = "Fornecedor Fase 3", categoria = "Administrativo", formaPagamento = "Pix manual" });

            await using var novo = NovoEscopo();
            var sugestoes = novo.ServiceProvider.GetRequiredService<ControleFinanceiro.Application.FinanceAI.Agente.Operacoes.ISugestaoLancamentoService>();

            var luz = await sugestoes.SugerirDespesaAsync(null, "Conta de luz", CancellationToken.None);
            luz.Ocorrencias.Should().Be(0);

            var agua = await sugestoes.SugerirDespesaAsync(null, "agua", CancellationToken.None);
            agua.Ocorrencias.Should().Be(1);
            agua.ContaGerencialId.Should().Be(fixture.ContaGerencialAdministrativaId);
        }
    }


    [Fact]
    public async Task Receita_RecorrenteSemDataFim_DeveCriarRegraLigadaSemDuplicarPrimeiraOcorrencia()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var vencimento = new DateOnly(Hoje.Year, Hoje.Month, 1);
            var args = new
            {
                descricao = "Salário mensal",
                valor = 4000,
                pagador = "Cliente Fase 3",
                recebedor = "Membro Fase 3",
                formaPagamento = "pix",
                recebido = true,
                data = vencimento.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                vencimento = vencimento.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                recorrente = true,
                recorrenciaDiaVencimento = 1
            };

            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_recebimento", args);
            resumo["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            resumo["resumo"]!.GetValue<string>().Should().Contain("Recorrência: mensal, todo dia 1, sem data fim");

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "criar_recebimento", args);
            concluido["resultado"]!["recorrencia"]!["dataFim"].Should().BeNull();
            concluido["resultado"]!["recorrencia"]!["ativa"]!.GetValue<bool>().Should().BeTrue();

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Descricao == "Salário mensal" && c.DataVencimento == vencimento);
            conta.RegraRecorrenciaId.Should().NotBeNull();
            var regra = await db.RegrasRecorrencia.AsNoTracking().SingleAsync(r => r.Id == conta.RegraRecorrenciaId);
            regra.DiaOrdemMensal.Should().Be(1);
            regra.DataFim.Should().BeNull();
            regra.Ativa.Should().BeTrue();
            // A primeira ocorrência é o próprio lançamento; a regra começa no mês seguinte.
            regra.DataInicio.Should().Be(vencimento.AddMonths(1));
            (await db.ContasReceber.AsNoTracking().CountAsync(c => c.RegraRecorrenciaId == regra.Id && c.DataVencimento == vencimento))
                .Should().Be(1);
        }
    }

    [Fact]
    public async Task Despesa_RecorrenteComDataFim_DeveCriarRegraComUltimaCobranca()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var vencimento = new DateOnly(Hoje.Year, Hoje.Month, 1);
            var dataFim = vencimento.AddMonths(5);
            var args = new
            {
                descricao = "Plano de saúde pet",
                valor = 200,
                recebedor = "Fornecedor Fase 3",
                pagador = "Membro Fase 3",
                categoria = "Administrativo",
                formaPagamento = "Pix manual",
                pago = true,
                data = vencimento.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                vencimento = vencimento.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                recorrente = true,
                recorrenciaDataFim = dataFim.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            };

            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", args);
            resumo["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            resumo["resumo"]!.GetValue<string>().Should()
                .Contain($"Recorrência: mensal, todo dia 1, última cobrança em {dataFim.ToString("MM/yyyy", System.Globalization.CultureInfo.InvariantCulture)}");

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", args);
            concluido["resultado"]!["recorrencia"]!["dataFim"]!.GetValue<string>()
                .Should().Be(dataFim.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Descricao == "Plano de saúde pet" && c.DataVencimento == vencimento);
            conta.RegraRecorrenciaId.Should().NotBeNull();
            var regra = await db.RegrasRecorrencia.AsNoTracking().SingleAsync(r => r.Id == conta.RegraRecorrenciaId);
            regra.DataFim.Should().Be(dataFim);
            regra.Ativa.Should().BeTrue();
        }
    }

    [Fact]
    public async Task Despesa_RecorrenteParcelada_DeveVirarPendencia()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var resposta = await ChamarAsync(scope.ServiceProvider, "criar_lancamento",
                new { descricao = "Assinatura", valor = 90, parcelas = 3, recebedor = "Fornecedor Fase 3", categoria = "Administrativo", formaPagamento = "Pix manual", recorrente = true });

            resposta["status"]!.GetValue<string>().Should().Be("incompleto");
            Campos(resposta).Should().Contain("recorrente");
        }
    }


    [Fact]
    public async Task Alterar_LancamentoLiquidado_SomenteRecorrencia_DeveVincularRegra()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var vencimento = new DateOnly(Hoje.Year, Hoje.Month, 1);
            var criado = await ConfirmarAsync(scope.ServiceProvider, "criar_recebimento", new
            {
                descricao = "Salário já recebido",
                valor = 4000,
                pagador = "Cliente Fase 3",
                recebedor = "Membro Fase 3",
                formaPagamento = "pix",
                recebido = true,
                data = vencimento.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                vencimento = vencimento.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            });
            var id = criado["resultado"]!["id"]!.GetValue<string>();

            var args = new { id, tipo = "receber", recorrente = true, recorrenciaDiaVencimento = 1 };
            var resumo = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", args);
            resumo["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            resumo["resumo"]!.GetValue<string>().Should().Contain("Recorrência: mensal, todo dia 1, sem data fim");

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento", args);
            concluido["resultado"]!["recorrencia"]!["ativa"]!.GetValue<bool>().Should().BeTrue();

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasReceber.AsNoTracking().SingleAsync(c => c.Id == Guid.Parse(id));
            conta.RegraRecorrenciaId.Should().NotBeNull();
            conta.StatusContaId.Should().Be(StatusConta.LiquidadaId);
            var regra = await db.RegrasRecorrencia.AsNoTracking().SingleAsync(r => r.Id == conta.RegraRecorrenciaId);
            regra.DataInicio.Should().Be(vencimento.AddMonths(1));
            regra.DataFim.Should().BeNull();
        }
    }

    [Fact]
    public async Task Alterar_DespesaLiquidada_SomenteRecorrencia_DeveVincularRegra()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var vencimento = new DateOnly(Hoje.Year, Hoje.Month, 1);
            var criado = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Plano pet já pago",
                valor = 200,
                recebedor = "Fornecedor Fase 3",
                pagador = "Membro Fase 3",
                categoria = "Administrativo",
                formaPagamento = "Pix manual",
                pago = true,
                data = vencimento.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                vencimento = vencimento.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            });
            var id = criado["resultado"]!["id"]!.GetValue<string>();

            var args = new { id, tipo = "pagar", recorrente = true, recorrenciaDiaVencimento = 1 };
            var resumo = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", args);
            resumo["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            resumo["resumo"]!.GetValue<string>().Should().Contain("Recorrência: mensal, todo dia 1, sem data fim");

            var concluido = await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento", args);
            concluido["resultado"]!["recorrencia"]!["ativa"]!.GetValue<bool>().Should().BeTrue();

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == Guid.Parse(id));
            conta.RegraRecorrenciaId.Should().NotBeNull();
            conta.StatusContaId.Should().Be(StatusConta.LiquidadaId);
            var regra = await db.RegrasRecorrencia.AsNoTracking().SingleAsync(r => r.Id == conta.RegraRecorrenciaId);
            regra.DataInicio.Should().Be(vencimento.AddMonths(1));
            regra.DataFim.Should().BeNull();
        }
    }

    [Fact]
    public async Task Alterar_DespesaLiquidada_SomenteCategoria_DeveReclassificar_EValorContinuaBloqueado()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var vencimento = new DateOnly(Hoje.Year, Hoje.Month, 1);
            var criado = await ConfirmarAsync(scope.ServiceProvider, "criar_lancamento", new
            {
                descricao = "Compra paga categoria errada",
                valor = 120,
                recebedor = "Fornecedor Fase 3",
                categoria = "Administrativo",
                formaPagamento = "Pix manual",
                pago = true,
                data = vencimento.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                vencimento = vencimento.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            });
            var id = criado["resultado"]!["id"]!.GetValue<string>();

            var valor = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", new { id, tipo = "pagar", valor = 130 });
            valor["status"]!.GetValue<string>().Should().Be("incompleto");
            valor.ToJsonString().Should().Contain("liquidado");

            var args = new { id, tipo = "pagar", categoria = "despesa operacional" };
            var resumo = await ChamarAsync(scope.ServiceProvider, "alterar_lancamento", args);
            resumo["status"]!.GetValue<string>().Should().Be("aguardando_confirmacao", resumo.ToJsonString());
            await ConfirmarAsync(scope.ServiceProvider, "alterar_lancamento", args);

            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var conta = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == Guid.Parse(id));
            conta.StatusContaId.Should().Be(StatusConta.LiquidadaId);
            conta.ValorLiquido.Should().Be(120m);
            var rateio = await db.RateiosContaGerencial.AsNoTracking().SingleAsync(r => r.ContaPagarId == conta.Id);
            var categoria = await db.ContasGerenciais.AsNoTracking().SingleAsync(c => c.Id == rateio.ContaGerencialId);
            categoria.Descricao.Should().Be("Despesa Operacional");
            rateio.Valor.Should().Be(120m);
        }
    }

    [Theory]
    [InlineData("Conta de luz", "luz")]
    [InlineData("Pagamento da conta de água", "agua")]
    [InlineData("Mensalidade escola Pedro", "mensalidade escola")]
    [InlineData("Conta", null)]
    public void TermosBusca_DeveIgnorarGenericasEUsarAsDuasMaisEspecificas(string descricao, string? esperado)
    {
        var termos = ControleFinanceiro.Application.FinanceAI.Agente.Operacoes.SugestaoLancamentoService.TermosBusca(descricao);

        (termos.Count == 0 ? null : string.Join(' ', termos)).Should().Be(esperado);
    }

    private static async Task AtivarBaixaAutomaticaAsync(IServiceProvider sp, Guid formaId)
    {
        var db = sp.GetRequiredService<IAppDbContext>();
        var forma = await db.FormasPagamento.SingleAsync(f => f.Id == formaId);
        forma.Atualizar(forma.Nome, forma.Tipo, forma.EhCartao, baixarAutomaticamente: true, forma.Ativo);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Despesa_FormaComBaixaAutomatica_DeveAvisarNoResumoQueNasceraPaga()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            var args = new { descricao = "Aluguel", valor = 900, recebedor = "Fornecedor Fase 3", categoria = "Administrativo", formaPagamento = "pix" };
            var semBaixa = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", args);
            semBaixa["avisos"]?.AsArray().Select(a => a!.GetValue<string>()).Should().NotContain(a => a.Contains("baixa automática"));

            await AtivarBaixaAutomaticaAsync(scope.ServiceProvider, fixture.FormaPagamentoManualId);
            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_lancamento", args);
            resumo["avisos"]!.AsArray().Select(a => a!.GetValue<string>())
                .Should().Contain(a => a.Contains("baixa automática") && a.Contains("PAGO"), resumo.ToJsonString());
            resumo["resumo"]!.GetValue<string>().Should().Contain("Já pago: Sim (baixa automática da forma)");
        }
    }

    [Fact]
    public async Task Receita_FormaComBaixaAutomatica_DeveAvisarNoResumoQueNasceraRecebida()
    {
        var (scope, fixture) = await PrepararAsync();
        await using (scope)
        {
            await AtivarBaixaAutomaticaAsync(scope.ServiceProvider, fixture.FormaPagamentoManualId);
            var args = new { descricao = "Consultoria", valor = 300, pagador = "Cliente Fase 3", formaPagamento = "pix" };
            var resumo = await ChamarAsync(scope.ServiceProvider, "criar_recebimento", args);
            resumo["avisos"]!.AsArray().Select(a => a!.GetValue<string>())
                .Should().Contain(a => a.Contains("baixa automática") && a.Contains("RECEBIDO"), resumo.ToJsonString());
            resumo["resumo"]!.GetValue<string>().Should().Contain("Já recebido: Sim (baixa automática da forma)");
        }
    }
}
