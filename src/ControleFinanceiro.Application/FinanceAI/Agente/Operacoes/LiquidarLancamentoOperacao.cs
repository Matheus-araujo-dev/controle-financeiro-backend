using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Dá baixa (pagamento/recebimento) em um lançamento existente, localizado
/// por ID ou pela descrição ("paguei a conta de luz"). Gera a movimentação
/// bancária pelo mesmo serviço da tela, inclusive pagamento parcial.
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
        "Dá baixa em uma conta a pagar ou a receber já lançada (\"paguei a conta de luz\", \"recebi o aluguel\"). " +
        "Localiza o lançamento pela descrição ou ID; valor padrão = saldo em aberto (menor = pagamento parcial). " +
        "Compras no cartão não são liquidadas aqui: elas são quitadas pelo pagamento da fatura.";

    public IReadOnlyList<CampoOperacao> Campos { get; } =
    [
        new("lancamento", TipoCampo.Referencia, "ID ou descrição do lançamento em aberto (ex.: 'conta de luz').", Obrigatorio: true),
        new("tipo", TipoCampo.Texto, "Restringe a busca: 'pagar' (despesa) ou 'receber' (receita).", Valores: [TipoPagar, TipoReceber]),
        new("contaBancaria", TipoCampo.Referencia, "Conta bancária do pagamento/recebimento. Padrão: conta do lançamento ou a mais usada."),
        new("valor", TipoCampo.Numero, "Valor pago/recebido. Padrão: saldo em aberto. Menor que o saldo = parcial; maior = juros/multa."),
        new("data", TipoCampo.Data, "Data do pagamento/recebimento (padrão: hoje).")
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

        if (lancamento is not null)
        {
            plano.Definir("lancamento", lancamento.Tipo == TipoPagar ? "Conta a pagar" : "Conta a receber",
                $"{lancamento.Descricao} — {lancamento.Contraparte} — venc. {Formato.Data(lancamento.DataVencimento)}",
                lancamento.Id, dados.Informado("lancamento") ? OrigemValor.Informado : OrigemValor.Padrao);

            var saldoAberto = lancamento.ValorLiquido - lancamento.ValorLiquidado;
            var valor = dados.Decimal("valor");
            if (valor is null)
            {
                if (!dados.Informado("valor"))
                    plano.Definir("valor", "Valor", Formato.Moeda(saldoAberto), saldoAberto, OrigemValor.Padrao);
            }
            else if (valor <= 0)
                plano.Pendente("valor", "O valor deve ser maior que zero.");
            else
            {
                plano.Definir("valor", "Valor", Formato.Moeda(valor.Value), valor.Value, OrigemValor.Informado);
                if (valor < saldoAberto)
                    plano.Avisar($"Pagamento parcial: restará {Formato.Moeda(saldoAberto - valor.Value)} em aberto.");
                else if (valor > saldoAberto)
                {
                    if (lancamento.ValorLiquidado > 0)
                        plano.Pendente("valor", $"O saldo em aberto é {Formato.Moeda(saldoAberto)} e já há baixas parciais; não é possível pagar a mais. Informe até {Formato.Moeda(saldoAberto)}.");
                    else
                        plano.Avisar($"O valor da conta será atualizado de {Formato.Moeda(lancamento.ValorLiquido)} para {Formato.Moeda(valor.Value)} (juros/multa).");
                }
            }

            plano.Definir("data", "Data", Formato.Data(data), data, dados.Informado("data") ? OrigemValor.Informado : OrigemValor.Padrao);

            await campos.ResolverAsync(plano, dados, "contaBancaria", "Conta bancária", TipoReferencia.ContaBancaria,
                lancamento.Tipo == TipoPagar ? "De qual conta bancária saiu o pagamento?" : "Em qual conta bancária o dinheiro entrou?",
                cancellationToken,
                new Padrao(lancamento.ContaBancariaId, OrigemValor.Cadastro),
                new Padrao(await sugestoes.ContaBancariaMaisUsadaAsync(cancellationToken), OrigemValor.Historico));

            plano.Comando = lancamento;
        }

        plano.AdicionarPendencias(dados.ErrosFormato);
        return plano;
    }

    public async Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken)
    {
        var lancamento = (LancamentoAberto)plano.Comando!;
        var valor = decimal.Parse(plano.Valores.First(v => v.Campo == "valor").Impressao, System.Globalization.CultureInfo.InvariantCulture);
        var data = DateOnly.Parse(plano.Valores.First(v => v.Campo == "data").Impressao, System.Globalization.CultureInfo.InvariantCulture);
        var contaBancariaId = Guid.Parse(plano.Valores.First(v => v.Campo == "contaBancaria").Impressao);

        if (lancamento.Tipo == TipoPagar)
        {
            var conta = await liquidacaoPagar.LiquidarAsync(lancamento.Id,
                new LiquidarContaPagarRequest(valor, data, contaBancariaId), cancellationToken)
                ?? throw new InvalidOperationException("Conta a pagar não encontrada.");
            return Resultado(conta.Id, conta.Descricao, conta.StatusNome, conta.ValorLiquido, conta.ValorPago, conta.ContaBancariaNome, valor, data);
        }

        var receber = await liquidacaoReceber.LiquidarAsync(lancamento.Id,
            new LiquidarContaReceberRequest(valor, data, contaBancariaId), cancellationToken)
            ?? throw new InvalidOperationException("Conta a receber não encontrada.");
        return Resultado(receber.Id, receber.Descricao, receber.StatusNome, receber.ValorLiquido, receber.ValorPago, receber.ContaBancariaNome, valor, data);
    }

    private static object Resultado(Guid id, string descricao, string status, decimal valorConta, decimal? valorPago, string? conta, decimal valor, DateOnly data) => new
    {
        id,
        descricao,
        status,
        valorBaixado = valor,
        dataBaixa = data,
        valorConta,
        totalBaixado = valorPago,
        contaBancaria = conta
    };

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
                orderby c.DataVencimento
                select new
                {
                    c.Id, c.Descricao, Contraparte = p != null ? p.Nome : string.Empty, c.DataVencimento, c.ValorLiquido,
                    c.StatusContaId, c.ContaBancariaId, EhCartao = c.CartaoId != null || formasCartao.Contains(c.FormaPagamentoId),
                    Liquidado = db.MovimentacoesFinanceiras
                        .Where(m => m.ContaPagarId == c.Id && m.Natureza == NaturezaMovimentacao.Realizada && m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
                        .Sum(m => (decimal?)m.Valor) ?? 0m
                }).Take(MaximoCandidatos).ToListAsync(cancellationToken);
            resultado.AddRange(pagar.Select(c => new LancamentoAberto(TipoPagar, c.Id, c.Descricao, c.Contraparte, c.DataVencimento,
                c.ValorLiquido, c.Liquidado, c.StatusContaId, c.ContaBancariaId, c.EhCartao)));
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
                orderby c.DataVencimento
                select new
                {
                    c.Id, c.Descricao, Contraparte = p != null ? p.Nome : string.Empty, c.DataVencimento, c.ValorLiquido,
                    c.StatusContaId, c.ContaBancariaId, EhCartao = c.CartaoId != null || formasCartao.Contains(c.FormaPagamentoId),
                    Liquidado = db.MovimentacoesFinanceiras
                        .Where(m => m.ContaReceberId == c.Id && m.Natureza == NaturezaMovimentacao.Realizada && m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
                        .Sum(m => (decimal?)m.Valor) ?? 0m
                }).Take(MaximoCandidatos).ToListAsync(cancellationToken);
            resultado.AddRange(receber.Select(c => new LancamentoAberto(TipoReceber, c.Id, c.Descricao, c.Contraparte, c.DataVencimento,
                c.ValorLiquido, c.Liquidado, c.StatusContaId, c.ContaBancariaId, c.EhCartao)));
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
        bool EhCartao)
    {
        public bool Aberto => StatusContaId != StatusConta.CanceladaId && StatusContaId != StatusConta.LiquidadaId;
    }
}
