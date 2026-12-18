using System.Globalization;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Registra uma receita (conta a receber): salário, reembolso de alguém,
/// venda, aluguel recebido... Usa o mesmo serviço da tela. Paridade com o
/// formulário da tela: desconto/juros/multa, rateio múltiplo por categoria,
/// divisão entre pagadores, número do documento, conta vinculada de origem
/// e baixa com data/forma próprias.
/// </summary>
public sealed class CriarReceitaOperacao(
    PlanejadorLancamento planejador,
    ISugestaoLancamentoService sugestoes,
    IContaReceberCriacaoService criacao,
    IAtomicOperation atomico,
    Cadastros.Pessoas.PessoaAvulsaAppService avulsas,
    Financeiro.Common.DuplicidadeContaService duplicidade) : IOperacaoAgente
{
    public string Nome => "criar_recebimento";

    public string Titulo => "Registrar receita";

    public string Descricao =>
        "Registra uma receita/entrada/conta a receber (salário, venda, reembolso, aluguel...), já recebida ou a receber, " +
        "com os mesmos campos da tela: desconto/juros/multa, rateio em várias categorias, divisão entre pagadores, número " +
        "do documento, conta vinculada de origem e baixa com data/forma próprias. Categoria, forma e conta são inferidas " +
        "do cadastro e do histórico do pagador quando não informadas.";

    public IReadOnlyList<CampoOperacao> Campos { get; } =
    [
        new("descricao", TipoCampo.Texto, "Do que se trata a receita (ex.: 'Salário', 'Venda bicicleta').", Obrigatorio: true),
        new("valor", TipoCampo.Numero, "Valor original total em reais (ex.: 3500.00). Com desconto/juros/multa, o líquido é calculado.", Obrigatorio: true),
        .. PlanejadorLancamento.CamposComponentes,
        new("pagador", TipoCampo.Referencia, "Quem pagou/vai pagar (empresa, cliente, pessoa). Se não existir, vira pessoa avulsa (reaproveitada pelo nome nas próximas vezes; confirme com cadastrarPagador=true quando houver nomes parecidos). Para dividir entre vários pagadores use 'divisaoEntrePagadores'."),
        new("pagadorNome", TipoCampo.Texto, "Alternativa a 'pagador': nome livre de quem pagou. Se não existir pessoa com esse nome (sem diferença de maiúsculas/acentos), vira pessoa avulsa."),
        new(PlanejadorLancamento.CampoDivisao, TipoCampo.Lista,
            "Divisão da receita entre pagadores: lista de {pagador, valor} somando o valor total, {pagador, percentual} somando 100%, ou só {pagador} para dividir igualmente. Com modoDivisao \"cada\" cria uma conta a receber por pagador; com \"unica\" uma conta a receber só (no pagador informado ou no primeiro) com a cota de cada pagador.",
            Itens: PlanejadorLancamento.ItensDivisao("Quem paga")),
        PlanejadorLancamento.CampoModo("pagador", "criar_recebimento"),
        new("recebedor", TipoCampo.Referencia, "Membro da família que recebe o dinheiro."),
        new("categoria", TipoCampo.Referencia, "Categoria de receita (conta gerencial) única. Padrão: categoria do pagador ou do histórico. Para várias categorias use 'rateios'."),
        new(PlanejadorLancamento.CampoRateios, TipoCampo.Lista,
            "Rateio do valor líquido em várias categorias: lista de {categoria, valor} somando o líquido, ou {categoria, percentual} somando 100%.",
            Itens: PlanejadorLancamento.ItensRateio("receita")),
        new("formaPagamento", TipoCampo.Referencia, "Forma de recebimento do título (Pix, transferência, dinheiro...)."),
        new("contaBancaria", TipoCampo.Referencia, "Conta bancária onde o dinheiro entrou/entrará (necessária se já foi recebido)."),
        new("data", TipoCampo.Data, "Data de emissão/competência (padrão: hoje)."),
        new("vencimento", TipoCampo.Data, "Data prevista de recebimento (padrão: a data)."),
        new("parcelas", TipoCampo.Inteiro, "Quantidade de parcelas (padrão: 1)."),
        new("recebido", TipoCampo.Booleano, "true se o dinheiro já entrou."),
        new("dataRecebimento", TipoCampo.Data, "Data em que o dinheiro entrou/baixou, se diferente da emissão/vencimento (implica recebido=true)."),
        new("formaRecebimentoBaixa", TipoCampo.Referencia, "Forma usada na baixa/recebimento, se diferente da forma do título. Como na tela, o lançamento guarda uma forma só: a da baixa."),
        new("contaVinculadaOrigemId", TipoCampo.Texto, "ID da conta a pagar de origem à qual esta receita fica vinculada (conta vinculada/reembolso). Use buscar_contas_a_pagar para localizar."),
        new("observacao", TipoCampo.Texto, "Observação livre."),
        PlanejadorLancamento.CampoCriarMesmoAssim,
        new(PlanejadorLancamento.CampoCadastrar("pagador"), TipoCampo.Booleano, "true para registrar o pagador informado como nova pessoa avulsa mesmo havendo nomes parecidos."),
        .. RecorrenciaOperacao.Campos
    ];

    public async Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken)
    {
        var plano = new PlanoOperacao();
        var hoje = dados.Hoje;

        var descricao = dados.Texto("descricao");
        if (descricao is null)
            plano.Pendente("descricao", "Do que se trata essa receita?");
        else if (descricao.Length > CriarDespesaOperacao.TamanhoMaximoDescricao)
            plano.Pendente("descricao", Financeiro.Common.RegrasLancamentoConta.MensagemDescricao);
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

        // Baixa com data própria: "recebi ontem" sem data de emissão usa o dia do recebimento.
        var dataRecebimento = dados.Data("dataRecebimento");
        if (dataRecebimento is { } recebimento && recebimento > hoje)
            plano.Pendente("dataRecebimento", Financeiro.Common.RegrasLancamentoConta.MensagemRecebimentoFuturo);

        var data = dados.Data("data") ?? dataRecebimento ?? hoje;
        plano.Definir("data", "Data", Formato.Data(data), data, dados.Informado("data") ? OrigemValor.Informado : OrigemValor.Padrao);
        if (dataRecebimento is { } baixa && baixa < data)
            plano.Pendente("dataRecebimento", $"A data do recebimento ({Formato.Data(baixa)}) é anterior à data de emissão ({Formato.Data(data)}). Qual é a data correta?");

        var vencimento = dados.Data("vencimento") ?? data;
        if (dados.Informado("vencimento"))
            plano.Definir("vencimento", "Vencimento", Formato.Data(vencimento), vencimento, OrigemValor.Informado);

        var parcelas = dados.Inteiro("parcelas") ?? 1;
        if (parcelas is < 1 or > CriarDespesaOperacao.MaximoParcelas)
            plano.Pendente("parcelas", Financeiro.Common.RegrasLancamentoConta.MensagemParcelas);
        else if (parcelas > 1 || dados.Informado("parcelas"))
            plano.Definir("parcelas", "Parcelas", parcelas.ToString(CultureInfo.InvariantCulture), parcelas, OrigemValor.Informado);

        var observacao = dados.Texto("observacao");
        if (observacao is { Length: > CriarDespesaOperacao.TamanhoMaximoObservacao })
            plano.Pendente("observacao", Financeiro.Common.RegrasLancamentoConta.MensagemObservacao);
        else if (observacao is not null)
            plano.Definir("observacao", "Observação", observacao, observacao, OrigemValor.Informado);

        var sugestaoPorDescricao = await sugestoes.SugerirReceitaAsync(null, descricao, cancellationToken);

        // Com divisão, o pagador singular é dispensável: a base é o primeiro da divisão.
        // Conta única: uma conta só no pagador principal, com a cota de cada pagador da divisão.
        var modoDivisao = PlanejadorLancamento.PlanejarModoDivisao(plano, dados);
        var contaUnica = modoDivisao == ModoDivisaoConta.ContaUnica;
        var divisao = await planejador.ResolverDivisaoAsync(plano, dados, valor is > 0 ? valor : null,
            p => p.EhPagador ? null : $"'{p.Nome}' não está marcado como pagador no cadastro.",
            cancellationToken);

        Contraparte? pagador;
        if (dados.Informado(PlanejadorLancamento.CampoDivisao) && !dados.Informado("pagador"))
        {
            var primeiro = divisao is null ? null : await planejador.ObterPessoaAsync(divisao.PessoaIds[0], cancellationToken);
            pagador = primeiro is null ? null
                : new Contraparte(primeiro.Id, primeiro.Nome, primeiro.ContaGerencialDespesaId, primeiro.ContaGerencialReceitaId);
        }
        else
        {
            pagador = await planejador.ResolverContraparteAsync(
                plano, dados, "pagador", "Pagador", "pagador",
                _ => null,
                sugestaoPorDescricao.Ocorrencias > 0 ? sugestaoPorDescricao.PagadorId : null,
                "Quem pagou (empresa/cliente/pessoa)? Se não estiver cadastrado, informe o nome que ele será cadastrado.",
                descricao, cancellationToken);
        }

        var sugestao = pagador?.Id is { } pagadorId
            ? await sugestoes.SugerirReceitaAsync(pagadorId, descricao, cancellationToken)
            : sugestaoPorDescricao;

        if (divisao is not null && pagador is not null)
        {
            if (pagador.Nova)
                plano.Pendente("pagador", $"'{pagador.Nome}' ainda não é cadastrado e não pode entrar na divisão entre pagadores. Cadastre-o antes ou use só pagadores já cadastrados na divisão.");
            else if (dados.Informado("pagador") && !divisao.PessoaIds.Contains(pagador.Id!.Value))
                plano.Pendente("pagador", $"'{pagador.Nome}' foi informado como pagador, mas não está na divisão entre pagadores. Inclua-o na divisão ou remova 'pagador'.");
        }

        // Rateio múltiplo dispensa a categoria única; se as duas vierem, precisam concordar.
        var rateios = await planejador.ResolverRateiosAsync(plano, dados, TipoReferencia.CategoriaReceita, componentes.Liquido, cancellationToken);
        ItemReferencia? categoria = null;
        if (rateios is null && !dados.Informado(PlanejadorLancamento.CampoRateios))
        {
            categoria = await planejador.Campos.ResolverAsync(plano, dados, "categoria", "Categoria", TipoReferencia.CategoriaReceita,
                "Em qual categoria de receita?", cancellationToken,
                new Padrao(pagador?.ContaGerencialReceitaId, OrigemValor.Cadastro),
                new Padrao(sugestao.ContaGerencialId, OrigemValor.Historico));
        }
        else if (dados.Informado("categoria"))
        {
            categoria = await planejador.Campos.ResolverInformadoAsync(plano, "categoria", TipoReferencia.CategoriaReceita,
                dados.Texto("categoria")!, cancellationToken);
            if (categoria is not null && rateios is not null && rateios.All(r => r.ContaGerencialId != categoria.Id))
                plano.Pendente("categoria", $"A categoria '{categoria.Nome}' não está no rateio informado. Ajuste a categoria ou o rateio.");
            else if (categoria is not null)
                plano.Definir("categoria", "Categoria", categoria.Nome, categoria.Id, OrigemValor.Informado);
        }

        // Forma da baixa: como na tela há uma forma só; se vier separada, ela é a forma do lançamento.
        var formaBaixa = await planejador.ResolverFormaBaixaAsync(plano, dados, "formaRecebimentoBaixa", "Forma da baixa", cancellationToken);
        var forma = dados.Informado("formaRecebimentoBaixa") && !dados.Informado("formaPagamento")
            ? formaBaixa
            : await planejador.ResolverFormaPagamentoAsync(plano, dados, cartaoInformado: false, sugestao.FormaPagamentoId, cancellationToken);
        if (formaBaixa is not null)
        {
            if (dados.Informado("formaPagamento") && forma is not null && forma.Id != formaBaixa.Id)
            {
                plano.Pendente("formaRecebimentoBaixa",
                    $"Foram informadas duas formas ('{forma.Nome}' no título e '{formaBaixa.Nome}' na baixa), mas o lançamento guarda uma forma só, como na tela. Qual fica?");
                forma = null;
            }
            else if (!dados.Informado("formaPagamento"))
            {
                forma = formaBaixa;
                plano.Definir("formaPagamento", "Forma de pagamento", forma.Nome, forma.Id, OrigemValor.Informado);
            }
        }
        if (forma is { EhCartao: true })
            plano.Pendente("formaPagamento", $"'{forma.Nome}' é uma forma de cartão de crédito. Qual foi a forma de recebimento (Pix, transferência, dinheiro...)?");

        var recebido = dados.Booleano("recebido") ?? dataRecebimento is not null;
        if (recebido)
        {
            plano.Definir("recebido", "Já recebido", Formato.SimNao(true), true, OrigemValor.Informado);
            if (dataRecebimento is { } dataBaixa)
                plano.Definir("dataRecebimento", "Data do recebimento", Formato.Data(dataBaixa), dataBaixa, OrigemValor.Informado);
            if (parcelas > 1)
                plano.Avisar("Com baixa na criação, todas as parcelas são baixadas (cada uma no seu mês), como no formulário da tela.");
        }
        else if (forma is { BaixarAutomaticamente: true, EhCartao: false })
        {
            plano.Definir("recebido", "Já recebido", "Sim (baixa automática da forma)", true, OrigemValor.Cadastro);
            plano.Avisar($"ATENÇÃO: a forma '{forma.Nome}' está configurada com baixa automática, então o lançamento será criado como RECEBIDO (baixa na data de emissão, entrando na conta bancária). Se ainda não foi recebido, use outra forma ou desative a baixa automática da forma antes de confirmar.");
        }

        var precisaConta = recebido || forma is { BaixarAutomaticamente: true };
        var contaBancariaId = await planejador.ResolverContaBancariaAsync(plano, dados, precisaConta,
            "Em qual conta bancária o dinheiro entrou?", cancellationToken,
            new Padrao(sugestao.ContaBancariaId, OrigemValor.Historico),
            new Padrao(precisaConta ? await sugestoes.ContaBancariaMaisUsadaAsync(cancellationToken) : null, OrigemValor.Historico));

        var recebedor = await planejador.ResolverMembroAsync(plano, dados, "recebedor", "Recebido por", cancellationToken,
            new Padrao(sugestao.RecebedorId, OrigemValor.Historico));

        Guid? principalId = contaUnica && divisao is not null
            ? PlanejadorLancamento.DefinirParticipantesContaUnica(
                plano, divisao, dados.Informado("pagador") ? pagador?.Id : null, "pagador")
            : null;

        var contaVinculadaOrigemId = await planejador.ResolverContaVinculadaOrigemAsync(plano, dados, origemReceber: false, cancellationToken);
        if (contaVinculadaOrigemId is not null && divisao is not null && !contaUnica)
            plano.Avisar("Com divisão entre pagadores, o vínculo com a conta de origem fica na conta do primeiro pagador, como na tela.");
        var recorrencia = RecorrenciaOperacao.Planejar(plano, dados, vencimento, parcelas);
        PlanejadorLancamento.ValidarRecorrenciaComDivisao(plano, dados, modoDivisao,
            recorrencia is not null || dados.Booleano("recorrente") == true, "criar_recebimento");
        // Mesma regra da tela/API: recorrência não nasce sem membro responsável.
        if ((recorrencia is not null || dados.Booleano("recorrente") == true) && recebedor is null)
            plano.Pendente("recebedor", "Recorrência precisa de um membro responsável (recebedor): quem da família recebe este valor?");

        plano.AdicionarPendencias(dados.ErrosFormato);
        if (!plano.Pronto || pagador is null || forma is null || valor is null || descricao is null
            || componentes.Liquido is null || (rateios is null && categoria is null)
            || (dados.Informado(PlanejadorLancamento.CampoDivisao) && (divisao is null || modoDivisao is null)))
            return plano;

        var emissao = data <= hoje ? data : hoje;
        var request = new CriarContaReceberRequest(
            NumeroDocumento: numeroDocumento,
            DataEmissao: emissao,
            RecebedorId: recebedor?.Id,
            PagadorId: principalId ?? divisao?.PessoaIds.FirstOrDefault() ?? pagador.Id ?? Guid.Empty,
            DataVencimento: vencimento,
            FormaPagamentoId: forma.Id,
            CartaoId: null,
            ContaBancariaId: contaBancariaId,
            DataLiquidacao: recebido ? dataRecebimento ?? emissao : null,
            ValorOriginal: valor.Value,
            ValorDesconto: componentes.Desconto,
            ValorJuros: componentes.Juros,
            ValorMulta: componentes.Multa,
            QuantidadeParcelas: parcelas,
            Descricao: descricao,
            Observacao: observacao,
            Rateios: rateios ?? [new RateioRequest(categoria!.Id, componentes.Liquido.Value)],
            Recorrencia: recorrencia,
            ContaVinculadaOrigemId: contaVinculadaOrigemId,
            PagadoresAdicionaisIds: divisao?.PessoaIds,
            ValoresPorPagador: divisao?.Valores,
            ModoDivisao: divisao is null ? null : modoDivisao,
            CriarMesmoAssim: dados.Booleano(PlanejadorLancamento.CampoMesmoAssim) == true);

        // Mesmo aviso de duplicata da tela/API: aparece na prévia e só grava com criarMesmoAssim=true.
        var duplicadas = pagador.Nova ? [] : await duplicidade.BuscarReceberAsync(request.Descricao, request.DataVencimento, request.PagadorId,
            CalculoFinanceiro.ValorLiquido(request.ValorOriginal, request.ValorDesconto, request.ValorJuros, request.ValorMulta),
            cancellationToken);
        if (!PlanejadorLancamento.PlanejarDuplicidade(plano, duplicadas, request.CriarMesmoAssim))
            return plano;

        var promover = recorrencia is not null && (pagador.Nova || pagador.Avulsa);
        if (promover)
            plano.Avisar($"'{pagador.Nome}' é pessoa avulsa e será promovida a cadastrada, porque recorrência precisa de cadastro fixo.");
        plano.Comando = new ComandoReceita(request, pagador.Nova ? pagador.Nome : null,
            pagador.Avulsa ? pagador.Id : null, promover ? pagador.Nome : null);
        return plano;
    }

    public async Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken)
    {
        var comando = (ComandoReceita)plano.Comando!;

        var conta = await atomico.ExecutarAsync(async () =>
        {
            var request = comando.Request;
            if (comando.NovoPagador is { } nome)
            {
                // Nunca cria cadastrada: reaproveita a de mesmo nome ou registra uma avulsa.
                var pessoa = await avulsas.ObterOuCriarAsync(nome, comoPagador: true, comoRecebedor: false,
                    TipoPessoa.Fisica, "Registrada pelo assistente financeiro", cancellationToken);
                planejador.Campos.Resolver.Invalidar(TipoReferencia.Pessoa);
                request = request with { PagadorId = pessoa.Id };
            }
            else if (comando.AvulsaExistenteId is { } avulsaId)
            {
                await avulsas.GarantirPapelAsync(avulsaId, comoPagador: true, comoRecebedor: false, cancellationToken);
            }

            return await criacao.CriarAsync(request, OrigemLancamento.AgenteIA, cancellationToken);
        }, cancellationToken);

        return new
        {
            id = conta.Id,
            descricao = conta.Descricao,
            pagador = conta.PagadorNome,
            pagadorCadastrado = comando.NovoPagador is not null,
            pagadorAvulsa = comando.NovoPagador is not null || comando.AvulsaExistenteId is not null,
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
            contaBancaria = conta.ContaBancariaNome,
            liquidada = conta.DataLiquidacao.HasValue,
            dataLiquidacao = conta.DataLiquidacao,
            rateios = conta.Rateios.Select(r => new { categoria = r.ContaGerencialDescricao, valor = r.Valor }),
            modoDivisao = comando.Request.ModoDivisao switch
            {
                ModoDivisaoConta.ContaUnica => PlanejadorLancamento.ModoUnica,
                ModoDivisaoConta.ContaPorPessoa => PlanejadorLancamento.ModoCada,
                _ => null
            },
            participantes = conta.Participantes.Count == 0 ? null
                : conta.Participantes.Select(p => new { pessoa = p.Nome, valor = p.Valor, percentual = p.Percentual }),
            divisaoEntrePagadores = conta.GrupoRecebedores?.Contas.Select(c => new { id = c.Id, pagador = c.PessoaNome, valor = c.ValorLiquido }),
            contaVinculada = conta.ContaVinculada is null ? null : new { id = conta.ContaVinculada.Id, descricao = conta.ContaVinculada.Descricao },
            recorrencia = conta.Recorrencia is { } regra
                ? (object)new { id = regra.Id, diaVencimento = regra.DiaOrdemMensal, dataInicio = regra.DataInicio, dataFim = regra.DataFim, ativa = regra.Ativa }
                : null
        };
    }

    internal sealed record ComandoReceita(
        CriarContaReceberRequest Request,
        string? NovoPagador,
        Guid? AvulsaExistenteId = null,
        string? PessoaPromovida = null);
}
