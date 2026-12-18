using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Dá baixa (pagamento/recebimento) em um lançamento existente, localizado
/// por ID ou pela descrição ("paguei a conta de luz"). Gera a movimentação
/// bancária pelo mesmo serviço da tela, inclusive pagamento parcial, forma da
/// baixa, cancelar o restante, meios de pagamento divididos e atualizar o
/// valor da conta/recorrência — as mesmas opções do modal de liquidação.
/// </summary>
public sealed partial class LiquidarLancamentoOperacao(
    ResolucaoCampos campos,
    ISugestaoLancamentoService sugestoes,
    IAppDbContext db,
    IContaPagarLiquidacaoService liquidacaoPagar,
    IContaReceberLiquidacaoService liquidacaoReceber) : IOperacaoAgente
{
    internal const string TipoPagar = "pagar";
    internal const string TipoReceber = "receber";
    /// <summary>Candidatos por fase da busca por descrição (PERF-07).</summary>
    private const int MaximoCandidatos = 300;

    /// <summary>
    /// Janela da primeira fase: vencidos e a vencer até este número de dias. Recorrências futuras (anos de
    /// parcelas/assinaturas) só são lidas se nada na janela corresponder ao termo.
    /// </summary>
    private const int DiasJanelaVencimento = 60;
    private const double ScoreMinimo = 0.8;
    private const double MargemEmpate = 0.05;

    public string Nome => "liquidar_lancamento";

    public string Titulo => "Registrar pagamento/recebimento";

    public string Descricao =>
        "Dá baixa em uma conta a pagar ou a receber já lançada (\"paguei a conta de luz\", \"recebi o aluguel\"), " +
        "com as mesmas opções do modal da tela. Localiza o lançamento pela descrição ou ID; valor padrão = saldo em aberto " +
        "(menor = pagamento parcial, ou cancelarRestante=true para cancelar o resto; maior = juros/multa e o valor da conta é atualizado). " +
        "Aceita forma de pagamento da baixa, meios de pagamento divididos entre contas (meiosPagamento) e atualizarRecorrencia=true " +
        "para levar o novo valor à regra e às ocorrências futuras. Compras no cartão não são liquidadas aqui: elas são quitadas pelo pagamento da fatura.";

    public IReadOnlyList<CampoOperacao> Campos { get; } =
    [
        new("lancamento", TipoCampo.Referencia, "ID ou descrição do lançamento em aberto (ex.: 'conta de luz').", Obrigatorio: true),
        new("tipo", TipoCampo.Texto, "Restringe a busca: 'pagar' (despesa) ou 'receber' (receita).", Valores: [TipoPagar, TipoReceber]),
        new("contaBancaria", TipoCampo.Referencia, "Conta bancária do pagamento/recebimento. Padrão: conta do lançamento ou a mais usada. Com meiosPagamento, padrão é a conta do primeiro meio."),
        new("valor", TipoCampo.Numero, "Valor pago/recebido. Padrão: saldo em aberto. Menor que o saldo = parcial; maior = juros/multa."),
        new("data", TipoCampo.Data, "Data do pagamento/recebimento (padrão: hoje; não pode ser futura, como na tela)."),
        new("formaPagamento", TipoCampo.Referencia, "Forma de pagamento da baixa (Pix, débito, dinheiro...). Padrão: a forma do lançamento."),
        new("atualizarValorConta", TipoCampo.Booleano,
            "true para o valor da conta passar a ser o valor baixado (ex.: desconto negociado na baixa). Sem baixas parciais anteriores. Padrão: não (mas valor maior que o saldo sempre atualiza, juros/multa)."),
        new("cancelarRestante", TipoCampo.Booleano,
            "Baixa parcial: true para cancelar o restante em aberto (a conta fica liquidada pelo total já baixado). Padrão: não (restante continua em aberto)."),
        new("atualizarRecorrencia", TipoCampo.Booleano,
            "Lançamento recorrente: true para levar o novo valor ao modelo da recorrência e às ocorrências futuras em aberto. Padrão: não."),
        new("meiosPagamento", TipoCampo.Lista,
            "Baixa dividida em mais de um meio/conta: cada item gera uma movimentação própria e a soma deve fechar exatamente o valor baixado.",
            Itens:
            [
                new("contaBancaria", TipoCampo.Referencia, "Conta bancária movimentada por este meio.", Obrigatorio: true),
                new("valor", TipoCampo.Numero, "Valor pago/recebido por este meio (maior que zero).", Obrigatorio: true),
                new("formaPagamento", TipoCampo.Referencia, "Forma de pagamento deste meio (opcional).")
            ])
    ];

    public async Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken)
    {
        var plano = new PlanoOperacao();

        var tipo = NormalizarTipo(dados.Texto("tipo"));
        if (dados.Informado("tipo") && tipo is null)
            plano.Pendente("tipo", "Tipo deve ser 'pagar' ou 'receber'.",
                [new OpcaoSugerida(TipoPagar, "Conta a pagar"), new OpcaoSugerida(TipoReceber, "Conta a receber")]);

        var lancamento = await LocalizarAsync(plano, dados, tipo, cancellationToken);
        var data = dados.Data("data") ?? dados.Hoje;
        if (data > dados.Hoje)
            plano.Pendente("data", lancamento is null
                ? "A data do pagamento/recebimento não pode ser futura."
                : Financeiro.Common.RegrasLancamentoConta.MensagemDataFutura(receber: lancamento.Tipo != TipoPagar));

        if (lancamento is not null)
        {
            plano.Definir("lancamento", lancamento.Tipo == TipoPagar ? "Conta a pagar" : "Conta a receber",
                $"{lancamento.Descricao} — {lancamento.Contraparte} — venc. {Formato.Data(lancamento.DataVencimento)}",
                lancamento.Id, dados.Informado("lancamento") ? OrigemValor.Informado : OrigemValor.Padrao);

            var saldoAberto = lancamento.ValorLiquido - lancamento.ValorLiquidado;
            var atualizarValorConta = dados.Booleano("atualizarValorConta") == true;
            var cancelarRestante = dados.Booleano("cancelarRestante") == true;
            var atualizarRecorrencia = dados.Booleano("atualizarRecorrencia") == true;

            var valor = dados.Decimal("valor");
            decimal? valorEfetivo = null;
            if (valor is null)
            {
                if (!dados.Informado("valor"))
                {
                    valorEfetivo = saldoAberto;
                    plano.Definir("valor", "Valor", Formato.Moeda(saldoAberto), saldoAberto, OrigemValor.Padrao);
                }
            }
            else if (valor <= 0)
                plano.Pendente("valor", "O valor deve ser maior que zero.");
            else
            {
                valorEfetivo = valor.Value;
                plano.Definir("valor", "Valor", Formato.Moeda(valor.Value), valor.Value, OrigemValor.Informado);
                if (valor < saldoAberto && !cancelarRestante && !atualizarValorConta)
                    plano.Avisar($"Pagamento parcial: restará {Formato.Moeda(saldoAberto - valor.Value)} em aberto.");
                else if (valor > saldoAberto)
                {
                    if (lancamento.ValorLiquidado > 0)
                        plano.Pendente("valor", $"O saldo em aberto é {Formato.Moeda(saldoAberto)} e já há baixas parciais; não é possível pagar a mais. Informe até {Formato.Moeda(saldoAberto)}.");
                    else
                        plano.Avisar($"O valor da conta será atualizado de {Formato.Moeda(lancamento.ValorLiquido)} para {Formato.Moeda(valor.Value)} (juros/multa).");
                }
            }

            if (atualizarValorConta)
            {
                plano.Definir("atualizarValorConta", "Atualizar o valor da conta", "sim", true, OrigemValor.Informado);
                if (lancamento.ValorLiquidado > 0)
                    plano.Pendente("atualizarValorConta",
                        "Conta com baixas parciais já registradas não pode ter o valor atualizado (regra da tela).");
                else if (valorEfetivo is { } valorAtualizacao && valorAtualizacao < saldoAberto && !cancelarRestante)
                    plano.Avisar($"O valor da conta passa a ser {Formato.Moeda(valorAtualizacao)} e ela fica liquidada (sem restante em aberto).");
            }

            if (cancelarRestante)
            {
                plano.Definir("cancelarRestante", "Cancelar o restante em aberto", "sim", true, OrigemValor.Informado);
                if (valorEfetivo is { } valorParcial && lancamento.ValorLiquidado + valorParcial >= lancamento.ValorLiquido)
                    plano.Pendente("cancelarRestante",
                        "Não há restante para cancelar: o valor baixado já quita a conta. Informe um valor menor que o saldo ou tire o cancelarRestante.");
                else if (valorEfetivo is { } valorBaixa)
                    plano.Avisar($"O restante de {Formato.Moeda(saldoAberto - valorBaixa)} será cancelado e a conta fica liquidada pelo total baixado.");
            }

            if (atualizarRecorrencia)
            {
                plano.Definir("atualizarRecorrencia", "Atualizar a recorrência", "sim", true, OrigemValor.Informado);
                if (!lancamento.EhRecorrente)
                    plano.Avisar("Este lançamento não é recorrente; atualizarRecorrencia não terá efeito.");
                else
                    plano.Avisar("O novo valor vai para o modelo da recorrência e para as ocorrências futuras em aberto.");
            }

            plano.Definir("data", "Data", Formato.Data(data), data, dados.Informado("data") ? OrigemValor.Informado : OrigemValor.Padrao);

            // Forma da baixa: informada ou a forma atual do lançamento (padrão do modal).
            Guid? formaPagamentoId = lancamento.FormaPagamentoId;
            if (dados.Texto("formaPagamento") is { } termoForma)
            {
                var forma = await campos.ResolverInformadoAsync(plano, "formaPagamento", TipoReferencia.FormaPagamento, termoForma, cancellationToken);
                if (forma is not null)
                {
                    formaPagamentoId = forma.Id;
                    plano.Definir("formaPagamento", "Forma de pagamento da baixa", forma.Nome, forma.Id, OrigemValor.Informado);
                }
            }
            else if (lancamento.FormaPagamentoNome is { } nomeFormaAtual)
            {
                plano.Definir("formaPagamento", "Forma de pagamento da baixa", nomeFormaAtual,
                    lancamento.FormaPagamentoId, OrigemValor.Cadastro);
            }

            var meios = await MeiosInformadosAsync(plano, dados, valorEfetivo, cancellationToken);

            Guid? contaBancariaId;
            if (dados.Informado("contaBancaria") || meios is null)
            {
                var conta = await campos.ResolverAsync(plano, dados, "contaBancaria", "Conta bancária", TipoReferencia.ContaBancaria,
                    lancamento.Tipo == TipoPagar ? "De qual conta bancária saiu o pagamento?" : "Em qual conta bancária o dinheiro entrou?",
                    cancellationToken,
                    new Padrao(lancamento.ContaBancariaId, OrigemValor.Cadastro),
                    new Padrao(await sugestoes.ContaBancariaMaisUsadaAsync(cancellationToken), OrigemValor.Historico));
                contaBancariaId = conta?.Id;
            }
            else
            {
                // Com meios divididos, a conta principal da baixa é a do primeiro meio.
                contaBancariaId = meios[0].ContaBancariaId;
                plano.Definir("contaBancaria", "Conta bancária", meios[0].ContaBancariaNome, contaBancariaId, OrigemValor.Padrao);
            }

            plano.Comando = new Baixa(lancamento, valorEfetivo ?? saldoAberto, data, contaBancariaId,
                formaPagamentoId, atualizarValorConta, atualizarRecorrencia, cancelarRestante,
                meios?.Select(m => new MeioPagamentoLiquidacaoRequest(m.ContaBancariaId, m.Valor, m.FormaPagamentoId)).ToList());
        }

        plano.AdicionarPendencias(dados.ErrosFormato);
        return plano;
    }

    private async Task<List<MeioInformado>?> MeiosInformadosAsync(
        PlanoOperacao plano, DadosOperacao dados, decimal? valorEfetivo, CancellationToken cancellationToken)
    {
        if (!dados.Informado("meiosPagamento"))
            return null;

        var itens = dados.Itens("meiosPagamento");
        plano.AdicionarPendencias(dados.ErrosFormato);
        if (itens.Count == 0)
        {
            if (!plano.PossuiPendencia("meiosPagamento"))
                plano.Pendente("meiosPagamento", "Informe ao menos um meio de pagamento (conta bancária e valor).");
            return null;
        }

        var meios = new List<MeioInformado>();
        foreach (var item in itens)
        {
            var termoConta = item.Texto("contaBancaria");
            var valorMeio = item.Decimal("valor");
            var termoForma = item.Texto("formaPagamento");
            plano.AdicionarPendencias(item.ErrosFormato.Select(e => new PendenciaCampo("meiosPagamento", e.Mensagem)));

            if (termoConta is null)
            {
                plano.Pendente("meiosPagamento", "Cada meio de pagamento precisa da conta bancária.");
                continue;
            }
            if (valorMeio is null or <= 0)
            {
                plano.Pendente("meiosPagamento", "Cada meio de pagamento precisa de um valor maior que zero.");
                continue;
            }

            var conta = await campos.ResolverInformadoAsync(plano, "meiosPagamento", TipoReferencia.ContaBancaria, termoConta, cancellationToken);
            if (conta is null)
                continue;

            Guid? formaId = null;
            string? formaNome = null;
            if (termoForma is not null)
            {
                var forma = await campos.ResolverInformadoAsync(plano, "meiosPagamento", TipoReferencia.FormaPagamento, termoForma, cancellationToken);
                if (forma is null)
                    continue;
                formaId = forma.Id;
                formaNome = forma.Nome;
            }

            meios.Add(new MeioInformado(conta.Id, conta.Nome, valorMeio.Value, formaId, formaNome));
        }

        if (meios.Count != itens.Count)
            return null;

        if (valorEfetivo is { } valorBaixa && meios.Sum(m => m.Valor) != valorBaixa)
        {
            plano.Pendente("meiosPagamento",
                $"A soma dos meios de pagamento ({Formato.Moeda(meios.Sum(m => m.Valor))}) deve ser igual ao valor baixado ({Formato.Moeda(valorBaixa)}).");
            return null;
        }

        plano.Definir("meiosPagamento", "Meios de pagamento",
            string.Join("; ", meios.Select(m =>
                $"{m.ContaBancariaNome}{(m.FormaPagamentoNome is null ? string.Empty : $" ({m.FormaPagamentoNome})")}: {Formato.Moeda(m.Valor)}")),
            string.Join(",", meios.Select(m =>
                $"{m.ContaBancariaId}:{m.Valor.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}:{m.FormaPagamentoId}")),
            OrigemValor.Informado);
        return meios;
    }

    public async Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken)
    {
        var baixa = (Baixa)plano.Comando!;
        var lancamento = baixa.Lancamento;
        var contaBancariaId = baixa.ContaBancariaId
            ?? throw new InvalidOperationException("Conta bancária não resolvida.");

        if (lancamento.Tipo == TipoPagar)
        {
            var conta = await liquidacaoPagar.LiquidarAsync(lancamento.Id,
                new LiquidarContaPagarRequest(baixa.Valor, baixa.Data, contaBancariaId, baixa.FormaPagamentoId,
                    baixa.AtualizarValorConta, baixa.AtualizarRecorrencia, baixa.CancelarRestante, baixa.MeiosPagamento),
                cancellationToken)
                ?? throw new InvalidOperationException("Conta a pagar não encontrada.");
            return Resultado(conta.Id, conta.Descricao, conta.StatusNome, conta.ValorLiquido, conta.ValorPago, conta.ContaBancariaNome, baixa);
        }

        var receber = await liquidacaoReceber.LiquidarAsync(lancamento.Id,
            new LiquidarContaReceberRequest(baixa.Valor, baixa.Data, contaBancariaId, baixa.FormaPagamentoId,
                baixa.AtualizarValorConta, baixa.AtualizarRecorrencia, baixa.CancelarRestante, baixa.MeiosPagamento),
            cancellationToken)
            ?? throw new InvalidOperationException("Conta a receber não encontrada.");
        return Resultado(receber.Id, receber.Descricao, receber.StatusNome, receber.ValorLiquido, receber.ValorPago, receber.ContaBancariaNome, baixa);
    }

    private static object Resultado(Guid id, string descricao, string status, decimal valorConta, decimal? valorPago, string? conta, Baixa baixa) => new
    {
        id,
        descricao,
        status,
        valorBaixado = baixa.Valor,
        dataBaixa = baixa.Data,
        valorConta,
        totalBaixado = valorPago,
        contaBancaria = conta,
        meiosPagamento = baixa.MeiosPagamento?.Select(m => new { contaBancariaId = m.ContaBancariaId, valor = m.Valor, formaPagamentoId = m.FormaPagamentoId })
    };

    private sealed record MeioInformado(Guid ContaBancariaId, string ContaBancariaNome, decimal Valor, Guid? FormaPagamentoId, string? FormaPagamentoNome);

    private sealed record Baixa(
        LancamentoAberto Lancamento,
        decimal Valor,
        DateOnly Data,
        Guid? ContaBancariaId,
        Guid? FormaPagamentoId,
        bool AtualizarValorConta,
        bool AtualizarRecorrencia,
        bool CancelarRestante,
        IReadOnlyList<MeioPagamentoLiquidacaoRequest>? MeiosPagamento);

    private async Task<LancamentoAberto?> LocalizarAsync(PlanoOperacao plano, DadosOperacao dados, string? tipo, CancellationToken cancellationToken)
    {
        var termo = dados.Texto("lancamento");
        if (termo is null)
        {
            plano.Pendente("lancamento", "Qual lançamento foi pago/recebido? Informe a descrição (ex.: 'conta de luz') ou o ID.");
            return null;
        }

        if (Guid.TryParse(termo, out var id))
        {
            var porId = (await CarregarAsync(tipo, new FiltroCandidatos(id, null, null), cancellationToken)).FirstOrDefault();
            if (porId is null)
            {
                plano.Pendente("lancamento", $"Não encontrei lançamento com ID {id}.");
                return null;
            }

            return Validar(plano, porId);
        }

        // Primeira fase só na janela de vencimento; a segunda (depois dela) só se a primeira não achar nada.
        var limiteJanela = dados.Hoje.AddDays(DiasJanelaVencimento);
        var abertos = Pontuar(await CarregarAsync(tipo, new FiltroCandidatos(null, null, limiteJanela), cancellationToken), termo);
        if (abertos.Count == 0)
            abertos = Pontuar(await CarregarAsync(tipo, new FiltroCandidatos(null, limiteJanela, null), cancellationToken), termo);

        if (abertos.Count == 0)
        {
            plano.Pendente("lancamento",
                $"Não encontrei lançamento em aberto parecido com '{termo}'. Use buscar_contas_a_pagar/buscar_contas_a_receber para localizar e informe o ID.");
            return null;
        }

        var melhores = abertos.Where(x => x.Score >= abertos[0].Score - MargemEmpate).Select(x => x.Lancamento).ToList();
        var mesmaSerie = melhores
            .Select(l => (l.Tipo, Descricao: ChaveSerie(l.Descricao), l.Contraparte))
            .Distinct()
            .Count() == 1;

        if (melhores.Count == 1 || mesmaSerie)
        {
            // Conta recorrente/parcelada: a baixa vai para a ocorrência mais antiga em aberto.
            var escolhido = melhores.OrderBy(l => l.DataVencimento).First();
            if (melhores.Count > 1)
                plano.Avisar($"Há {melhores.Count} ocorrências em aberto de '{escolhido.Descricao}'; selecionada a de vencimento {Formato.Data(escolhido.DataVencimento)}.");
            return escolhido;
        }

        plano.Pendente("lancamento", $"Encontrei mais de um lançamento em aberto para '{termo}'. Qual deles?",
            melhores.Take(ResolucaoCampos.MaximoOpcoes)
                .Select(l => new OpcaoSugerida(l.Id.ToString(), l.Descricao,
                    $"{(l.Tipo == TipoPagar ? "a pagar" : "a receber")} · {l.Contraparte} · {Formato.Moeda(l.ValorLiquido - l.ValorLiquidado)} · venc. {Formato.Data(l.DataVencimento)}"))
                .ToList());
        return null;
    }

    private static List<(LancamentoAberto Lancamento, double Score)> Pontuar(IEnumerable<LancamentoAberto> candidatos, string termo) =>
        candidatos
            .Where(l => l.Aberto && !l.EhCartao)
            .Select(l => (Lancamento: l, Score: Math.Max(
                CorrespondenciaTexto.Pontuar(termo, l.Descricao),
                CorrespondenciaTexto.Pontuar(termo, l.Contraparte) * 0.95)))
            .Where(x => x.Score >= ScoreMinimo)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Lancamento.DataVencimento)
            .ToList();

    /// <param name="Id">Busca por ID (ignora os demais filtros e inclui qualquer status).</param>
    /// <param name="VencimentoApos">Só vencimentos estritamente depois desta data.</param>
    /// <param name="VencimentoAte">Só vencimentos até esta data (inclusive).</param>
    private sealed record FiltroCandidatos(Guid? Id, DateOnly? VencimentoApos, DateOnly? VencimentoAte);

    private static LancamentoAberto? Validar(PlanoOperacao plano, LancamentoAberto lancamento)
    {
        string? motivo = null;
        if (lancamento.StatusContaId == StatusConta.CanceladaId)
            motivo = "Esse lançamento está cancelado.";
        else if (lancamento.StatusContaId == StatusConta.LiquidadaId)
            motivo = "Esse lançamento já está liquidado.";
        else if (lancamento.EhCartao)
            motivo = "Compras no cartão são quitadas pelo pagamento da fatura (gerenciar_fatura), não individualmente.";

        if (motivo is null)
            return lancamento;

        plano.Pendente("lancamento", motivo);
        return null;
    }

    private async Task<List<LancamentoAberto>> CarregarAsync(string? tipo, FiltroCandidatos filtro, CancellationToken cancellationToken)
    {
        var id = filtro.Id;
        var apos = filtro.VencimentoApos;
        var ate = filtro.VencimentoAte;
        var resultado = new List<LancamentoAberto>();
        var formasCartao = await db.FormasPagamento.AsNoTracking().Where(f => f.EhCartao).Select(f => f.Id).ToListAsync(cancellationToken);
        var abertos = new[] { StatusConta.PendenteId, StatusConta.VencidaId, StatusConta.ParcialId, StatusConta.FuturoId };

        if (tipo is null or TipoPagar)
        {
            var consulta = db.ContasPagar.AsNoTracking();
            consulta = id is { } idPagar
                ? consulta.Where(c => c.Id == idPagar)
                : consulta.Where(c => abertos.Contains(c.StatusContaId) && c.CartaoId == null && !formasCartao.Contains(c.FormaPagamentoId));
            if (id is null && apos is { } aposPagar) consulta = consulta.Where(c => c.DataVencimento > aposPagar);
            if (id is null && ate is { } atePagar) consulta = consulta.Where(c => c.DataVencimento <= atePagar);
            var pagar = await (
                from c in consulta
                join p in db.Pessoas.AsNoTracking() on c.RecebedorId equals p.Id into pessoas
                from p in pessoas.DefaultIfEmpty()
                join f in db.FormasPagamento.AsNoTracking() on c.FormaPagamentoId equals f.Id into formas
                from f in formas.DefaultIfEmpty()
                orderby c.DataVencimento
                select new
                {
                    c.Id, c.Descricao, Contraparte = p != null ? p.Nome : string.Empty, c.DataVencimento, c.ValorLiquido,
                    c.StatusContaId, c.ContaBancariaId, EhCartao = c.CartaoId != null || formasCartao.Contains(c.FormaPagamentoId),
                    c.FormaPagamentoId, FormaPagamentoNome = f != null ? f.Nome : null, EhRecorrente = c.RegraRecorrenciaId != null,
                    Liquidado = db.MovimentacoesFinanceiras
                        .Where(m => m.ContaPagarId == c.Id && m.Natureza == NaturezaMovimentacao.Realizada && m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
                        .Sum(m => (decimal?)m.Valor) ?? 0m
                }).Take(MaximoCandidatos).ToListAsync(cancellationToken);
            resultado.AddRange(pagar.Select(c => new LancamentoAberto(TipoPagar, c.Id, c.Descricao, c.Contraparte, c.DataVencimento,
                c.ValorLiquido, c.Liquidado, c.StatusContaId, c.ContaBancariaId, c.EhCartao,
                c.FormaPagamentoId, c.FormaPagamentoNome, c.EhRecorrente)));
        }

        if (tipo is null or TipoReceber)
        {
            var consulta = db.ContasReceber.AsNoTracking();
            consulta = id is { } idReceber
                ? consulta.Where(c => c.Id == idReceber)
                : consulta.Where(c => abertos.Contains(c.StatusContaId) && c.CartaoId == null && !formasCartao.Contains(c.FormaPagamentoId));
            if (id is null && apos is { } aposReceber) consulta = consulta.Where(c => c.DataVencimento > aposReceber);
            if (id is null && ate is { } ateReceber) consulta = consulta.Where(c => c.DataVencimento <= ateReceber);
            var receber = await (
                from c in consulta
                join p in db.Pessoas.AsNoTracking() on c.PagadorId equals p.Id into pessoas
                from p in pessoas.DefaultIfEmpty()
                join f in db.FormasPagamento.AsNoTracking() on c.FormaPagamentoId equals f.Id into formas
                from f in formas.DefaultIfEmpty()
                orderby c.DataVencimento
                select new
                {
                    c.Id, c.Descricao, Contraparte = p != null ? p.Nome : string.Empty, c.DataVencimento, c.ValorLiquido,
                    c.StatusContaId, c.ContaBancariaId, EhCartao = c.CartaoId != null || formasCartao.Contains(c.FormaPagamentoId),
                    c.FormaPagamentoId, FormaPagamentoNome = f != null ? f.Nome : null, EhRecorrente = c.RegraRecorrenciaId != null,
                    Liquidado = db.MovimentacoesFinanceiras
                        .Where(m => m.ContaReceberId == c.Id && m.Natureza == NaturezaMovimentacao.Realizada && m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
                        .Sum(m => (decimal?)m.Valor) ?? 0m
                }).Take(MaximoCandidatos).ToListAsync(cancellationToken);
            resultado.AddRange(receber.Select(c => new LancamentoAberto(TipoReceber, c.Id, c.Descricao, c.Contraparte, c.DataVencimento,
                c.ValorLiquido, c.Liquidado, c.StatusContaId, c.ContaBancariaId, c.EhCartao,
                c.FormaPagamentoId, c.FormaPagamentoNome, c.EhRecorrente)));
        }

        return resultado;
    }

    /// <summary>Descrição sem o sufixo de parcela ("Curso 2/3" → "curso"), para agrupar a série.</summary>
    internal static string ChaveSerie(string descricao) =>
        CorrespondenciaTexto.Normalizar(SufixoParcela().Replace(descricao.Trim(), string.Empty));

    [GeneratedRegex(@"\s*\(?\d{1,3}\s*/\s*\d{1,3}\)?$")]
    private static partial Regex SufixoParcela();

    internal static string? NormalizarTipo(string? tipo) => tipo is null ? null : CorrespondenciaTexto.Normalizar(tipo) switch
    {
        "pagar" or "despesa" or "conta a pagar" or "contas a pagar" or "pagamento" => TipoPagar,
        "receber" or "receita" or "conta a receber" or "contas a receber" or "recebimento" => TipoReceber,
        _ => null
    };

    internal sealed record LancamentoAberto(
        string Tipo,
        Guid Id,
        string Descricao,
        string Contraparte,
        DateOnly DataVencimento,
        decimal ValorLiquido,
        decimal ValorLiquidado,
        Guid StatusContaId,
        Guid? ContaBancariaId,
        bool EhCartao,
        Guid FormaPagamentoId,
        string? FormaPagamentoNome,
        bool EhRecorrente)
    {
        public bool Aberto => StatusContaId != StatusConta.CanceladaId && StatusContaId != StatusConta.LiquidadaId;
    }
}
