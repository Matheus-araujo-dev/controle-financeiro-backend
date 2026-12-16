using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.ImportacoesWhatsapp;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Lote 4 da paridade MCP × telas (cadastros e demais áreas): chaves Pix, limpar
/// campo anulável, ícone/cor/padrões, plano/investimento atualizar, recorrência
/// (dataFim, gerar ocorrências, horizonte), cancelar reembolso, duplicar
/// lançamento, excluir importação WhatsApp e descrever_operacoes completo.
/// Tudo pelo mesmo pipeline do chat/MCP, delegando aos serviços da tela.
/// </summary>
public sealed class ParidadeMcpLote4Tests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    /// <summary>Resumo + chamada com o código, a partir do JSON cru (permite null explícito).</summary>
    private async Task<JsonObject> ExecutarConfirmadoAsync(IServiceProvider services, string ferramenta, string argumentosJson)
    {
        var resumo = await ChamarAsync(services, ferramenta, argumentosJson);
        Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());

        var comCodigo = JsonNode.Parse(argumentosJson)!.AsObject();
        comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
        return await ChamarAsync(services, ferramenta, comCodigo.ToJsonString());
    }

    private Task<JsonObject> ExecutarConfirmadoAsync(IServiceProvider services, string ferramenta, object argumentos) =>
        ExecutarConfirmadoAsync(services, ferramenta, JsonSerializer.Serialize(argumentos));

    private static void DeveTerSucesso(JsonObject saida) =>
        saida["sucesso"]?.GetValue<bool>().Should().BeTrue(saida.ToJsonString());

    private static Guid DadoId(JsonObject saida, string campo) =>
        saida["dados"]![campo]!.GetValue<Guid>();

    [Fact]
    public async Task Pessoa_ChavesPix_CriarListarAtualizarERemover()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var criada = await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_pessoa", new
            {
                acao = "criar",
                nome = "Fornecedor Pix",
                email = "pix@exemplo.com",
                chavesPix = new[]
                {
                    new { tipo = "email", chave = "pix@exemplo.com", padrao = false },
                    new { tipo = "aleatoria", chave = "123e4567-e89b-12d3-a456-426614174000", padrao = true }
                }
            });
            DeveTerSucesso(criada);
            var pessoaId = DadoId(criada, "pessoaId");
            criada["dados"]!["chavesPix"]!.AsArray().Should().HaveCount(2);

            var lista = await ChamarAsync(scope.ServiceProvider, "listar_pessoas", new { nome = "Fornecedor Pix" });
            var pessoa = lista["pessoas"]!.AsArray().Single()!;
            pessoa["chavesPix"]!.AsArray().Should().HaveCount(2);
            pessoa["email"]!.GetValue<string>().Should().Be("pix@exemplo.com");

            // Atualizar sem chavesPix mantém; limpar email com null apaga só o e-mail.
            await using var novo = NovoEscopo();
            var resumo = await ChamarAsync(novo.ServiceProvider, "gerenciar_pessoa",
                $$"""{"acao":"atualizar","pessoaId":"{{pessoaId}}","email":null}""");
            resumo["resumo"]!.GetValue<string>().Should().Contain("email: (limpar)");
            var comCodigo = JsonNode.Parse($$"""{"acao":"atualizar","pessoaId":"{{pessoaId}}","email":null}""")!.AsObject();
            comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
            DeveTerSucesso(await ChamarAsync(novo.ServiceProvider, "gerenciar_pessoa", comCodigo.ToJsonString()));

            await using var verificacao = NovoEscopo();
            var db = verificacao.ServiceProvider.GetRequiredService<IAppDbContext>();
            var gravada = await db.Pessoas.AsNoTracking().Include(p => p.ChavesPix).SingleAsync(p => p.Id == pessoaId);
            gravada.Email.Should().BeNull("null explícito limpa o campo anulável");
            gravada.ChavesPix.Should().HaveCount(2, "omitir chavesPix mantém as atuais");

            // [] remove todas.
            DeveTerSucesso(await ExecutarConfirmadoAsync(verificacao.ServiceProvider, "gerenciar_pessoa",
                $$"""{"acao":"atualizar","pessoaId":"{{pessoaId}}","chavesPix":[]}"""));
            await using var final = NovoEscopo();
            var dbFinal = final.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await dbFinal.Pessoas.AsNoTracking().Include(p => p.ChavesPix).SingleAsync(p => p.Id == pessoaId))
                .ChavesPix.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Pessoa_ChavesPix_VariasSemPadrao_RecusaAntesDeConfirmar_EUnicaViraPadrao()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var recusada = await ChamarAsync(scope.ServiceProvider, "gerenciar_pessoa", new
            {
                acao = "criar",
                nome = "Fornecedor Sem Padrao",
                chavesPix = new[]
                {
                    new { tipo = "email", chave = "a@exemplo.com" },
                    new { tipo = "telefone", chave = "11999998888" }
                }
            });
            Status(recusada).Should().NotBe("aguardando_confirmacao");
            recusada.ToJsonString().Should().Contain("marque qual");

            var criada = await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_pessoa", new
            {
                acao = "criar",
                nome = "Fornecedor Uma Chave",
                chavesPix = new[] { new { tipo = "email", chave = "unica@exemplo.com" } }
            });
            DeveTerSucesso(criada);
            criada["dados"]!["chavesPix"]!.AsArray().Single()!["padrao"]!.GetValue<bool>().Should().BeTrue();
        }
    }

    [Fact]
    public async Task Cadastros_IconeCorPadroesEContaContraria_ComLimpezaDeAnulavel()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var cartao = await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_cartao", new
            {
                acao = "criar",
                nome = "Cartao Paridade",
                bandeira = "Mastercard",
                numeroFinal = "9876",
                diaFechamentoFatura = 5,
                diaVencimentoFatura = 15,
                limiteCredito = 8000m,
                icone = "cartao-azul",
                cor = "#0033aa",
                recebedorPadraoFaturaId = f.RecebedorId,
                formaPagamentoPadraoFaturaId = f.FormaPagamentoManualId,
                pagadorPadraoId = f.PagadorId
            });
            DeveTerSucesso(cartao);
            var cartaoId = DadoId(cartao, "cartaoId");

            var conta = await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_conta_bancaria", new
            {
                acao = "criar",
                nome = "Conta Paridade",
                banco = "Banco Exemplo",
                agencia = "0002",
                icone = "banco-verde",
                cor = "#00aa33"
            });
            DeveTerSucesso(conta);
            var contaId = DadoId(conta, "contaBancariaId");

            var categoria = await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_categoria", new
            {
                acao = "criar",
                descricao = "Despesa com reembolso",
                tipo = "despesa",
                contaGerencialContrariaId = f.ContaGerencialReceitaId
            });
            DeveTerSucesso(categoria);
            var categoriaId = DadoId(categoria, "categoriaId");

            await using var leitura = NovoEscopo();
            var db = leitura.ServiceProvider.GetRequiredService<IAppDbContext>();
            var cartaoGravado = await db.Cartoes.AsNoTracking().SingleAsync(c => c.Id == cartaoId);
            cartaoGravado.Icone.Should().Be("cartao-azul");
            cartaoGravado.Cor.Should().Be("#0033aa");
            cartaoGravado.RecebedorPadraoFaturaId.Should().Be(f.RecebedorId);
            cartaoGravado.FormaPagamentoPadraoFaturaId.Should().Be(f.FormaPagamentoManualId);
            cartaoGravado.PagadorPadraoId.Should().Be(f.PagadorId);
            (await db.ContasBancarias.AsNoTracking().SingleAsync(c => c.Id == contaId)).Icone.Should().Be("banco-verde");
            (await db.ContasGerenciais.AsNoTracking().SingleAsync(c => c.Id == categoriaId))
                .ContaGerencialContrariaId.Should().Be(f.ContaGerencialReceitaId);

            // Limpar anuláveis com null, mantendo o resto.
            DeveTerSucesso(await ExecutarConfirmadoAsync(leitura.ServiceProvider, "gerenciar_cartao",
                $$"""{"acao":"atualizar","cartaoId":"{{cartaoId}}","limiteCredito":null,"pagadorPadraoId":null,"cor":null}"""));
            DeveTerSucesso(await ExecutarConfirmadoAsync(leitura.ServiceProvider, "gerenciar_conta_bancaria",
                $$"""{"acao":"atualizar","contaBancariaId":"{{contaId}}","agencia":null}"""));
            DeveTerSucesso(await ExecutarConfirmadoAsync(leitura.ServiceProvider, "gerenciar_categoria",
                $$"""{"acao":"atualizar","categoriaId":"{{categoriaId}}","contaGerencialContrariaId":null}"""));

            await using var final = NovoEscopo();
            var dbFinal = final.ServiceProvider.GetRequiredService<IAppDbContext>();
            var cartaoFinal = await dbFinal.Cartoes.AsNoTracking().SingleAsync(c => c.Id == cartaoId);
            cartaoFinal.LimiteCredito.Should().BeNull();
            cartaoFinal.PagadorPadraoId.Should().BeNull();
            cartaoFinal.Cor.Should().BeNull();
            cartaoFinal.Icone.Should().Be("cartao-azul", "omitido mantém");
            cartaoFinal.RecebedorPadraoFaturaId.Should().Be(f.RecebedorId, "omitido mantém");
            (await dbFinal.ContasBancarias.AsNoTracking().SingleAsync(c => c.Id == contaId)).Agencia.Should().BeNull();
            (await dbFinal.ContasGerenciais.AsNoTracking().SingleAsync(c => c.Id == categoriaId))
                .ContaGerencialContrariaId.Should().BeNull();
        }
    }

    [Fact]
    public async Task ContaBancaria_Responsavel_PorIdNomeELimpeza()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var conta = await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_conta_bancaria", new
            {
                acao = "criar",
                nome = "Conta Resp",
                banco = "Banco",
                responsavelPessoaId = f.MembroId
            });
            DeveTerSucesso(conta);
            var contaId = DadoId(conta, "contaBancariaId");

            await using var e1 = NovoEscopo();
            DeveTerSucesso(await ExecutarConfirmadoAsync(e1.ServiceProvider, "gerenciar_conta_bancaria",
                $$"""{"acao":"atualizar","contaBancariaId":"{{contaId}}","nome":"Conta Resp 2"}"""));
            var db1 = e1.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await db1.ContasBancarias.AsNoTracking().SingleAsync(c => c.Id == contaId)).ResponsavelPessoaId.Should().Be(f.MembroId, "omitido mantém");

            await using var e2 = NovoEscopo();
            DeveTerSucesso(await ExecutarConfirmadoAsync(e2.ServiceProvider, "gerenciar_conta_bancaria",
                $$"""{"acao":"atualizar","contaBancariaId":"{{contaId}}","responsavelNome":"Cliente Fase 3"}"""));
            (await e2.ServiceProvider.GetRequiredService<IAppDbContext>().ContasBancarias.AsNoTracking().SingleAsync(c => c.Id == contaId))
                .ResponsavelPessoaId.Should().Be(f.PagadorId);

            await using var e3 = NovoEscopo();
            var erro = await ChamarAsync(e3.ServiceProvider, "gerenciar_conta_bancaria",
                $$"""{"acao":"atualizar","contaBancariaId":"{{contaId}}","responsavelNome":"Ninguém Existente XYZ"}""");
            erro.ToJsonString().Should().Contain("REFERENCIA_NAO_ENCONTRADA");

            await using var e4 = NovoEscopo();
            DeveTerSucesso(await ExecutarConfirmadoAsync(e4.ServiceProvider, "gerenciar_conta_bancaria",
                $$"""{"acao":"atualizar","contaBancariaId":"{{contaId}}","responsavelPessoaId":null}"""));
            (await e4.ServiceProvider.GetRequiredService<IAppDbContext>().ContasBancarias.AsNoTracking().SingleAsync(c => c.Id == contaId))
                .ResponsavelPessoaId.Should().BeNull();

            await using var e5 = NovoEscopo();
            DeveTerSucesso(await ExecutarConfirmadoAsync(e5.ServiceProvider, "gerenciar_conta_bancaria",
                $$"""{"acao":"criar","nome":"Conta Resp Nome","banco":"Banco","responsavelNome":""}"""));
        }
    }

    [Fact]
    public async Task Plano_CriarComContaPagarEAtualizar_InvestimentoAtualizarCadastro()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            var plano = await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_plano", new
            {
                acao = "criar",
                nome = "Reserva",
                valorMensal = 500m,
                numParcelas = 12,
                contaBancariaId = f.ContaBancariaId,
                formaPagamentoId = f.FormaPagamentoManualId,
                recebedorId = f.RecebedorId,
                contaGerencialId = f.ContaGerencialDespesaId
            });
            DeveTerSucesso(plano);
            var planoId = DadoId(plano, "planoId");

            DeveTerSucesso(await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_plano",
                $$"""{"acao":"atualizar","planoId":"{{planoId}}","valorMensal":600,"formaPagamentoId":null}"""));

            var investimento = await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_investimento", new
            {
                acao = "criar",
                nome = "CDB Paridade",
                emissor = "Banco Exemplo",
                tipo = "renda_fixa",
                liquidez = "diaria",
                valorInvestido = 10000m,
                taxaAnual = 10.5m,
                contaBancariaId = f.ContaBancariaId
            });
            DeveTerSucesso(investimento);
            var investimentoId = DadoId(investimento, "investimentoId");

            DeveTerSucesso(await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_investimento",
                $$"""{"acao":"atualizar","investimentoId":"{{investimentoId}}","nome":"CDB Renomeado","emissor":null,"taxaAnual":11.25}"""));

            await using var leitura = NovoEscopo();
            var db = leitura.ServiceProvider.GetRequiredService<IAppDbContext>();
            var planoGravado = await db.Planos.AsNoTracking().SingleAsync(p => p.Id == planoId);
            planoGravado.ValorMensal.Should().Be(600m);
            planoGravado.FormaPagamentoId.Should().BeNull("null limpa");
            planoGravado.RecebedorId.Should().Be(f.RecebedorId, "omitido mantém");
            planoGravado.ContaGerencialId.Should().Be(f.ContaGerencialDespesaId);

            var investimentoGravado = await db.Investimentos.AsNoTracking().SingleAsync(i => i.Id == investimentoId);
            investimentoGravado.Nome.Should().Be("CDB Renomeado");
            investimentoGravado.Emissor.Should().BeNull();
            investimentoGravado.TaxaAnual.Should().Be(11.25m);
            investimentoGravado.ValorInvestido.Should().Be(10000m, "atualizar cadastro não mexe no valor investido");
        }
    }

    [Fact]
    public async Task Recorrencia_GerarOcorrenciasHorizonteEEncerrarComDataFim()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var hoje = DateOnly.FromDateTime(DateTime.UtcNow);
            var vencimento = new DateOnly(hoje.Year, hoje.Month, 15).AddMonths(1);
            var resposta = await client.PostAsJsonAsync("/api/v1/contas-receber", new
            {
                dataEmissao = hoje.ToString("yyyy-MM-dd"),
                recebedorId = f.RecebedorId,
                pagadorId = f.PagadorId,
                dataVencimento = vencimento.ToString("yyyy-MM-dd"),
                formaPagamentoId = f.FormaPagamentoManualId,
                valorOriginal = 300m,
                quantidadeParcelas = 1,
                descricao = "Aluguel recorrente",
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

            // Gerar até 12 meses: além do horizonte padrão de 6, dentro do teto manual.
            var ateData = vencimento.AddMonths(12);
            var geradas = await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_recorrencia", new
            {
                acao = "gerar_ocorrencias",
                recorrenciaId = regraId,
                ateData = ateData.ToString("yyyy-MM-dd")
            });
            DeveTerSucesso(geradas);
            geradas["dados"]!["ocorrenciasGeradas"]!.GetValue<int>().Should().BeGreaterThan(0);

            // Horizonte: configurar e ler de volta na listagem.
            var horizonte = await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_recorrencia", new
            {
                acao = "configurar_horizonte",
                mesesAFrente = 3,
                gerarTodas = false
            });
            DeveTerSucesso(horizonte);
            horizonte["dados"]!["mesesAFrente"]!.GetValue<int>().Should().Be(3);

            var lista = await ChamarAsync(scope.ServiceProvider, "listar_recorrencias", new { apenasAtivas = false });
            lista["horizonte"]!["mesesAFrente"]!.GetValue<int>().Should().Be(3);

            // Encerrar com data fim daqui a 3 meses: posteriores canceladas, anteriores ficam.
            var dataFim = vencimento.AddMonths(3);
            var encerrada = await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_recorrencia", new
            {
                acao = "encerrar",
                recorrenciaId = regraId,
                dataFim = dataFim.ToString("yyyy-MM-dd")
            });
            DeveTerSucesso(encerrada);

            await using var final = NovoEscopo();
            var dbFinal = final.ServiceProvider.GetRequiredService<IAppDbContext>();
            var regra = await dbFinal.RegrasRecorrencia.AsNoTracking().SingleAsync(r => r.Id == regraId);
            regra.Encerrada.Should().BeTrue();
            regra.DataFim.Should().Be(dataFim);
            var contas = await dbFinal.ContasReceber.AsNoTracking()
                .Where(c => c.RegraRecorrenciaId == regraId)
                .ToListAsync();
            contas.Where(c => c.DataVencimento > dataFim)
                .Should().OnlyContain(c => c.StatusContaId == StatusConta.CanceladaId);
            contas.Where(c => c.DataVencimento <= dataFim && c.DataVencimento >= vencimento)
                .Should().Contain(c => c.StatusContaId != StatusConta.CanceladaId,
                    "ocorrências até a data fim não são canceladas");
        }
    }

    [Fact]
    public async Task CancelarReembolso_LiberaOrigem_EBloqueiaComGeradaLiquidada()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var hoje = DateOnly.FromDateTime(DateTime.UtcNow);
            var resposta = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
            {
                dataEmissao = hoje.ToString("yyyy-MM-dd"),
                pagadorId = f.PagadorId,
                recebedorId = f.RecebedorId,
                dataVencimento = hoje.AddDays(10).ToString("yyyy-MM-dd"),
                formaPagamentoId = f.FormaPagamentoManualId,
                valorOriginal = 200m,
                quantidadeParcelas = 1,
                descricao = "Compra para reembolso",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 200m } }
            });
            resposta.StatusCode.Should().Be(HttpStatusCode.Created);
            var origemId = (await resposta.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();

            async Task<Guid> CriarReembolsoAsync(IServiceProvider services)
            {
                var criado = await ExecutarConfirmadoAsync(services, "criar_reembolso", new
                {
                    contaOrigemId = origemId,
                    parcelarIgual = false,
                    valorTotal = 200m,
                    pagadoresIds = new[] { f.MembroId },
                    formaPagamentoId = f.FormaPagamentoManualId,
                    dataVencimento = hoje.AddDays(20).ToString("yyyy-MM-dd"),
                    descricao = "Reembolso da compra",
                    rateios = new[] { new { contaGerencialId = f.ContaGerencialReceitaId, valor = 200m } }
                });
                DeveTerSucesso(criado);
                return criado["grupoReembolsoId"]!.GetValue<Guid>();
            }

            var grupoId = await CriarReembolsoAsync(scope.ServiceProvider);

            // Cancela pelo lançamento de origem (operação guiada em duas etapas).
            var cancelado = await ConfirmarAsync(scope.ServiceProvider, "cancelar_reembolso",
                new { lancamentoId = origemId });
            cancelado["resultado"]!["grupoReembolsoId"]!.GetValue<Guid>().Should().Be(grupoId);

            await using (var leitura = NovoEscopo())
            {
                var db = leitura.ServiceProvider.GetRequiredService<IAppDbContext>();
                (await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == origemId))
                    .GrupoReembolsoId.Should().BeNull("origem liberada para novo reembolso");
                (await db.ContasReceber.AsNoTracking().Where(c => c.GrupoReembolsoId == grupoId).ToListAsync())
                    .Should().OnlyContain(c => c.StatusContaId == StatusConta.CanceladaId);
            }

            // Novo reembolso, gerada liquidada: cancelar vira pendência (bloqueio da tela).
            await using var novo = NovoEscopo();
            var grupo2 = await CriarReembolsoAsync(novo.ServiceProvider);
            Guid geradaId;
            await using (var leitura = NovoEscopo())
            {
                var db = leitura.ServiceProvider.GetRequiredService<IAppDbContext>();
                geradaId = (await db.ContasReceber.AsNoTracking()
                    .SingleAsync(c => c.GrupoReembolsoId == grupo2)).Id;
            }

            var liquidacao = await client.PostAsJsonAsync($"/api/v1/contas-receber/{geradaId}/liquidar", new
            {
                valorLiquidacao = 200m,
                dataLiquidacao = hoje.ToString("yyyy-MM-dd"),
                contaBancariaId = f.ContaBancariaId
            });
            liquidacao.StatusCode.Should().Be(HttpStatusCode.OK);

            var bloqueado = await ChamarAsync(novo.ServiceProvider, "cancelar_reembolso",
                new { grupoReembolsoId = grupo2 });
            Status(bloqueado).Should().Be("incompleto", bloqueado.ToJsonString());
            Campos(bloqueado).Should().Contain("grupoReembolsoId");
        }
    }

    [Fact]
    public async Task DuplicarLancamento_CopiaParcelaEmAbertoSemMarcador()
    {
        var (scope, f) = await PrepararAsync();
        await using (scope)
        {
            using var client = Factory.CreateClient();
            var hoje = DateOnly.FromDateTime(DateTime.UtcNow);
            var resposta = await client.PostAsJsonAsync("/api/v1/contas-pagar", new
            {
                dataEmissao = hoje.ToString("yyyy-MM-dd"),
                pagadorId = f.PagadorId,
                recebedorId = f.RecebedorId,
                dataVencimento = hoje.AddDays(10).ToString("yyyy-MM-dd"),
                formaPagamentoId = f.FormaPagamentoManualId,
                valorOriginal = 300m,
                quantidadeParcelas = 3,
                descricao = "Assinatura anual",
                rateios = new[] { new { contaGerencialId = f.ContaGerencialDespesaId, valor = 300m } }
            });
            resposta.StatusCode.Should().Be(HttpStatusCode.Created);
            var originalId = (await resposta.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();

            var duplicado = await ConfirmarAsync(scope.ServiceProvider, "duplicar_lancamento",
                new { id = originalId, dataVencimento = hoje.AddDays(40).ToString("yyyy-MM-dd") });
            var copiaId = duplicado["resultado"]!["id"]!.GetValue<Guid>();
            copiaId.Should().NotBe(originalId);

            await using var leitura = NovoEscopo();
            var db = leitura.ServiceProvider.GetRequiredService<IAppDbContext>();
            var copia = await db.ContasPagar.AsNoTracking().SingleAsync(c => c.Id == copiaId);
            copia.Descricao.Should().Be("Assinatura anual", "sem o marcador de parcela");
            copia.ValorLiquido.Should().Be(100m, "valor da parcela duplicada");
            copia.QuantidadeParcelas.Should().Be(1);
            copia.DataVencimento.Should().Be(hoje.AddDays(40));
            copia.RecebedorId.Should().Be(f.RecebedorId);
            copia.StatusContaId.Should().NotBe(StatusConta.CanceladaId);
        }
    }

    [Fact]
    public async Task ExcluirImportacaoWhatsapp_SemGeracaoFinanceira_ExcluiComItens()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            Guid importacaoId;
            await using (var escrita = NovoEscopo())
            {
                var db = escrita.ServiceProvider.GetRequiredService<IAppDbContext>();
                var importacao = ImportacaoWhatsapp.CriarRecebida(
                    TipoOrigemImportacaoWhatsapp.Texto, "5511999999999", "compra de teste", null, null, null);
                db.ImportacoesWhatsapp.Add(importacao);
                await db.SaveChangesAsync(CancellationToken.None);
                importacaoId = importacao.Id;
            }

            var excluida = await ExecutarConfirmadoAsync(scope.ServiceProvider, "gerenciar_importacao_whatsapp",
                new { acao = "excluir", importacaoId });
            DeveTerSucesso(excluida);

            await using var leitura = NovoEscopo();
            var dbFinal = leitura.ServiceProvider.GetRequiredService<IAppDbContext>();
            (await dbFinal.ImportacoesWhatsapp.AsNoTracking().AnyAsync(i => i.Id == importacaoId))
                .Should().BeFalse();

            // De novo: não encontrada, sem sucesso.
            var repetida = await ExecutarConfirmadoAsync(leitura.ServiceProvider, "gerenciar_importacao_whatsapp",
                new { acao = "excluir", importacaoId });
            repetida["erro"]!.GetValue<string>().Should().Contain("não encontrada");
        }
    }

    [Fact]
    public async Task DescreverOperacoes_CobreTodasAsGuiadasRegistradas()
    {
        var (scope, _) = await PrepararAsync();
        await using (scope)
        {
            var registradas = scope.ServiceProvider.GetServices<IOperacaoAgente>()
                .Select(o => o.Nome).ToHashSet(StringComparer.Ordinal);
            registradas.Should().Contain(["duplicar_lancamento", "cancelar_reembolso"]);

            var resposta = await ChamarAsync(scope.ServiceProvider, "descrever_operacoes", new { });
            var operacoes = resposta["operacoes"]!.AsArray();
            operacoes.Select(o => o!["nome"]!.GetValue<string>())
                .Should().BeEquivalentTo(registradas);
            operacoes.Should().OnlyContain(o =>
                o!["campos"]!.AsArray().Any(c => c!["nome"]!.GetValue<string>() == "confirmacao"));
        }
    }
}
