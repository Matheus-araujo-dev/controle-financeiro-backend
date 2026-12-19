using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Application.Financeiro.Common;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Altera uma conta a pagar/receber pelo mesmo serviço de edição da tela
/// (<c>AtualizarAsync</c>), com todos os campos do formulário: descrição, valor,
/// desconto/juros/multa, vencimento, emissão, data da compra, documento,
/// recebedor/pagador, forma de pagamento, cartão, conta bancária, categoria,
/// rateio detalhado e observação. Só os campos informados mudam; o restante é
/// reenviado como está. O rateio em várias categorias é preservado (ou
/// redistribuído na proporção, se o líquido mudar) e os bloqueios da tela
/// continuam valendo (liquidado/cancelado/parcial, fatura fechada/paga,
/// parcelamento imutável na edição). Com conta vinculada, a alteração pode ser
/// propagada para ela (PropagarParaVinculada), pelo mesmo AppService da tela.
/// Recorrência: vincular regra automática a lançamento sem regra (inclusive
/// liquidado, só com os campos de recorrência); sem esses campos, a regra
/// existente é mantida como está.
/// </summary>
public sealed class AlterarLancamentoOperacao(
    ResolucaoCampos campos,
    IAppDbContext db,
    IContaPagarQueryService consultaPagar,
    IContaReceberQueryService consultaReceber,
    ContaPagarAppService comandosPagar,
    ContaReceberAppService comandosReceber,
    ContaPagarSharedHelper auxiliarPagar,
    ContaReceberSharedHelper auxiliarReceber,
    PlanejadorLancamento planejador,
    ReclassificacaoCategoriaService reclassificacao,
    PreviaAlteracaoRecorrenciaService previaRecorrencia,
    ControleFinanceiro.Application.Financeiro.Faturas.FaturaCartaoAppService faturas) : IOperacaoAgente
{
    public const string CampoRemoverDivisao = "removerDivisao";
    public const string CampoEscopoRecorrencia = "escopoRecorrencia";

    private static readonly string[] CamposAlteraveis =
    [
        "descricao", "valor", "desconto", "juros", "multa", "dataVencimento", "dataEmissao", "dataCompra",
        "numeroDocumento", "recebedor", "pagador", "formaPagamento", "cartao", "removerCartao",
        "contaBancaria", "removerContaBancaria", "categoria", "rateios", "parcelas", "observacao",
        "propagarParaVinculada", CodigoPagamentoOperacao.Campo,
        PlanejadorLancamento.CampoDivisao, CampoRemoverDivisao
    ];
    private static readonly string[] EscoposRecorrencia =
        [PreviaAlteracaoRecorrenciaService.EscopoSoEsta, PreviaAlteracaoRecorrenciaService.EscopoEstaEFuturas];
    private static readonly string[] CamposRecorrencia = ["recorrente", "recorrenciaDiaVencimento", "recorrenciaTipoDia", "recorrenciaDataFim"];

    public string Nome => "alterar_lancamento";

    public string Titulo => "Alterar lançamento";

    public string Descricao =>
        "Altera uma conta a pagar ou a receber pelas mesmas regras da tela, com todos os campos do formulário. " +
        "Envie o ID e SOMENTE os campos que mudam; o resto é mantido (inclusive o rateio em várias categorias, " +
        "redistribuído na proporção se o valor líquido mudar). Dá para trocar recebedor/pagador, forma de pagamento, " +
        "cartão (removerCartao=true tira do cartão), conta bancária (removerContaBancaria=true limpa), emissão, " +
        "data da compra, número do documento, desconto/juros/multa e o rateio detalhado (rateios). " +
        "Contas liquidadas, canceladas, com pagamento parcial ou compras de fatura fechada/paga não podem ser alteradas, " +
        "exceto para corrigir só a categoria (envie apenas categoria ou rateios: vale para liquidado, fatura fechada/paga e mês fechado, sem estorno; " +
        "valor, status e vencimento não mudam) ou para vincular recorrência automática (recorrente=true) a um lançamento liquidado sem regra; " +
        "a quantidade de parcelas não muda na edição (regra da tela). " +
        "Conta única com participantes: 'divisaoEntrePagadores' substitui a divisão (2+ pessoas, cotas por valor, percentual ou iguais, " +
        "fechando o valor líquido) e removerDivisao=true desfaz a divisão; em conta recorrente ou parcelada a nova divisão vale também " +
        "para as ocorrências/parcelas futuras em aberto. " +
        "Ocorrência de recorrência (igual à tela): pergunte ao usuário e envie escopoRecorrencia='SoEsta' (só esta ocorrência; o modelo " +
        "da recorrência não muda) ou 'EstaEFuturas' (esta e as futuras em aberto + o modelo da recorrência: valor, pagador/divisão, " +
        "categoria, forma de pagamento e dia; as próximas ocorrências do horizonte já nascem com os valores novos). A confirmação traz o " +
        "resumo de alcance calculado no backend (quantas mudam, quais meses, liquidadas intocadas, futuras editadas à mão sobrescritas). " +
        "Não edite as ocorrências futuras uma a uma em lote: o modelo ficaria com o valor antigo. " +
        "Para achar o ID use buscar_contas_a_pagar/buscar_contas_a_receber.";

    public IReadOnlyList<CampoOperacao> Campos { get; } =
    [
        new("id", TipoCampo.Texto, "ID do lançamento a alterar.", Obrigatorio: true),
        new("tipo", TipoCampo.Texto, "'pagar' ou 'receber' (opcional: sem ele, o ID é procurado nos dois).",
            Valores: [LancamentoExistente.TipoPagar, LancamentoExistente.TipoReceber]),
        new("descricao", TipoCampo.Texto, "Nova descrição."),
        new("valor", TipoCampo.Numero, "Novo valor original em reais (antes de desconto/juros/multa)."),
        new("desconto", TipoCampo.Numero, "Novo valor de desconto em reais (0 limpa). Líquido = original − desconto + juros + multa."),
        new("juros", TipoCampo.Numero, "Novo valor de juros em reais (0 limpa)."),
        new("multa", TipoCampo.Numero, "Novo valor de multa em reais (0 limpa)."),
        new("dataVencimento", TipoCampo.Data, "Nova data de vencimento (não vale para compras no cartão: o vencimento é o da fatura)."),
        new("dataEmissao", TipoCampo.Data, "Nova data de emissão."),
        new("dataCompra", TipoCampo.Data, "Nova data da compra no cartão (muda a fatura de destino, como na tela). Só conta a pagar no cartão."),
        new("forcarProximaFatura", TipoCampo.Booleano, "true para lançar na próxima fatura em aberto quando a fatura de destino (pela data da compra/cartão) já estiver paga ou fechada, como a confirmação da tela. Só conta a pagar no cartão."),
        new("numeroDocumento", TipoCampo.Texto, "Novo número do documento. Envie \"-\" para limpar."),
        new("recebedor", TipoCampo.Referencia, "Novo recebedor: o fornecedor (conta a pagar) ou o membro da família que recebe (conta a receber)."),
        new("pagador", TipoCampo.Referencia, "Novo pagador: o membro da família responsável (conta a pagar) ou quem paga (conta a receber)."),
        new("formaPagamento", TipoCampo.Referencia, "Nova forma de pagamento (Pix, débito, cartão de crédito...)."),
        new("cartao", TipoCampo.Referencia, "Novo cartão de crédito (exige forma de pagamento de cartão; a compra vai para a fatura dele)."),
        new("removerCartao", TipoCampo.Booleano, "true para tirar a compra do cartão (informe também uma forma de pagamento que não seja cartão)."),
        new("contaBancaria", TipoCampo.Referencia, "Nova conta bancária do lançamento."),
        new("removerContaBancaria", TipoCampo.Booleano, "true para limpar a conta bancária do lançamento."),
        new("categoria", TipoCampo.Referencia, "Nova categoria (substitui o rateio por 100% nela). Não combine com rateios."),
        new("rateios", TipoCampo.Lista,
            "Rateio detalhado por categoria: a soma dos valores deve fechar exatamente o valor líquido. Substitui o rateio atual.",
            Itens:
            [
                new("categoria", TipoCampo.Referencia, "Categoria de despesa/receita deste item do rateio.", Obrigatorio: true),
                new("valor", TipoCampo.Numero, "Valor deste item em reais (maior que zero).", Obrigatorio: true)
            ]),
        new("parcelas", TipoCampo.Inteiro, "Quantidade de parcelas. Na edição ela não pode mudar (regra da tela); informe só para conferir."),
        new("observacao", TipoCampo.Texto, "Nova observação. Envie \"-\" para limpar."),
        new(CodigoPagamentoOperacao.Campo, TipoCampo.Texto, "Só conta a pagar. " + CodigoPagamentoOperacao.DescricaoCampo),
        new("atualizarParcelasFuturas", TipoCampo.Booleano,
            "Lançamento parcelado: aplicar também às parcelas seguintes em aberto (na 1ª parcela isso sempre acontece)."),
        new(CampoEscopoRecorrencia, TipoCampo.Texto,
            "Ocorrência de recorrência: 'SoEsta' (só esta ocorrência) ou 'EstaEFuturas' (esta e as futuras em aberto, e o modelo da " +
            "recorrência para as próximas geradas). Obrigatório quando o lançamento é recorrente (pergunte ao usuário, como a tela). " +
            "Liquidadas nunca mudam; futuras editadas à mão são sobrescritas (o resumo avisa).",
            Valores: EscoposRecorrencia),
        new("propagarParaVinculada", TipoCampo.Booleano,
            "Conta com vinculada (reembolso): levar descrição, vencimento e valores para a conta vinculada, na mesma transação. Padrão: não."),
        new(PlanejadorLancamento.CampoDivisao, TipoCampo.Lista,
            "Nova divisão da conta única entre participantes (2 ou mais; substitui a divisão atual, incluindo/removendo pessoas). " +
            "Sem valor/percentual em nenhuma parte, divide igualmente; com valor, a soma fecha o valor líquido (o novo, se valor/desconto/juros/multa também mudarem); " +
            "com percentual, a soma é 100. Se o pagador principal atual não estiver na lista, o principal passa a ser o 'pagador' informado " +
            "(se estiver na lista) ou o primeiro da lista. Em conta recorrente/parcelada vale também para as ocorrências/parcelas futuras em aberto.",
            Itens:
            [
                new("pagador", TipoCampo.Referencia, "Pessoa participante desta cota (membro da família na conta a pagar; pagador na conta a receber).", Obrigatorio: true),
                new("valor", TipoCampo.Numero, "Valor desta cota em reais. Com valor em todas, a soma deve fechar o valor líquido."),
                new("percentual", TipoCampo.Numero, "Percentual do valor líquido desta cota (ex.: 50). A soma dos percentuais deve ser 100.")
            ]),
        new(CampoRemoverDivisao, TipoCampo.Booleano,
            "true para desfazer a divisão da conta única: ela volta a ser 100% do pagador principal (também nas ocorrências/parcelas futuras em aberto). Não combine com divisaoEntrePagadores."),
        .. RecorrenciaOperacao.Campos
    ];

    public async Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken)
    {
        var plano = new PlanoOperacao();
        var lancamento = await LancamentoExistente.CarregarAsync(plano, dados, consultaPagar, consultaReceber, cancellationToken);
        if (lancamento is null)
            return plano;

        plano.Definir("id", lancamento.Rotulo, lancamento.Exibicao, lancamento.Id, OrigemValor.Informado);

        if (lancamento.Pagar is not null && !lancamento.Cancelado
            && await FaturaDaContaAsync(lancamento.Id, cancellationToken) is { } faturaId)
            return PlanejarContaDaFatura(plano, dados, faturaId);

        // Vincular recorrência a lançamento já criado (inclusive liquidado, ex.: salário
        // recebido dia 1º) é a única alteração permitida em conta liquidada: o restante
        // é reenviado como está e a regra gera as ocorrências futuras.
        var somenteRecorrencia = CamposRecorrencia.Any(dados.Informado) && !CamposAlteraveis.Any(dados.Informado);
        // Corrigir só a categoria/rateio é classificação: vale para liquidado, pagamento parcial,
        // item de fatura fechada/paga e mês fechado, sem estorno (caminho próprio na execução).
        var somenteCategoria = (dados.Informado("categoria") || dados.Informado("rateios"))
            && !CamposAlteraveis.Where(c => c is not ("categoria" or "rateios")).Any(dados.Informado)
            && !CamposRecorrencia.Any(dados.Informado)
            && !dados.Presente(CodigoPagamentoOperacao.Campo);
        var motivo = lancamento switch
        {
            { Cancelado: true } => "Lançamento cancelado não pode ser alterado.",
            _ when somenteCategoria => null,
            { Liquidado: true } when !somenteRecorrencia => "Lançamento liquidado não pode ser alterado: estorne o pagamento/recebimento antes (estornar_lancamento). Para só corrigir a categoria, envie apenas categoria ou rateios; para só vincular recorrência, envie apenas os campos de recorrência.",
            { Parcial: true } => "Lançamento com pagamento parcial não pode ser alterado; estorne a baixa antes (estornar_lancamento) ou use a tela.",
            _ => null
        };
        if (motivo is not null)
        {
            plano.Pendente("id", motivo);
            return plano;
        }

        if (!CamposAlteraveis.Any(dados.Informado) && !CamposRecorrencia.Any(dados.Informado) && !dados.Presente(CodigoPagamentoOperacao.Campo))
        {
            plano.Pendente("descricao",
                "O que deve ser alterado? Informe descrição, valor, desconto/juros/multa, vencimento, emissão, documento, " +
                "recebedor/pagador, forma de pagamento, cartão, conta bancária, categoria, rateios, observação, " +
                "divisaoEntrePagadores/removerDivisao " +
                "ou recorrente=true para vincular recorrência automática.");
            return plano;
        }

        var ehPagar = lancamento.Tipo == LancamentoExistente.TipoPagar;
        var atual = ValoresAtuais.De(lancamento);

        var descricao = dados.Texto("descricao");
        if (descricao is not null)
            plano.Definir("descricao", "Descrição", $"{lancamento.Descricao} → {descricao}", descricao, OrigemValor.Informado);

        var valor = ComponenteValor(plano, dados, "valor", "Valor original", atual.ValorOriginal, maiorQueZero: true);
        var desconto = ComponenteValor(plano, dados, "desconto", "Desconto", atual.ValorDesconto, maiorQueZero: false);
        var juros = ComponenteValor(plano, dados, "juros", "Juros", atual.ValorJuros, maiorQueZero: false);
        var multa = ComponenteValor(plano, dados, "multa", "Multa", atual.ValorMulta, maiorQueZero: false);

        var novoLiquido = CalculoFinanceiro.ValorLiquido(
            valor ?? atual.ValorOriginal, desconto ?? atual.ValorDesconto,
            juros ?? atual.ValorJuros, multa ?? atual.ValorMulta);
        if ((valor is not null || desconto is not null || juros is not null || multa is not null) && novoLiquido <= 0)
            plano.Pendente("valor",
                $"Com esses valores o líquido fica {Formato.Moeda(novoLiquido)}; ele precisa ser maior que zero (líquido = original − desconto + juros + multa).");

        var recebedorId = await ReferenciaAsync(plano, dados, "recebedor", "Recebedor", atual.RecebedorNome, cancellationToken);
        var pagadorId = await ReferenciaAsync(plano, dados, "pagador", "Pagador", atual.PagadorNome, cancellationToken);
        var formaId = await ReferenciaAsync(plano, dados, "formaPagamento", "Forma de pagamento", atual.FormaPagamentoNome,
            cancellationToken, TipoReferencia.FormaPagamento);
        var cartaoId = await ReferenciaAsync(plano, dados, "cartao", "Cartão", atual.CartaoNome,
            cancellationToken, TipoReferencia.Cartao);
        var contaBancariaId = await ReferenciaAsync(plano, dados, "contaBancaria", "Conta bancária", atual.ContaBancariaNome,
            cancellationToken, TipoReferencia.ContaBancaria);

        var removerCartao = dados.Booleano("removerCartao") == true;
        var removerContaBancaria = dados.Booleano("removerContaBancaria") == true;
        if (removerCartao && dados.Informado("cartao"))
            plano.Pendente("cartao", "Informe o novo cartão OU removerCartao=true, não os dois.");
        if (removerContaBancaria && dados.Informado("contaBancaria"))
            plano.Pendente("contaBancaria", "Informe a nova conta bancária OU removerContaBancaria=true, não os dois.");
        if (removerCartao)
            plano.Definir("removerCartao", "Cartão", $"{atual.CartaoNome ?? "—"} → sem cartão", true, OrigemValor.Informado);
        if (removerContaBancaria)
            plano.Definir("removerContaBancaria", "Conta bancária", $"{atual.ContaBancariaNome ?? "—"} → sem conta", true, OrigemValor.Informado);

        // Combinação forma × cartão × conta: mesma regra do serviço da tela, conferida
        // no planejamento para virar pendência (e não erro depois da confirmação).
        var formaEfetivaEhCartao = formaId is null
            ? atual.FormaPagamentoEhCartao
            : await db.FormasPagamento.AsNoTracking()
                .Where(f => f.Id == formaId.Value).Select(f => (bool?)f.EhCartao)
                .SingleOrDefaultAsync(cancellationToken) ?? false;
        var cartaoEfetivoId = removerCartao ? null : cartaoId ?? atual.CartaoId;
        var contaEfetivaId = removerContaBancaria ? null : contaBancariaId ?? atual.ContaBancariaId;

        if (ehPagar && formaEfetivaEhCartao && cartaoEfetivoId is null)
            plano.Pendente("cartao", "A forma de pagamento é de cartão: informe o cartão da compra.");
        if (ehPagar && formaEfetivaEhCartao && contaEfetivaId is not null)
            plano.Pendente("contaBancaria",
                "Compra no cartão não tem conta bancária (a saída é pelo pagamento da fatura). Use removerContaBancaria=true para limpar a conta atual.");
        if (cartaoId is not null && !formaEfetivaEhCartao)
            plano.Pendente("formaPagamento",
                "Para lançar no cartão, a forma de pagamento precisa ser de cartão de crédito. Informe também a formaPagamento de cartão.");
        if (removerCartao && formaEfetivaEhCartao)
            plano.Pendente("formaPagamento",
                "Para tirar do cartão, informe também uma forma de pagamento que não seja cartão (Pix, débito...).");

        var vencimento = dados.Data("dataVencimento");
        if (vencimento is not null && cartaoEfetivoId is not null)
            plano.Pendente("dataVencimento",
                "Em compras no cartão o vencimento é o da fatura e não pode ser alterado aqui. Para mudar de fatura, altere a dataCompra ou o cartão.");
        else if (vencimento is { } novoVencimento)
            plano.Definir("dataVencimento", "Vencimento", $"{Formato.Data(lancamento.DataVencimento)} → {Formato.Data(novoVencimento)}",
                novoVencimento, OrigemValor.Informado);

        var emissao = dados.Data("dataEmissao");
        if (emissao is { } novaEmissao)
            plano.Definir("dataEmissao", "Emissão", $"{Formato.Data(atual.DataEmissao)} → {Formato.Data(novaEmissao)}",
                novaEmissao, OrigemValor.Informado);

        var dataCompra = dados.Data("dataCompra");
        if (dataCompra is not null && (!ehPagar || cartaoEfetivoId is null))
            plano.Pendente("dataCompra", "Data da compra só vale para conta a pagar no cartão.");
        else if (dataCompra is { } novaDataCompra)
            plano.Definir("dataCompra", "Data da compra",
                $"{(atual.DataCompra is { } compraAtual ? Formato.Data(compraAtual) : "—")} → {Formato.Data(novaDataCompra)}",
                novaDataCompra, OrigemValor.Informado);

        var forcarProximaFatura = dados.Booleano("forcarProximaFatura") == true;
        if (dados.Informado("forcarProximaFatura") && (!ehPagar || cartaoEfetivoId is null))
            plano.Pendente("forcarProximaFatura", "Lançar na próxima fatura só vale para conta a pagar no cartão.");
        else if (forcarProximaFatura)
            plano.Definir("forcarProximaFatura", "Fatura", "Próxima fatura em aberto, se a de destino estiver paga/fechada", true, OrigemValor.Informado);

        var numeroDocumento = TextoAnulavel(plano, dados, "numeroDocumento", "Número do documento", atual.NumeroDocumento);
        var observacao = TextoAnulavel(plano, dados, "observacao", "Observação", lancamento.Observacao);

        var tipoCategoria = ehPagar ? TipoReferencia.CategoriaDespesa : TipoReferencia.CategoriaReceita;
        Guid? categoriaId = null;
        IReadOnlyList<RateioRequest>? rateiosInformados = null;
        if (dados.Informado("categoria") && dados.Informado("rateios"))
        {
            plano.Pendente("rateios", "Informe categoria (100% nela) OU rateios (detalhado), não os dois.");
        }
        else if (dados.Texto("categoria") is { } termoCategoria)
        {
            var categoria = await campos.ResolverInformadoAsync(plano, "categoria", tipoCategoria, termoCategoria, cancellationToken);
            if (categoria is not null)
            {
                categoriaId = categoria.Id;
                plano.Definir("categoria", "Categoria", categoria.Nome, categoria.Id, OrigemValor.Informado);
                if (Rateios(lancamento).Count > 1)
                    plano.Avisar($"O rateio atual em {Rateios(lancamento).Count} categorias será substituído por 100% em {categoria.Nome}.");
            }
        }
        else if (dados.Informado("rateios"))
        {
            rateiosInformados = await RateiosInformadosAsync(plano, dados, tipoCategoria, novoLiquido, cancellationToken);
        }
        else if (novoLiquido != atual.ValorLiquido && Rateios(lancamento).Count > 1)
        {
            plano.Avisar($"O rateio em {Rateios(lancamento).Count} categorias será redistribuído na mesma proporção para o novo valor líquido.");
        }

        var parcelas = dados.Inteiro("parcelas");
        if (parcelas is not null && parcelas != lancamento.QuantidadeParcelas)
            plano.Pendente("parcelas",
                $"Não é permitido alterar o parcelamento na edição (regra da tela): este lançamento tem {lancamento.QuantidadeParcelas} parcela(s). " +
                "Para mudar a quantidade, cancele e lance de novo.");
        else if (parcelas is not null)
            plano.Definir("parcelas", "Parcelas", $"{parcelas} (sem mudança)", parcelas.Value, OrigemValor.Informado);

        var parcelasFuturas = false;
        if (lancamento.GrupoParcelamentoId is not null && lancamento.QuantidadeParcelas > 1)
        {
            parcelasFuturas = lancamento.NumeroParcela == 1 || dados.Booleano("atualizarParcelasFuturas") == true;
            if (parcelasFuturas)
            {
                plano.Definir("atualizarParcelasFuturas", "Aplicar às parcelas seguintes em aberto",
                    lancamento.NumeroParcela == 1 ? "sim (1ª parcela: regra da tela)" : "sim", true,
                    lancamento.NumeroParcela == 1 ? OrigemValor.Padrao : OrigemValor.Informado);
            }
        }

        var divisao = await PlanejarDivisaoAsync(plano, dados, lancamento, novoLiquido, atual.ValorLiquido, pagadorId,
            parcelasFuturas, cancellationToken);
        if (divisao?.PrincipalId is { } principalDivisao)
            pagadorId = principalDivisao;

        var propagar = dados.Booleano("propagarParaVinculada") ?? false;
        if (propagar && lancamento.ContaVinculada is null)
            plano.Pendente("propagarParaVinculada", "Esse lançamento não tem conta vinculada; não há para onde propagar a alteração.");
        else if (lancamento.ContaVinculada is { } vinculada)
        {
            plano.Definir("propagarParaVinculada", "Propagar para a conta vinculada",
                propagar ? $"sim ({vinculada.Descricao})" : $"não ({vinculada.Descricao} fica como está)",
                propagar, dados.Informado("propagarParaVinculada") ? OrigemValor.Informado : OrigemValor.Padrao);
        }

        RecorrenciaConfigRequest? recorrencia = null;
        if (CamposRecorrencia.Any(dados.Informado))
        {
            if (lancamento.EhRecorrente)
                plano.Pendente("recorrente", "Este lançamento já tem regra de recorrência. Para pausar, retomar ou encerrar, use gerenciar_recorrencia.");
            else
                recorrencia = RecorrenciaOperacao.Planejar(plano, dados, vencimento ?? lancamento.DataVencimento, lancamento.QuantidadeParcelas);
        }

        var escopoRecorrencia = await PlanejarEscopoRecorrenciaAsync(
            plano, dados, lancamento, ehPagar, somenteCategoria || CamposRecorrencia.Any(dados.Informado), cancellationToken);

        string? codigoPagamento = null;
        if (dados.Presente(CodigoPagamentoOperacao.Campo))
        {
            if (ehPagar)
                codigoPagamento = CodigoPagamentoOperacao.Planejar(plano, dados, permiteRemover: true);
            else
                plano.Pendente(CodigoPagamentoOperacao.Campo, "Código de pagamento só existe em conta a pagar.");
        }

        plano.Comando = new Alteracao(
            lancamento, descricao, valor, desconto, juros, multa, vencimento, emissao, dataCompra,
            numeroDocumento, recebedorId, pagadorId, formaId, cartaoId, removerCartao,
            contaBancariaId, removerContaBancaria, categoriaId, rateiosInformados, observacao,
            parcelasFuturas, propagar, recorrencia, codigoPagamento, divisao?.Participantes, somenteCategoria,
            escopoRecorrencia, forcarProximaFatura);
        plano.AdicionarPendencias(dados.ErrosFormato);
        return plano;
    }

    public async Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken)
    {
        if (plano.Comando is CodigoContaDaFatura codigoFatura)
            return await AlterarCodigoContaDaFaturaAsync(plano, codigoFatura, cancellationToken);

        var alteracao = (Alteracao)plano.Comando!;
        var lancamento = alteracao.Lancamento;

        if (alteracao.SomenteCategoria)
            return await AlterarSomenteCategoriaAsync(alteracao, cancellationToken);

        if (lancamento.Pagar is { } p)
        {
            var valorOriginal = alteracao.Valor ?? p.ValorOriginal;
            var desconto = alteracao.Desconto ?? p.ValorDesconto;
            var juros = alteracao.Juros ?? p.ValorJuros;
            var multa = alteracao.Multa ?? p.ValorMulta;
            var novoLiquido = CalculoFinanceiro.ValorLiquido(valorOriginal, desconto, juros, multa);
            var rateios = await RateiosAsync(alteracao, p.Rateios, novoLiquido, p.ValorLiquido,
                async (total, ct) => await auxiliarPagar.RecalcularRateiosAsync(p.Id, total, ct), cancellationToken);

            var cartaoId = alteracao.RemoverCartao ? null : alteracao.CartaoId ?? p.CartaoId;
            var request = new AtualizarContaPagarRequest(
                p.Id,
                alteracao.NumeroDocumento.Manter ? p.NumeroDocumento : alteracao.NumeroDocumento.Valor,
                alteracao.Emissao ?? p.DataEmissao,
                alteracao.PagadorId ?? p.PagadorId,
                alteracao.RecebedorId ?? p.RecebedorId,
                alteracao.Vencimento ?? p.DataVencimento,
                alteracao.FormaPagamentoId ?? p.FormaPagamentoId,
                cartaoId,
                alteracao.RemoverContaBancaria ? null : alteracao.ContaBancariaId ?? p.ContaBancariaId,
                p.DataLiquidacao,
                valorOriginal, desconto, juros, multa, p.QuantidadeParcelas,
                alteracao.Descricao ?? p.Descricao,
                alteracao.Observacao.Manter ? p.Observacao : alteracao.Observacao.Valor,
                rateios, Recorrencia: alteracao.Recorrencia,
                AtualizarParcelasFuturas: alteracao.ParcelasFuturas,
                DataCompra: cartaoId is null ? null : alteracao.DataCompra ?? p.DataCompra,
                ForcarProximaFatura: alteracao.ForcarProximaFatura,
                PropagarParaVinculada: alteracao.PropagarParaVinculada,
                CodigoPagamento: alteracao.CodigoPagamento,
                Participantes: alteracao.Participantes);

            var conta = (alteracao.EscopoRecorrencia == PreviaAlteracaoRecorrenciaService.EscopoEstaEFuturas
                    ? await comandosPagar.AlterarFuturasAsync(p.Id, request, cancellationToken)
                    : await comandosPagar.AtualizarAsync(p.Id, request, cancellationToken))
                ?? throw new InvalidOperationException("Conta a pagar não encontrada.");
            return Resultado(conta.Id, lancamento.Tipo, conta.Descricao, conta.ValorLiquido, conta.DataVencimento, conta.StatusNome,
                conta.Rateios.Select(r => new { categoria = r.ContaGerencialDescricao, valor = r.Valor }), conta.Recorrencia,
                conta.Participantes, CodigoPagamentoOperacao.Descrever(conta.Pagamento));
        }

        var r = lancamento.Receber!;
        var valorReceber = alteracao.Valor ?? r.ValorOriginal;
        var descontoReceber = alteracao.Desconto ?? r.ValorDesconto;
        var jurosReceber = alteracao.Juros ?? r.ValorJuros;
        var multaReceber = alteracao.Multa ?? r.ValorMulta;
        var liquidoReceber = CalculoFinanceiro.ValorLiquido(valorReceber, descontoReceber, jurosReceber, multaReceber);
        var rateiosReceber = await RateiosAsync(alteracao, r.Rateios, liquidoReceber, r.ValorLiquido,
            async (total, ct) => await auxiliarReceber.RecalcularRateiosAsync(r.Id, total, ct), cancellationToken);

        var requestReceber = new AtualizarContaReceberRequest(
            r.Id,
            alteracao.NumeroDocumento.Manter ? r.NumeroDocumento : alteracao.NumeroDocumento.Valor,
            alteracao.Emissao ?? r.DataEmissao,
            alteracao.RecebedorId ?? r.RecebedorId,
            alteracao.PagadorId ?? r.PagadorId,
            alteracao.Vencimento ?? r.DataVencimento,
            alteracao.FormaPagamentoId ?? r.FormaPagamentoId,
            alteracao.RemoverCartao ? null : alteracao.CartaoId ?? r.CartaoId,
            alteracao.RemoverContaBancaria ? null : alteracao.ContaBancariaId ?? r.ContaBancariaId,
            r.DataLiquidacao,
            valorReceber, descontoReceber, jurosReceber, multaReceber, r.QuantidadeParcelas,
            alteracao.Descricao ?? r.Descricao,
            alteracao.Observacao.Manter ? r.Observacao : alteracao.Observacao.Valor,
            rateiosReceber, Recorrencia: alteracao.Recorrencia,
            AtualizarParcelasFuturas: alteracao.ParcelasFuturas,
            PropagarParaVinculada: alteracao.PropagarParaVinculada,
            Participantes: alteracao.Participantes);

        var receber = (alteracao.EscopoRecorrencia == PreviaAlteracaoRecorrenciaService.EscopoEstaEFuturas
                ? await comandosReceber.AlterarFuturasAsync(r.Id, requestReceber, cancellationToken)
                : await comandosReceber.AtualizarAsync(r.Id, requestReceber, cancellationToken))
            ?? throw new InvalidOperationException("Conta a receber não encontrada.");
        return Resultado(receber.Id, lancamento.Tipo, receber.Descricao, receber.ValorLiquido, receber.DataVencimento, receber.StatusNome,
            receber.Rateios.Select(x => new { categoria = x.ContaGerencialDescricao, valor = x.Valor }), receber.Recorrencia,
            receber.Participantes);
    }

    /// <summary>
    /// Ocorrência de recorrência: o escopo é obrigatório (a tela pergunta "só esta" ou "esta e as futuras") e a
    /// confirmação mostra o resumo de alcance calculado no backend — o mesmo da prévia da tela.
    /// </summary>
    private async Task<string?> PlanejarEscopoRecorrenciaAsync(
        PlanoOperacao plano, DadosOperacao dados, LancamentoExistente lancamento, bool ehPagar, bool ignorar,
        CancellationToken cancellationToken)
    {
        var texto = dados.Texto(CampoEscopoRecorrencia);
        if (!lancamento.EhRecorrente)
        {
            if (texto is not null)
                plano.Pendente(CampoEscopoRecorrencia, "Este lançamento não pertence a uma recorrência; não há escopo de recorrência a escolher.");
            return null;
        }
        if (ignorar)
            return null;
        if (texto is null)
        {
            plano.Pendente(CampoEscopoRecorrencia,
                "Este lançamento pertence a uma recorrência. Alterar apenas esta ocorrência (SoEsta) ou esta e todas as futuras em aberto " +
                "(EstaEFuturas, que também atualiza o modelo da recorrência)?");
            return null;
        }
        if (!EscoposRecorrencia.Contains(texto, StringComparer.OrdinalIgnoreCase))
        {
            plano.Pendente(CampoEscopoRecorrencia, "escopoRecorrencia deve ser 'SoEsta' ou 'EstaEFuturas'.");
            return null;
        }

        var escopo = PreviaAlteracaoRecorrenciaService.NormalizarEscopo(texto);
        var previa = ehPagar
            ? await previaRecorrencia.PreverContaPagarAsync(lancamento.Id, escopo, cancellationToken)
            : await previaRecorrencia.PreverContaReceberAsync(lancamento.Id, escopo, cancellationToken);
        plano.Definir(CampoEscopoRecorrencia, "Escopo da recorrência",
            previa?.Resumo ?? (escopo == PreviaAlteracaoRecorrenciaService.EscopoSoEsta ? "só esta ocorrência" : "esta e as futuras em aberto"),
            escopo, OrigemValor.Informado);
        if (previa is { EditadasSobrescritas: > 0 })
            plano.Avisar($"{previa.EditadasSobrescritas} ocorrência(s) futura(s) editada(s) à mão será(ão) sobrescrita(s): " +
                string.Join(", ", previa.Itens.Where(i => i.EditadaIndividualmente).Select(i => i.Competencia[5..] + "/" + i.Competencia[..4])) + ".");
        if (previa is { LiquidadasIgnoradas: > 0 })
            plano.Avisar($"{previa.LiquidadasIgnoradas} ocorrência(s) já liquidada(s) não muda(m).");
        return escopo;
    }

    private static decimal? ComponenteValor(
        PlanoOperacao plano, DadosOperacao dados, string campo, string rotulo, decimal atual, bool maiorQueZero)
    {
        var valor = dados.Decimal(campo);
        if (valor is null)
            return null;
        if (maiorQueZero ? valor <= 0 : valor < 0)
        {
            plano.Pendente(campo, maiorQueZero ? "O valor deve ser maior que zero." : $"{rotulo} não pode ser negativo (0 limpa).");
            return null;
        }

        plano.Definir(campo, rotulo, $"{Formato.Moeda(atual)} → {Formato.Moeda(valor.Value)}", valor.Value, OrigemValor.Informado);
        return valor;
    }

    private async Task<Guid?> ReferenciaAsync(
        PlanoOperacao plano, DadosOperacao dados, string campo, string rotulo, string? nomeAtual,
        CancellationToken cancellationToken, TipoReferencia tipo = TipoReferencia.Pessoa)
    {
        if (dados.Texto(campo) is not { } termo)
            return null;

        var item = await campos.ResolverInformadoAsync(plano, campo, tipo, termo, cancellationToken);
        if (item is null)
            return null;

        plano.Definir(campo, rotulo, $"{nomeAtual ?? "—"} → {item.Nome}", item.Id, OrigemValor.Informado);
        return item.Id;
    }

    /// <summary>Texto que pode ser limpo com "-": ausente mantém, "-" limpa, outro valor substitui.</summary>
    private static TextoAlteracao TextoAnulavel(
        PlanoOperacao plano, DadosOperacao dados, string campo, string rotulo, string? atual)
    {
        var texto = dados.Texto(campo);
        if (texto is null)
            return TextoAlteracao.ManterAtual;
        if (texto == "-")
        {
            plano.Definir(campo, rotulo, $"{atual ?? "—"} → (limpo)", string.Empty, OrigemValor.Informado);
            return new TextoAlteracao(false, null);
        }

        plano.Definir(campo, rotulo, $"{atual ?? "—"} → {texto}", texto, OrigemValor.Informado);
        return new TextoAlteracao(false, texto);
    }

    private async Task<IReadOnlyList<RateioRequest>?> RateiosInformadosAsync(
        PlanoOperacao plano, DadosOperacao dados, TipoReferencia tipoCategoria, decimal novoLiquido,
        CancellationToken cancellationToken)
    {
        var itens = dados.Itens("rateios");
        plano.AdicionarPendencias(dados.ErrosFormato);
        if (itens.Count == 0)
        {
            if (!plano.PossuiPendencia("rateios"))
                plano.Pendente("rateios", "Informe ao menos um item de rateio (categoria e valor).");
            return null;
        }

        var rateios = new List<RateioRequest>();
        var exibicao = new List<string>();
        var impressao = new List<string>();
        foreach (var item in itens)
        {
            var termo = item.Texto("categoria");
            var valorItem = item.Decimal("valor");
            plano.AdicionarPendencias(item.ErrosFormato.Select(e => new PendenciaCampo("rateios", e.Mensagem)));

            if (termo is null)
            {
                plano.Pendente("rateios", "Cada item do rateio precisa da categoria.");
                continue;
            }
            if (valorItem is null or <= 0)
            {
                plano.Pendente("rateios", "Cada item do rateio precisa de um valor maior que zero.");
                continue;
            }

            var categoria = await campos.ResolverInformadoAsync(plano, "rateios", tipoCategoria, termo, cancellationToken);
            if (categoria is null)
                continue;

            rateios.Add(new RateioRequest(categoria.Id, valorItem.Value));
            exibicao.Add($"{categoria.Nome}: {Formato.Moeda(valorItem.Value)}");
            impressao.Add($"{categoria.Id}:{valorItem.Value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}");
        }

        if (rateios.Count != itens.Count)
            return null;

        if (rateios.Select(r => r.ContaGerencialId).Distinct().Count() != rateios.Count)
        {
            plano.Pendente("rateios", "O rateio tem categoria repetida; junte os valores em um item só por categoria.");
            return null;
        }

        var soma = rateios.Sum(r => r.Valor);
        if (soma != novoLiquido)
        {
            plano.Pendente("rateios",
                $"A soma do rateio ({Formato.Moeda(soma)}) deve fechar exatamente o valor líquido ({Formato.Moeda(novoLiquido)}).");
            return null;
        }

        plano.Definir("rateios", "Rateio", string.Join("; ", exibicao), string.Join(",", impressao), OrigemValor.Informado);
        return rateios;
    }

    /// <summary>
    /// Rateio informado → como veio; categoria nova → 100% nela; líquido igual →
    /// rateio atual intacto; líquido novo → redistribuição proporcional pela mesma
    /// regra da liquidação com valor diferente.
    /// </summary>
    /// <summary>
    /// Só categoria/rateio: grava pelo caminho de reclassificação (o mesmo da tela), que não toca
    /// valor, status, vencimento nem fatura e por isso vale para liquidado e mês/fatura fechados.
    /// </summary>
    private async Task<object> AlterarSomenteCategoriaAsync(Alteracao alteracao, CancellationToken cancellationToken)
    {
        var lancamento = alteracao.Lancamento;
        var liquido = lancamento.Pagar?.ValorLiquido ?? lancamento.Receber!.ValorLiquido;
        IReadOnlyCollection<RateioRequest> rateios = alteracao.Rateios
            ?? [new RateioRequest(alteracao.CategoriaId!.Value, liquido)];
        var request = new AlterarCategoriaLancamentoRequest(rateios);

        if (lancamento.Pagar is { } p)
        {
            var conta = await reclassificacao.AlterarCategoriaContaPagarAsync(p.Id, request, cancellationToken)
                ?? throw new InvalidOperationException("Conta a pagar não encontrada.");
            return Resultado(conta.Id, lancamento.Tipo, conta.Descricao, conta.ValorLiquido, conta.DataVencimento, conta.StatusNome,
                conta.Rateios.Select(r => new { categoria = r.ContaGerencialDescricao, valor = r.Valor }), conta.Recorrencia,
                conta.Participantes);
        }

        var receber = await reclassificacao.AlterarCategoriaContaReceberAsync(lancamento.Receber!.Id, request, cancellationToken)
            ?? throw new InvalidOperationException("Conta a receber não encontrada.");
        return Resultado(receber.Id, lancamento.Tipo, receber.Descricao, receber.ValorLiquido, receber.DataVencimento, receber.StatusNome,
            receber.Rateios.Select(r => new { categoria = r.ContaGerencialDescricao, valor = r.Valor }), receber.Recorrencia,
            receber.Participantes);
    }

    private static async Task<IReadOnlyCollection<RateioRequest>> RateiosAsync(
        Alteracao alteracao,
        IReadOnlyCollection<RateioResponse> atuais,
        decimal novoValorLiquido,
        decimal liquidoAtual,
        Func<decimal, CancellationToken, Task<IReadOnlyCollection<RateioPlano>>> recalcular,
        CancellationToken cancellationToken)
    {
        if (alteracao.Rateios is { } informados)
            return informados;

        if (alteracao.CategoriaId is { } categoriaId)
            return [new RateioRequest(categoriaId, novoValorLiquido)];

        if (novoValorLiquido == liquidoAtual)
            return atuais.Select(x => new RateioRequest(x.ContaGerencialId, x.Valor)).ToList();

        var recalculados = await recalcular(novoValorLiquido, cancellationToken);
        return recalculados.Select(x => new RateioRequest(x.ContaGerencialId, x.Valor)).ToList();
    }

    /// <summary>
    /// Conta única: 'divisaoEntrePagadores' substitui as cotas (fechando o líquido novo), removerDivisao
    /// limpa; sem nenhum dos dois, as cotas atuais acompanham um novo líquido na mesma proporção. O
    /// principal precisa estar na divisão (regra do serviço): o informado, o atual ou o primeiro.
    /// </summary>
    private async Task<DivisaoAlterada?> PlanejarDivisaoAsync(
        PlanoOperacao plano, DadosOperacao dados, LancamentoExistente lancamento, decimal novoLiquido, decimal liquidoAtual,
        Guid? pagadorInformado, bool parcelasFuturas, CancellationToken cancellationToken)
    {
        var ehPagar = lancamento.Tipo == LancamentoExistente.TipoPagar;
        var (atuais, principalAtual, nomePrincipalAtual) = lancamento.Pagar is { } p
            ? (p.Participantes, p.PagadorId, p.PagadorNome)
            : (lancamento.Receber!.Participantes, (Guid?)lancamento.Receber.PagadorId, lancamento.Receber.PagadorNome);
        var antes = atuais.Count == 0 ? "sem divisão" : DescreverCotas(atuais.Select(a => (a.Nome, a.Valor)));
        var remover = dados.Booleano(CampoRemoverDivisao) == true;
        var informada = dados.Informado(PlanejadorLancamento.CampoDivisao);

        if (remover && informada)
        {
            plano.Pendente(CampoRemoverDivisao, "Informe a nova divisaoEntrePagadores OU removerDivisao=true, não os dois.");
            return null;
        }

        if (remover)
        {
            if (atuais.Count == 0)
            {
                plano.Pendente(CampoRemoverDivisao, "Este lançamento não tem divisão entre participantes para remover.");
                return null;
            }

            plano.Definir(CampoRemoverDivisao, "Participantes (cotas)",
                $"{antes} → sem divisão (100% de {nomePrincipalAtual ?? "—"})", true, OrigemValor.Informado);
            AvisarSerie(plano, lancamento, parcelasFuturas, "a remoção da divisão");
            return new DivisaoAlterada([], null);
        }

        if (informada)
        {
            if (novoLiquido <= 0)
                return null;
            var divisao = await planejador.ResolverDivisaoAsync(plano, dados, novoLiquido,
                ehPagar
                    ? pessoa => pessoa.EhMembro ? null : $"'{pessoa.Nome}' não é um membro da família (pagador e recebedor); na divisão do gasto só entram membros."
                    : pessoa => pessoa.EhPagador ? null : $"'{pessoa.Nome}' não está marcado como pagador no cadastro.",
                cancellationToken);
            if (divisao is null)
                return null;

            var ids = divisao.PessoaIds;
            var nomes = divisao.Nomes!;
            var principal = pagadorInformado is { } informado && ids.Contains(informado) ? informado
                : pagadorInformado is null && principalAtual is { } atualId && ids.Contains(atualId) ? atualId
                : ids[0];
            var nomePrincipal = nomes[ids.ToList().IndexOf(principal)];
            if (pagadorInformado is { } fora && fora != principal)
                plano.Avisar($"O pagador informado não está na divisão; o principal da conta passa a ser o primeiro da lista ({nomePrincipal}).");

            var impressao = plano.Valores.First(v => v.Campo == PlanejadorLancamento.CampoDivisao).Impressao;
            plano.Definir(PlanejadorLancamento.CampoDivisao, "Participantes (cotas)",
                $"{antes} → {DescreverCotas(nomes.Zip(divisao.Valores))}", impressao, OrigemValor.Informado);
            if (principal != principalAtual)
                plano.Definir("pagador", "Pagador principal", $"{nomePrincipalAtual ?? "—"} → {nomePrincipal}", principal,
                    pagadorInformado == principal ? OrigemValor.Informado : OrigemValor.Padrao);
            else
                plano.Definir("principalDivisao", "Pagador principal", $"{nomePrincipal} (sem mudança)", principal, OrigemValor.Padrao);
            AvisarSerie(plano, lancamento, parcelasFuturas, "a nova divisão");
            return new DivisaoAlterada(ids.Zip(divisao.Valores, (id, valor) => new ParticipanteContaRequest(id, valor)).ToList(),
                principal != principalAtual ? principal : null);
        }

        if (atuais.Count == 0)
            return null;

        var principalFinal = pagadorInformado ?? principalAtual;
        if (pagadorInformado is { } novo && novo != principalAtual && atuais.All(a => a.PessoaId != novo))
        {
            plano.Pendente("pagador",
                $"A conta está dividida ({antes}) e o novo pagador não está entre os participantes. " +
                "Informe a nova divisaoEntrePagadores incluindo-o, ou removerDivisao=true.");
            return null;
        }

        if (novoLiquido == liquidoAtual || novoLiquido <= 0)
            return null;

        // Líquido novo sem divisão informada: as cotas acompanham na mesma proporção.
        var ordem = atuais.OrderBy(a => a.PessoaId == principalFinal ? 0 : 1).ToList();
        var cotas = CotasParticipantes.Proporcionais(
            ordem.Select(a => new CotaParticipante(a.PessoaId, a.Valor)).ToList(), liquidoAtual, novoLiquido);
        plano.Definir(PlanejadorLancamento.CampoDivisao, "Participantes (cotas)",
            $"{antes} → {DescreverCotas(ordem.Zip(cotas, (a, c) => (a.Nome, c.Valor)))} (mesma proporção)",
            string.Join(",", cotas.Select(c => $"{c.PessoaId}:{c.Valor.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}")),
            OrigemValor.Padrao);
        return new DivisaoAlterada(cotas.Select(c => new ParticipanteContaRequest(c.PessoaId, c.Valor)).ToList(), null);
    }

    private static void AvisarSerie(PlanoOperacao plano, LancamentoExistente lancamento, bool parcelasFuturas, string oQue)
    {
        if (lancamento.EhRecorrente)
            plano.Avisar($"Conta recorrente: {oQue} vale também para as ocorrências futuras em aberto da recorrência (cotas na mesma proporção do valor de cada uma), como na tela.");
        if (parcelasFuturas)
            plano.Avisar($"Parcelado: {oQue} vale também para as parcelas seguintes em aberto.");
    }

    private static string DescreverCotas(IEnumerable<(string Nome, decimal Valor)> cotas) =>
        string.Join("; ", cotas.Select(c => $"{c.Nome}: {Formato.Moeda(c.Valor)}"));

    private static IReadOnlyCollection<RateioResponse> Rateios(LancamentoExistente lancamento) =>
        lancamento.Pagar?.Rateios ?? lancamento.Receber!.Rateios;

    private static object Resultado(Guid id, string tipo, string descricao, decimal valor, DateOnly vencimento, string status, object rateios,
        RecorrenciaResponse? regra, IReadOnlyCollection<ParticipanteContaResponse> participantes, object? codigoPagamento = null) => new
    {
        codigoPagamento,
        id,
        tipo,
        descricao,
        valor,
        vencimento,
        status,
        rateios,
        participantes = participantes.Select(x => new { pessoa = x.Nome, valor = x.Valor, percentual = x.Percentual }),
        recorrencia = regra is null
            ? null
            : (object)new { id = regra.Id, diaVencimento = regra.DiaOrdemMensal, dataInicio = regra.DataInicio, dataFim = regra.DataFim, ativa = regra.Ativa }
    };

    /// <summary>
    /// Conta a pagar consolidada da fatura (INT-28): é gerida pela fatura. Só o código de pagamento
    /// pode ser alterado por aqui, e vai para a fatura pelo mesmo serviço da tela
    /// (<c>FaturaCartaoAppService.DefinirCodigoPagamentoAsync</c>), que o espelha na conta.
    /// </summary>
    private async Task<Guid?> FaturaDaContaAsync(Guid contaId, CancellationToken cancellationToken) =>
        await db.ContasPagar.AsNoTracking()
            .Where(x => x.Id == contaId && x.FaturaCartaoId.HasValue && !x.CartaoId.HasValue)
            .Select(x => x.FaturaCartaoId)
            .FirstOrDefaultAsync(cancellationToken);

    private static PlanoOperacao PlanejarContaDaFatura(PlanoOperacao plano, DadosOperacao dados, Guid faturaId)
    {
        var outrosCampos = CamposAlteraveis.Where(c => c != CodigoPagamentoOperacao.Campo).Any(dados.Informado)
            || CamposRecorrencia.Any(dados.Informado);
        if (outrosCampos || !dados.Presente(CodigoPagamentoOperacao.Campo))
        {
            plano.Pendente("id",
                "Esta é a conta da fatura do cartão: altere ou cancele pela fatura (gerenciar_fatura: reabrir/estornar). " +
                "Por aqui só o codigoPagamento pode ser alterado (ele é gravado na fatura).");
            return plano;
        }

        var codigo = CodigoPagamentoOperacao.Planejar(plano, dados, permiteRemover: true);
        plano.Definir("faturaId", "Fatura do cartão", faturaId.ToString(), faturaId, OrigemValor.Cadastro);
        if (codigo is not null)
            plano.Comando = new CodigoContaDaFatura(faturaId);
        plano.AdicionarPendencias(dados.ErrosFormato);
        return plano;
    }

    private async Task<object> AlterarCodigoContaDaFaturaAsync(
        PlanoOperacao plano, CodigoContaDaFatura comando, CancellationToken cancellationToken)
    {
        var codigo = plano.Valores.FirstOrDefault(v => v.Campo == CodigoPagamentoOperacao.Campo)?.Impressao;
        _ = await faturas.DefinirCodigoPagamentoAsync(comando.FaturaId, string.IsNullOrEmpty(codigo) ? null : codigo, cancellationToken)
            ?? throw new InvalidOperationException("Fatura não encontrada.");
        var contaId = Guid.Parse(plano.Valores.First(v => v.Campo == "id").Impressao);
        var conta = await consultaPagar.ObterPorIdAsync(contaId, cancellationToken)
            ?? throw new InvalidOperationException("Conta a pagar não encontrada.");
        return Resultado(conta.Id, LancamentoExistente.TipoPagar, conta.Descricao, conta.ValorLiquido, conta.DataVencimento, conta.StatusNome,
            conta.Rateios.Select(r => new { categoria = r.ContaGerencialDescricao, valor = r.Valor }), conta.Recorrencia,
            conta.Participantes, CodigoPagamentoOperacao.Descrever(conta.Pagamento));
    }

    private sealed record CodigoContaDaFatura(Guid FaturaId);

    private sealed record TextoAlteracao(bool Manter, string? Valor)
    {
        public static TextoAlteracao ManterAtual => new(true, null);
    }

    private sealed record Alteracao(
        LancamentoExistente Lancamento,
        string? Descricao,
        decimal? Valor,
        decimal? Desconto,
        decimal? Juros,
        decimal? Multa,
        DateOnly? Vencimento,
        DateOnly? Emissao,
        DateOnly? DataCompra,
        TextoAlteracao NumeroDocumento,
        Guid? RecebedorId,
        Guid? PagadorId,
        Guid? FormaPagamentoId,
        Guid? CartaoId,
        bool RemoverCartao,
        Guid? ContaBancariaId,
        bool RemoverContaBancaria,
        Guid? CategoriaId,
        IReadOnlyList<RateioRequest>? Rateios,
        TextoAlteracao Observacao,
        bool ParcelasFuturas,
        bool PropagarParaVinculada,
        RecorrenciaConfigRequest? Recorrencia,
        string? CodigoPagamento = null,
        IReadOnlyList<ParticipanteContaRequest>? Participantes = null,
        bool SomenteCategoria = false,
        string? EscopoRecorrencia = null,
        bool ForcarProximaFatura = false);

    /// <summary>Nova divisão (vazia = remover) e, quando muda, o novo pagador principal.</summary>
    private sealed record DivisaoAlterada(IReadOnlyList<ParticipanteContaRequest> Participantes, Guid? PrincipalId);

    /// <summary>Valores atuais uniformizados de pagar/receber, para o resumo "de → para".</summary>
    private sealed record ValoresAtuais(
        string? NumeroDocumento,
        DateOnly DataEmissao,
        DateOnly? DataCompra,
        string? PagadorNome,
        string? RecebedorNome,
        Guid FormaPagamentoId,
        string FormaPagamentoNome,
        bool FormaPagamentoEhCartao,
        Guid? CartaoId,
        string? CartaoNome,
        Guid? ContaBancariaId,
        string? ContaBancariaNome,
        decimal ValorOriginal,
        decimal ValorDesconto,
        decimal ValorJuros,
        decimal ValorMulta,
        decimal ValorLiquido,
        object? ContaVinculada)
    {
        public static ValoresAtuais De(LancamentoExistente lancamento) =>
            lancamento.Pagar is { } p
                ? new ValoresAtuais(p.NumeroDocumento, p.DataEmissao, p.DataCompra, p.PagadorNome, p.RecebedorNome,
                    p.FormaPagamentoId, p.FormaPagamentoNome, p.FormaPagamentoEhCartao, p.CartaoId, p.CartaoNome,
                    p.ContaBancariaId, p.ContaBancariaNome, p.ValorOriginal, p.ValorDesconto, p.ValorJuros,
                    p.ValorMulta, p.ValorLiquido, p.ContaVinculada)
                : DeReceber(lancamento.Receber!);

        private static ValoresAtuais DeReceber(ContaReceberDetalheResponse r) =>
            new(r.NumeroDocumento, r.DataEmissao, null, r.PagadorNome, r.RecebedorNome,
                r.FormaPagamentoId, r.FormaPagamentoNome, r.FormaPagamentoEhCartao, r.CartaoId, r.CartaoNome,
                r.ContaBancariaId, r.ContaBancariaNome, r.ValorOriginal, r.ValorDesconto, r.ValorJuros,
                r.ValorMulta, r.ValorLiquido, r.ContaVinculada);
    }
}
