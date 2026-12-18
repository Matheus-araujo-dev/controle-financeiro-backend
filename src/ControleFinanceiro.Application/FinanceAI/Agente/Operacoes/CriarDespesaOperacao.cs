using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Registra uma despesa (conta a pagar) a partir de uma mensagem livre:
/// "gastei 45,90 no mercado no cartão Nubank". Usa o mesmo serviço da tela,
/// então valem as mesmas regras (fatura do cartão, liquidação, rateio).
/// Paridade com o formulário da tela: desconto/juros/multa, rateio múltiplo
/// por categoria, divisão entre pagadores, número do documento, conta
/// vinculada de origem e baixa com data/forma próprias.
/// </summary>
public sealed class CriarDespesaOperacao(
    PlanejadorLancamento planejador,
    ISugestaoLancamentoService sugestoes,
    IAppDbContext db,
    IContaPagarCriacaoService criacao,
    IAtomicOperation atomico,
    Financeiro.Recorrencias.RecorrenciaAppService recorrencias,
    Cadastros.Pessoas.PessoaAvulsaAppService avulsas,
    Financeiro.Common.DuplicidadeContaService duplicidade) : IOperacaoAgente
{
    internal const int TamanhoMaximoDescricao = Financeiro.Common.RegrasLancamentoConta.TamanhoMaximoDescricao;
    internal const int TamanhoMaximoObservacao = Financeiro.Common.RegrasLancamentoConta.TamanhoMaximoObservacao;
    internal const int MaximoParcelas = Financeiro.Common.RegrasLancamentoConta.MaximoParcelas;

    public string Nome => "criar_lancamento";

    public string Titulo => "Registrar despesa";

    public string Descricao =>
        "Registra uma despesa/gasto/conta a pagar (à vista, parcelada, no cartão ou já paga), com os mesmos campos da tela: " +
        "desconto/juros/multa, rateio em várias categorias, divisão entre pagadores, número do documento, conta vinculada " +
        "de origem e baixa com data/forma próprias. Categoria, forma de pagamento, cartão e conta são inferidos do cadastro " +
        "e do histórico do fornecedor quando não informados.";

    public IReadOnlyList<CampoOperacao> Campos { get; } =
    [
        new("descricao", TipoCampo.Texto, "O que foi comprado/pago (ex.: 'Mercado', 'Conta de luz').", Obrigatorio: true),
        new("valor", TipoCampo.Numero, "Valor original total em reais (ex.: 45.90). Se parcelado, o total da compra. Com desconto/juros/multa, o líquido é calculado.", Obrigatorio: true),
        .. PlanejadorLancamento.CamposComponentes,
        new("recebedor", TipoCampo.Referencia, "Fornecedor/quem recebeu o dinheiro. Se não existir, vira pessoa avulsa (reaproveitada pelo nome nas próximas vezes; confirme com cadastrarRecebedor=true quando houver nomes parecidos)."),
        new("recebedorNome", TipoCampo.Texto, "Alternativa a 'recebedor': nome livre do fornecedor. Se não existir pessoa com esse nome (sem diferença de maiúsculas/acentos), vira pessoa avulsa."),
        new("categoria", TipoCampo.Referencia, "Categoria de despesa (conta gerencial) única. Padrão: categoria do fornecedor ou do histórico. Para várias categorias use 'rateios'."),
        new(PlanejadorLancamento.CampoRateios, TipoCampo.Lista,
            "Rateio do valor líquido em várias categorias: lista de {categoria, valor} somando o líquido, ou {categoria, percentual} somando 100%.",
            Itens: PlanejadorLancamento.ItensRateio("despesa")),
        new("formaPagamento", TipoCampo.Referencia, "Forma de pagamento do título (Pix, débito, boleto, cartão de crédito...)."),
        new("cartao", TipoCampo.Referencia, "Cartão de crédito usado (obrigatório quando a forma é cartão)."),
        new("contaBancaria", TipoCampo.Referencia, "Conta bancária de onde saiu/sairá o dinheiro (necessária se já foi pago fora do cartão)."),
        new("pagador", TipoCampo.Referencia, "Membro da família responsável pelo gasto (um só; para dividir use 'divisaoEntrePagadores')."),
        new(PlanejadorLancamento.CampoDivisao, TipoCampo.Lista,
            "Divisão do gasto entre pagadores (membros da família): lista de {pagador, valor} somando o valor total, {pagador, percentual} somando 100%, ou só {pagador} para dividir igualmente. Informe também 'modoDivisao' (\"unica\" para gasto compartilhado que é uma conta só; \"cada\" só se cada um tem a própria conta).",
            Itens: PlanejadorLancamento.ItensDivisao("Membro da família responsável")),
        PlanejadorLancamento.CampoModo("pagador"),
        new("data", TipoCampo.Data, "Data da compra/emissão (padrão: hoje). Aceita 'hoje', 'ontem', dd/MM/aaaa."),
        new("vencimento", TipoCampo.Data, "Vencimento (fora do cartão; padrão: a data da compra)."),
        new("parcelas", TipoCampo.Inteiro, "Quantidade de parcelas (padrão: 1)."),
        new("pago", TipoCampo.Booleano, "true se já foi pago (fora do cartão)."),
        new("dataPagamento", TipoCampo.Data, "Data em que foi pago/baixado, se diferente da emissão/vencimento (implica pago=true; fora do cartão)."),
        new("formaPagamentoBaixa", TipoCampo.Referencia, "Forma usada na baixa/pagamento, se diferente da forma do título (ex.: boleto pago via Pix). Como na tela, o lançamento guarda uma forma só: a da baixa."),
        new("contaVinculadaOrigemId", TipoCampo.Texto, "ID da conta a receber de origem à qual esta despesa fica vinculada (conta vinculada/reembolso). Use buscar_contas_a_receber para localizar."),
        new("observacao", TipoCampo.Texto, "Observação livre."),
        new(CodigoPagamentoOperacao.Campo, TipoCampo.Texto, CodigoPagamentoOperacao.DescricaoCampo),
        PlanejadorLancamento.CampoCriarMesmoAssim,
        new("forcarProximaFatura", TipoCampo.Booleano, "true para lançar na próxima fatura quando a da data da compra já estiver paga/fechada."),
        new(PlanejadorLancamento.CampoCadastrar("recebedor"), TipoCampo.Booleano, "true para registrar o recebedor informado como nova pessoa avulsa mesmo havendo nomes parecidos."),
        .. RecorrenciaOperacao.Campos,
        CodigoPagamentoOperacao.CampoCodigosPorCompetencia
    ];

    public async Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken)
    {
        var plano = new PlanoOperacao();
        var hoje = dados.Hoje;

        var descricao = dados.Texto("descricao");
        if (descricao is null)
            plano.Pendente("descricao", "O que foi comprado/pago?");
        // Mesma regra da execução (RegrasLancamentoConta): parcelada, o marcador " n/N" cabe nos 200.
        else if (Financeiro.Common.RegrasLancamentoConta.ErroDescricao(descricao, dados.Inteiro("parcelas") ?? 1) is { } erroDescricao)
            plano.Pendente("descricao", erroDescricao);
        else
            plano.Definir("descricao", "Descrição", descricao, descricao, OrigemValor.Informado);

        var valor = dados.Decimal("valor");
        if (valor is null)
        {
            if (!dados.Informado("valor"))
                plano.Pendente("valor", "Qual foi o valor?");
        }
        else if (valor <= 0)
            plano.Pendente("valor", "O valor deve ser maior que zero.");
        else
            plano.Definir("valor", "Valor", Formato.Moeda(valor.Value), valor.Value, OrigemValor.Informado);

        var componentes = planejador.PlanejarComponentes(plano, dados, valor is > 0 ? valor : null);
        var numeroDocumento = planejador.PlanejarNumeroDocumento(plano, dados);

        // Baixa com data própria: "paguei ontem" sem data de compra usa o dia do pagamento como emissão.
        var dataPagamento = dados.Data("dataPagamento");
        if (dataPagamento is { } pagamento && pagamento > hoje)
            plano.Pendente("dataPagamento", Financeiro.Common.RegrasLancamentoConta.MensagemPagamentoFuturo);

        var data = dados.Data("data") ?? dataPagamento ?? hoje;
        plano.Definir("data", "Data", Formato.Data(data), data, dados.Informado("data") ? OrigemValor.Informado : OrigemValor.Padrao);
        if (dataPagamento is { } baixa && baixa < data)
            plano.Pendente("dataPagamento", $"A data do pagamento ({Formato.Data(baixa)}) é anterior à data da compra/emissão ({Formato.Data(data)}). Qual é a data correta?");

        var parcelas = dados.Inteiro("parcelas") ?? 1;
        if (parcelas is < 1 or > MaximoParcelas)
            plano.Pendente("parcelas", Financeiro.Common.RegrasLancamentoConta.MensagemParcelas);
        else if (parcelas > 1 || dados.Informado("parcelas"))
            plano.Definir("parcelas", "Parcelas",
                componentes.Liquido is { } liquidoParcelas && parcelas > 1 ? $"{parcelas}x de {Formato.Moeda(Math.Round(liquidoParcelas / parcelas, 2))}" : parcelas.ToString(System.Globalization.CultureInfo.InvariantCulture),
                parcelas, OrigemValor.Informado);

        var observacao = dados.Texto("observacao");
        if (observacao is { Length: > TamanhoMaximoObservacao })
            plano.Pendente("observacao", Financeiro.Common.RegrasLancamentoConta.MensagemObservacao);
        else if (observacao is not null)
            plano.Definir("observacao", "Observação", observacao, observacao, OrigemValor.Informado);

        // Fornecedor primeiro: ele destrava categoria/forma/cartão pelo histórico.
        var sugestaoPorDescricao = await sugestoes.SugerirDespesaAsync(null, descricao, cancellationToken);
        var recebedor = await planejador.ResolverContraparteAsync(
            plano, dados, "recebedor", "Recebedor", "fornecedor",
            p => p.EhRecebedor ? null : $"'{p.Nome}' não está marcado como recebedor no cadastro.",
            sugestaoPorDescricao.Ocorrencias > 0 ? sugestaoPorDescricao.RecebedorId : null,
            "Para quem foi o pagamento (fornecedor/estabelecimento)? Se não estiver cadastrado, informe o nome que ele será cadastrado.",
            descricao, cancellationToken);

        var sugestao = recebedor?.Id is { } recebedorId
            ? await sugestoes.SugerirDespesaAsync(recebedorId, descricao, cancellationToken)
            : sugestaoPorDescricao;

        // Rateio múltiplo dispensa a categoria única; se as duas vierem, precisam concordar.
        var rateios = await planejador.ResolverRateiosAsync(plano, dados, TipoReferencia.CategoriaDespesa, componentes.Liquido, cancellationToken);
        ItemReferencia? categoria = null;
        if (rateios is null && !dados.Informado(PlanejadorLancamento.CampoRateios))
        {
            categoria = await planejador.Campos.ResolverAsync(plano, dados, "categoria", "Categoria", TipoReferencia.CategoriaDespesa,
                "Em qual categoria de despesa?", cancellationToken,
                new Padrao(recebedor?.ContaGerencialDespesaId, OrigemValor.Cadastro),
                new Padrao(sugestao.ContaGerencialId, OrigemValor.Historico));
        }
        else if (dados.Informado("categoria"))
        {
            categoria = await planejador.Campos.ResolverInformadoAsync(plano, "categoria", TipoReferencia.CategoriaDespesa,
                dados.Texto("categoria")!, cancellationToken);
            if (categoria is not null && rateios is not null && rateios.All(r => r.ContaGerencialId != categoria.Id))
                plano.Pendente("categoria", $"A categoria '{categoria.Nome}' não está no rateio informado. Ajuste a categoria ou o rateio.");
            else if (categoria is not null)
                plano.Definir("categoria", "Categoria", categoria.Nome, categoria.Id, OrigemValor.Informado);
        }

        var modoDivisao = PlanejadorLancamento.PlanejarModoDivisao(plano, dados);
        var divisao = await planejador.ResolverDivisaoAsync(plano, dados, valor is > 0 ? valor : null,
            p => p.EhMembro ? null : $"'{p.Nome}' não é um membro da família (pagador e recebedor); na divisão do gasto só entram membros.",
            cancellationToken);

        // Forma da baixa: como na tela há uma forma só; se vier separada, ela é a forma do lançamento.
        var formaBaixa = await planejador.ResolverFormaBaixaAsync(plano, dados, "formaPagamentoBaixa", "Forma da baixa", cancellationToken);
        var cartaoInformado = dados.Informado("cartao");
        var forma = dados.Informado("formaPagamentoBaixa") && !dados.Informado("formaPagamento") && !cartaoInformado
            ? formaBaixa
            : await planejador.ResolverFormaPagamentoAsync(plano, dados, cartaoInformado, sugestao.FormaPagamentoId, cancellationToken);
        if (formaBaixa is not null)
        {
            if (dados.Informado("formaPagamento") && forma is not null && forma.Id != formaBaixa.Id)
            {
                plano.Pendente("formaPagamentoBaixa",
                    $"Foram informadas duas formas ('{forma.Nome}' no título e '{formaBaixa.Nome}' na baixa), mas o lançamento guarda uma forma só, como na tela. Qual fica?");
                forma = null;
            }
            else if (!dados.Informado("formaPagamento"))
            {
                forma = formaBaixa;
                plano.Definir("formaPagamento", "Forma de pagamento", forma.Nome, forma.Id, OrigemValor.Informado);
            }
        }

        CartaoInfo? cartao = null;
        Guid? contaBancariaId = null;
        bool? forcarProximaFatura = false;
        var pago = dados.Booleano("pago") ?? dataPagamento is not null;
        var vencimento = data;

        if (forma is { EhCartao: true })
        {
            cartao = await planejador.ResolverCartaoAsync(plano, dados, sugestao.CartaoId, cancellationToken);
            if (cartao is not null)
                forcarProximaFatura = await planejador.PlanejarFaturaAsync(plano, dados, cartao, data, cancellationToken);
            if (dataPagamento is not null)
                plano.Pendente("dataPagamento", "Compras no cartão são quitadas pelo pagamento da fatura; não há baixa direta com data própria. Remova 'dataPagamento' ou informe a forma fora do cartão.");
            else if (pago)
                plano.Avisar("Compras no cartão são quitadas pelo pagamento da fatura; 'pago' foi ignorado.");
            pago = false;
        }
        else if (forma is not null)
        {
            if (cartaoInformado)
                plano.Pendente("formaPagamento", $"O cartão foi informado, mas a forma '{forma.Nome}' não é de cartão. Qual a forma de pagamento correta?");

            vencimento = dados.Data("vencimento") ?? data;
            if (vencimento != data || dados.Informado("vencimento"))
                plano.Definir("vencimento", "Vencimento", Formato.Data(vencimento), vencimento,
                    dados.Informado("vencimento") ? OrigemValor.Informado : OrigemValor.Padrao);

            var precisaConta = pago || forma.BaixarAutomaticamente;
            if (pago)
            {
                plano.Definir("pago", "Já pago", Formato.SimNao(true), true, OrigemValor.Informado);
                if (dataPagamento is { } dataBaixa)
                    plano.Definir("dataPagamento", "Data do pagamento", Formato.Data(dataBaixa), dataBaixa, OrigemValor.Informado);
                if (parcelas > 1)
                    plano.Avisar("Com baixa na criação, todas as parcelas são baixadas (cada uma no seu mês), como no formulário da tela.");
            }
            else if (forma.BaixarAutomaticamente)
            {
                plano.Definir("pago", "Já pago", "Sim (baixa automática da forma)", true, OrigemValor.Cadastro);
                plano.Avisar($"ATENÇÃO: a forma '{forma.Nome}' está configurada com baixa automática, então o lançamento será criado como PAGO (baixa na data de emissão, saindo da conta bancária). Se ainda não foi pago, use outra forma ou desative a baixa automática da forma antes de confirmar.");
            }
            contaBancariaId = await planejador.ResolverContaBancariaAsync(plano, dados, precisaConta,
                "De qual conta bancária saiu o dinheiro?", cancellationToken,
                new Padrao(sugestao.ContaBancariaId, OrigemValor.Historico),
                new Padrao(precisaConta ? await sugestoes.ContaBancariaMaisUsadaAsync(cancellationToken) : null, OrigemValor.Historico));
        }

        var categoriaParaMembro = categoria?.Id ?? rateios?.FirstOrDefault()?.ContaGerencialId;
        var membroPadrao = categoriaParaMembro is null
            ? null
            : await db.ContasGerenciais.AsNoTracking().Where(c => c.Id == categoriaParaMembro).Select(c => c.MembroPadraoId).FirstOrDefaultAsync(cancellationToken);
        var pagador = await planejador.ResolverMembroAsync(plano, dados, "pagador", "Responsável", cancellationToken,
            new Padrao(membroPadrao, OrigemValor.Cadastro),
            new Padrao(sugestao.PagadorId, OrigemValor.Historico));
        if (divisao is not null && dados.Informado("pagador") && pagador is not null && !divisao.PessoaIds.Contains(pagador.Id))
            plano.Pendente("pagador", $"'{pagador.Nome}' foi informado como responsável, mas não está na divisão entre pagadores. Inclua-o na divisão ou remova 'pagador'.");

        var contaUnica = modoDivisao == ModoDivisaoConta.ContaUnica && divisao is not null;
        var principalId = contaUnica
            ? PlanejadorLancamento.DefinirParticipantesContaUnica(plano, divisao!, dados.Informado("pagador") ? pagador?.Id : null, "pagador")
            : divisao?.PessoaIds.FirstOrDefault() ?? pagador?.Id;

        var contaVinculadaOrigemId = await planejador.ResolverContaVinculadaOrigemAsync(plano, dados, origemReceber: true, cancellationToken);
        if (contaVinculadaOrigemId is not null && divisao is not null && !contaUnica)
            plano.Avisar("Com divisão entre pagadores, o vínculo com a conta de origem fica na conta do primeiro pagador, como na tela.");

        var recorrencia = RecorrenciaOperacao.Planejar(plano, dados, forma is { EhCartao: true } ? data : vencimento, parcelas);
        PlanejadorLancamento.ValidarRecorrenciaComDivisao(plano, dados, modoDivisao,
            recorrencia is not null || dados.Booleano("recorrente") == true, "criar_lancamento");
        // Mesma regra da tela/API: recorrência não nasce sem membro responsável.
        if ((recorrencia is not null || dados.Booleano("recorrente") == true) && pagador is null && divisao is null)
            plano.Pendente("pagador", "Recorrência precisa de um membro responsável (pagador): quem da família é o responsável por esta conta?");
        var codigoPagamento = CodigoPagamentoOperacao.Planejar(plano, dados);
        var codigosPorCompetencia = CodigoPagamentoOperacao.PlanejarCompetencias(plano, dados, recorrencia is not null);

        plano.AdicionarPendencias(dados.ErrosFormato);
        if (!plano.Pronto || recebedor is null || forma is null || valor is null || descricao is null || forcarProximaFatura is null
            || componentes.Liquido is null || (rateios is null && categoria is null)
            || (dados.Informado(PlanejadorLancamento.CampoDivisao) && (divisao is null || modoDivisao is null)))
            return plano;

        var emissao = data <= hoje ? data : hoje;
        if (emissao != data)
            plano.Avisar($"A data {Formato.Data(data)} é futura: o lançamento fica com emissão hoje ({Formato.Data(hoje)}) e vencimento em {(forma.EhCartao ? data : vencimento).ToString("dd/MM", System.Globalization.CultureInfo.InvariantCulture)}.");
        var request = new CriarContaPagarRequest(
            OrigemCompraPlanejadaId: null,
            NumeroDocumento: numeroDocumento,
            DataEmissao: emissao,
            PagadorId: principalId,
            RecebedorId: recebedor.Id ?? Guid.Empty,
            DataVencimento: forma.EhCartao ? data : vencimento,
            FormaPagamentoId: forma.Id,
            CartaoId: cartao?.Id,
            ContaBancariaId: contaBancariaId,
            DataLiquidacao: pago ? dataPagamento ?? emissao : null,
            ValorOriginal: valor.Value,
            ValorDesconto: componentes.Desconto,
            ValorJuros: componentes.Juros,
            ValorMulta: componentes.Multa,
            QuantidadeParcelas: parcelas,
            Descricao: descricao,
            Observacao: observacao,
            Rateios: rateios ?? [new RateioRequest(categoria!.Id, componentes.Liquido.Value)],
            Recorrencia: recorrencia,
            DataCompra: forma.EhCartao ? data : null,
            ForcarProximaFatura: forcarProximaFatura.Value,
            ContaVinculadaOrigemId: contaVinculadaOrigemId,
            PagadoresAdicionaisIds: divisao?.PessoaIds,
            ValoresPorPagador: divisao?.Valores,
            ModoDivisao: divisao is null ? null : modoDivisao,
            CodigoPagamento: codigoPagamento,
            CriarMesmoAssim: dados.Booleano(PlanejadorLancamento.CampoMesmoAssim) == true);

        // Mesmo aviso de duplicata da tela/API: aparece na prévia e só grava com criarMesmoAssim=true.
        var duplicadas = recebedor.Nova ? [] : await duplicidade.BuscarPagarAsync(request, cancellationToken);
        if (!PlanejadorLancamento.PlanejarDuplicidade(plano, duplicadas, request.CriarMesmoAssim))
            return plano;

        var promover = recorrencia is not null && (recebedor.Nova || recebedor.Avulsa);
        if (promover)
            plano.Avisar($"'{recebedor.Nome}' é pessoa avulsa e será promovida a cadastrada, porque recorrência precisa de cadastro fixo.");
        plano.Comando = new ComandoDespesa(request, recebedor.Nova ? recebedor.Nome : null, codigosPorCompetencia,
            recebedor.Avulsa ? recebedor.Id : null, promover ? recebedor.Nome : null);
        return plano;
    }

    public async Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken)
    {
        var comando = (ComandoDespesa)plano.Comando!;

        var conta = await atomico.ExecutarAsync(async () =>
        {
            var request = comando.Request;
            if (comando.NovoRecebedor is { } nome)
            {
                // Nunca cria cadastrada: reaproveita a de mesmo nome ou registra uma avulsa.
                var pessoa = await avulsas.ObterOuCriarAsync(nome, comoPagador: false, comoRecebedor: true,
                    TipoPessoa.Juridica, "Registrada pelo assistente financeiro", cancellationToken);
                planejador.Campos.Resolver.Invalidar(TipoReferencia.Pessoa);
                request = request with { RecebedorId = pessoa.Id };
            }
            else if (comando.AvulsaExistenteId is { } avulsaId)
            {
                await avulsas.GarantirPapelAsync(avulsaId, comoPagador: false, comoRecebedor: true, cancellationToken);
            }

            var criada = await criacao.CriarAsync(request, OrigemLancamento.AgenteIA, cancellationToken);
            if (comando.CodigosPorCompetencia is { Count: > 0 } codigos && criada.Recorrencia is { } regraCriada)
            {
                await recorrencias.DefinirCodigosPagamentoAsync(
                    regraCriada.Id, new DefinirCodigosPagamentoRecorrenciaRequest(codigos), cancellationToken);
            }
            return criada;
        }, cancellationToken);

        return new
        {
            id = conta.Id,
            descricao = conta.Descricao,
            recebedor = conta.RecebedorNome,
            recebedorCadastrado = comando.NovoRecebedor is not null,
            recebedorAvulsa = comando.NovoRecebedor is not null || comando.AvulsaExistenteId is not null,
            pessoaPromovida = comando.PessoaPromovida,
            aviso = comando.PessoaPromovida is { } promovida
                ? $"'{promovida}' era pessoa avulsa e foi promovida a cadastrada por causa da recorrência."
                : null,
            valorTotal = comando.Request.ValorOriginal,
            valorDesconto = conta.ValorDesconto,
            valorJuros = conta.ValorJuros,
            valorMulta = conta.ValorMulta,
            valorLiquido = conta.ValorLiquido,
            numeroDocumento = conta.NumeroDocumento,
            parcelas = conta.QuantidadeParcelas,
            valorParcela = conta.ValorLiquido,
            primeiroVencimento = conta.DataVencimento,
            status = conta.StatusNome,
            cartao = conta.CartaoNome,
            faturaCompetencia = conta.CompetenciaFaturaCartao,
            contaBancaria = conta.ContaBancariaNome,
            liquidada = conta.DataLiquidacao.HasValue,
            dataLiquidacao = conta.DataLiquidacao,
            rateios = conta.Rateios.Select(r => new { categoria = r.ContaGerencialDescricao, valor = r.Valor }),
            codigoPagamento = CodigoPagamentoOperacao.Descrever(conta.Pagamento),
            modoDivisao = comando.Request.ModoDivisao switch
            {
                ModoDivisaoConta.ContaUnica => PlanejadorLancamento.ModoUnica,
                ModoDivisaoConta.ContaPorPessoa => PlanejadorLancamento.ModoCada,
                _ => null
            },
            participantes = conta.Participantes.Count == 0 ? null
                : conta.Participantes.Select(p => new { pessoa = p.Nome, valor = p.Valor, percentual = p.Percentual }),
            divisaoEntrePagadores = conta.GrupoPagadores?.Contas.Select(c => new { id = c.Id, pagador = c.PessoaNome, valor = c.ValorLiquido }),
            contaVinculada = conta.ContaVinculada is null ? null : new { id = conta.ContaVinculada.Id, descricao = conta.ContaVinculada.Descricao },
            recorrencia = conta.Recorrencia is { } regra
                ? (object)new { id = regra.Id, diaVencimento = regra.DiaOrdemMensal, dataInicio = regra.DataInicio, dataFim = regra.DataFim, ativa = regra.Ativa }
                : null
        };
    }

    internal sealed record ComandoDespesa(
        CriarContaPagarRequest Request,
        string? NovoRecebedor,
        IReadOnlyList<CodigoPagamentoCompetenciaRequest>? CodigosPorCompetencia = null,
        Guid? AvulsaExistenteId = null,
        string? PessoaPromovida = null);
}
