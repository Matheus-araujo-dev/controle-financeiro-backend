using System.Linq.Expressions;
using System.Text.RegularExpressions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Application.Financeiro.Faturas;
using ControleFinanceiro.Contracts.Financeiro.Faturas;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Paga, fecha, estorna ou reabre uma fatura de cartão pelo mesmo serviço da
/// tela (<see cref="FaturaCartaoAppService"/>): o pagamento liquida as compras e
/// a conta da fatura e gera a saída bancária; o estorno cancela a movimentação
/// e devolve as compras para "Em fatura". O código de pagamento (boleto ou Pix) da fatura é
/// gravado no fechamento ou pela ação própria, pelo mesmo
/// <see cref="FaturaCartaoAppService.DefinirCodigoPagamentoAsync"/> da tela.
/// </summary>
public sealed partial class GerenciarFaturaOperacao(
    ResolucaoCampos campos,
    ISugestaoLancamentoService sugestoes,
    IAppDbContext db,
    FaturaCartaoAppService faturas) : IOperacaoAgente
{
    internal const string AcaoPagar = "pagar";
    internal const string AcaoFechar = "fechar";
    internal const string AcaoEstornar = "estornar";
    internal const string AcaoReabrir = "reabrir";
    internal const string AcaoCodigo = "codigo_pagamento";
    private const int MaximoFaturasOpcoes = 12;

    public string Nome => "gerenciar_fatura";

    public string Titulo => "Gerenciar fatura de cartão";

    public string Descricao =>
        "Paga, fecha, estorna o pagamento ou reabre uma fatura de cartão pelas regras da tela: pagar liquida as compras e a conta " +
        "da fatura e registra a saída na conta bancária; estornar cancela essa saída e devolve as compras para 'Em fatura'. " +
        "Código de pagamento da fatura (linha digitável/código de barras do boleto ou Pix copia e cola, tipo detectado como nas contas a pagar): " +
        "envie codigoPagamento na ação fechar, ou use a ação codigo_pagamento para gravar/trocar/remover (codigoPagamento \"\" ou null) " +
        "numa fatura fechada ou paga. O código não muda valor, status nem itens; a conta a pagar da fatura, se existir, recebe o mesmo código. " +
        "Remover um código que não existe não é erro: conclui sem mudança (a prévia avisa). Reabrir a fatura apaga o código (dela e da conta da fatura). " +
        "Localize a fatura pelo ID ou por cartão + competência (AAAA-MM). Pagar, fechar (inclusive com codigoPagamento), estornar e reabrir: apenas administradores. " +
        "A ação codigo_pagamento também é permitida ao membro (Visualizador não grava). Para consultar, use buscar_faturas_cartao.";

    public IReadOnlyList<CampoOperacao> Campos { get; } =
    [
        new("acao", TipoCampo.Texto,
            "pagar, fechar, estornar (desfaz o pagamento), reabrir (reabre fatura fechada) ou codigo_pagamento (grava/remove o código de pagamento da fatura fechada ou paga).",
            Obrigatorio: true,
            Valores: [AcaoPagar, AcaoFechar, AcaoEstornar, AcaoReabrir, AcaoCodigo]),
        new("faturaId", TipoCampo.Texto, "ID da fatura (alternativa a cartão + competência)."),
        new("cartao", TipoCampo.Referencia, "Cartão da fatura."),
        new("competencia", TipoCampo.Texto, "Competência da fatura, AAAA-MM (também aceita MM/AAAA)."),
        new("contaBancaria", TipoCampo.Referencia, "Pagar: conta bancária de onde saiu o pagamento. Padrão: conta de pagamento do cartão."),
        new("dataPagamento", TipoCampo.Data, "Pagar: data do pagamento (padrão: hoje)."),
        new("observacao", TipoCampo.Texto, "Pagar: observação (opcional)."),
        new(CodigoPagamentoOperacao.Campo, TipoCampo.Texto,
            "Fechar (opcional) ou codigo_pagamento: linha digitável, código de barras ou Pix copia e cola da fatura. Em codigo_pagamento, null ou \"\" remove o código.")
    ];

    public async Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken)
    {
        var plano = new PlanoOperacao();

        var acao = NormalizarAcao(dados.Texto("acao"));
        if (acao is null)
            plano.Pendente("acao", "Qual ação na fatura: pagar, fechar, estornar, reabrir ou código de pagamento?",
            [
                new OpcaoSugerida(AcaoPagar, "Pagar"), new OpcaoSugerida(AcaoFechar, "Fechar"),
                new OpcaoSugerida(AcaoEstornar, "Estornar pagamento"), new OpcaoSugerida(AcaoReabrir, "Reabrir"),
                new OpcaoSugerida(AcaoCodigo, "Código de pagamento")
            ]);
        else
            plano.Definir("acao", "Ação", acao, acao, OrigemValor.Informado);

        var fatura = await LocalizarAsync(plano, dados, cancellationToken);
        if (fatura is not null)
        {
            plano.Definir("faturaId", "Fatura",
                $"{fatura.Cartao} — {fatura.Competencia} — {Formato.Moeda(fatura.ValorTotal)} — venc. {Formato.Data(fatura.DataVencimento)} ({DescreverStatus(fatura.Status)})",
                fatura.Id, OrigemValor.Informado);

            if (acao == AcaoPagar)
            {
                var data = dados.Data("dataPagamento") ?? dados.Hoje;
                plano.Definir("dataPagamento", "Data do pagamento", Formato.Data(data), data,
                    dados.Informado("dataPagamento") ? OrigemValor.Informado : OrigemValor.Padrao);

                await campos.ResolverAsync(plano, dados, "contaBancaria", "Conta bancária", TipoReferencia.ContaBancaria,
                    "De qual conta bancária saiu o pagamento da fatura?", cancellationToken,
                    new Padrao(fatura.ContaPagamentoPadraoId, OrigemValor.Cadastro),
                    new Padrao(await sugestoes.ContaBancariaMaisUsadaAsync(cancellationToken), OrigemValor.Historico));

                if (dados.Texto("observacao") is { } observacao)
                    plano.Definir("observacao", "Observação", observacao, observacao, OrigemValor.Informado);
            }

            PlanejarCodigo(plano, dados, acao, fatura);

            plano.Comando = fatura;
        }

        plano.AdicionarPendencias(dados.ErrosFormato);
        return plano;
    }

    public async Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken)
    {
        var fatura = (FaturaLocalizada)plano.Comando!;
        var acao = Valor(plano, "acao")!;

        var resultado = acao switch
        {
            AcaoPagar => await faturas.PagarAsync(fatura.Id, new PagarFaturaRequest(
                DateOnly.Parse(Valor(plano, "dataPagamento")!, System.Globalization.CultureInfo.InvariantCulture),
                Guid.Parse(Valor(plano, "contaBancaria")!),
                Valor(plano, "observacao")), cancellationToken),
            AcaoFechar => await faturas.FecharAsync(fatura.Id, Valor(plano, CodigoPagamentoOperacao.Campo), cancellationToken),
            AcaoCodigo => await faturas.DefinirCodigoPagamentoAsync(fatura.Id, Valor(plano, CodigoPagamentoOperacao.Campo), cancellationToken),
            AcaoEstornar => await faturas.EstornarAsync(fatura.Id, cancellationToken),
            _ => await faturas.ReabrirAsync(fatura.Id, cancellationToken)
        } ?? throw new InvalidOperationException("Fatura não encontrada.");

        return new
        {
            id = resultado.Id,
            acao,
            cartao = resultado.CartaoNome,
            competencia = resultado.Competencia,
            valorTotal = resultado.ValorTotal,
            status = resultado.StatusNome,
            dataPagamento = resultado.DataPagamento,
            contaBancaria = resultado.ContaBancariaPagamentoNome,
            codigoPagamento = resultado.CodigoPagamento,
            tipoCodigoPagamento = resultado.TipoCodigoPagamentoDescricao,
            contaPagarFaturaId = resultado.ContaPagarFaturaId
        };
    }

    /// <summary>
    /// Código de pagamento: opcional no fechamento; obrigatório (presente, ainda que vazio para
    /// remover) na ação própria, que só vale para fatura fechada ou paga — como na tela.
    /// </summary>
    private static void PlanejarCodigo(PlanoOperacao plano, DadosOperacao dados, string? acao, FaturaLocalizada fatura)
    {
        if (acao == AcaoFechar)
        {
            if (dados.Texto(CodigoPagamentoOperacao.Campo) is not null)
                CodigoPagamentoOperacao.Planejar(plano, dados);
            return;
        }

        if (acao != AcaoCodigo)
        {
            if (dados.Texto(CodigoPagamentoOperacao.Campo) is not null)
                plano.Pendente(CodigoPagamentoOperacao.Campo,
                    "O código de pagamento é gravado na ação fechar ou na ação codigo_pagamento.");
            return;
        }

        if (fatura.Status == StatusFaturaCartao.Aberta)
        {
            plano.Pendente("acao", "Feche a fatura antes de informar o código de pagamento (ação fechar aceita codigoPagamento).");
            return;
        }

        if (!dados.Presente(CodigoPagamentoOperacao.Campo))
        {
            plano.Pendente(CodigoPagamentoOperacao.Campo,
                "Qual o código de pagamento da fatura (linha digitável, código de barras ou Pix copia e cola)? Envie \"\" para remover.");
            return;
        }

        var codigo = CodigoPagamentoOperacao.Planejar(plano, dados, permiteRemover: true);
        // Remover o que não existe é idempotente, como na API (PUT com código vazio): sucesso sem
        // mudança. A prévia avisa para a IA não anunciar uma remoção que não aconteceu.
        if (codigo == string.Empty && fatura.CodigoPagamento is null)
            plano.Avisar("A fatura não tem código de pagamento: nada será removido (a operação não altera nada).");
    }

    private static string? Valor(PlanoOperacao plano, string campo)
    {
        var valor = plano.Valores.FirstOrDefault(v => v.Campo == campo)?.Impressao;
        return string.IsNullOrEmpty(valor) ? null : valor;
    }

    private async Task<FaturaLocalizada?> LocalizarAsync(PlanoOperacao plano, DadosOperacao dados, CancellationToken cancellationToken)
    {
        // Mesmo passo das consultas da tela: garante que a fatura da competência exista.
        await faturas.SincronizarAsync(cancellationToken);

        if (dados.Texto("faturaId") is { } termoId)
        {
            if (!Guid.TryParse(termoId, out var id))
            {
                plano.Pendente("faturaId", $"'{termoId}' não é um ID de fatura válido. Informe o cartão e a competência (AAAA-MM).");
                return null;
            }

            var porId = await Consulta(f => f.Id == id).FirstOrDefaultAsync(cancellationToken);
            if (porId is null)
                plano.Pendente("faturaId", $"Não encontrei fatura com ID {id}. Use buscar_faturas_cartao ou informe cartão e competência.");
            return porId;
        }

        var cartao = await campos.ResolverAsync(plano, dados, "cartao", "Cartão", TipoReferencia.Cartao,
            "De qual cartão é a fatura?", cancellationToken);
        if (cartao is null)
            return null;

        var doCartao = (await Consulta(f => f.CartaoId == cartao.Id).ToListAsync(cancellationToken))
            .OrderByDescending(f => f.Competencia, StringComparer.Ordinal)
            .Take(MaximoFaturasOpcoes)
            .ToList();

        var termoCompetencia = dados.Texto("competencia");
        var competencia = NormalizarCompetencia(termoCompetencia);
        if (competencia is null)
        {
            plano.Pendente("competencia", termoCompetencia is null
                    ? "De qual competência (mês) é a fatura?"
                    : $"'{termoCompetencia}' não é uma competência válida. Use AAAA-MM.",
                doCartao.Select(f => new OpcaoSugerida(f.Competencia, f.Competencia,
                    $"{Formato.Moeda(f.ValorTotal)} · venc. {Formato.Data(f.DataVencimento)} · {DescreverStatus(f.Status)}")).ToList());
            return null;
        }

        var fatura = await Consulta(f => f.CartaoId == cartao.Id && f.Competencia == competencia).FirstOrDefaultAsync(cancellationToken);
        if (fatura is null)
            plano.Pendente("competencia", $"Não há fatura do cartão {cartao.Nome} na competência {competencia}.",
                doCartao.Select(f => new OpcaoSugerida(f.Competencia, f.Competencia, DescreverStatus(f.Status))).ToList());
        return fatura;
    }

    /// <summary>Filtra antes de projetar (a projeção em record não é traduzível no WHERE).</summary>
    private IQueryable<FaturaLocalizada> Consulta(Expression<Func<FaturaCartao, bool>> filtro) =>
        from f in db.FaturasCartao.AsNoTracking().Where(filtro)
        join c in db.Cartoes.AsNoTracking() on f.CartaoId equals c.Id
        select new FaturaLocalizada(f.Id, f.CartaoId, c.Nome, f.Competencia, f.ValorTotal, f.DataVencimento, f.Status,
            c.ContaBancariaPagamentoPadraoId, f.CodigoPagamento);

    internal static string? NormalizarAcao(string? acao) => acao is null ? null : CorrespondenciaTexto.Normalizar(acao) switch
    {
        "pagar" or "pagamento" or "paga" => AcaoPagar,
        "fechar" or "fechamento" => AcaoFechar,
        "estornar" or "estorno" or "estornar pagamento" => AcaoEstornar,
        "reabrir" or "reabertura" => AcaoReabrir,
        "codigo_pagamento" or "codigo pagamento" or "codigo de pagamento" or "codigo" or "definir codigo"
            or "remover codigo" or "linha digitavel" or "boleto" or "pix" => AcaoCodigo,
        _ => null
    };

    internal static string? NormalizarCompetencia(string? texto)
    {
        if (texto is null)
            return null;

        var anoMes = AnoMes().Match(texto.Trim());
        if (anoMes.Success)
            return Montar(anoMes.Groups[1].Value, anoMes.Groups[2].Value);

        var mesAno = MesAno().Match(texto.Trim());
        return mesAno.Success ? Montar(mesAno.Groups[2].Value, mesAno.Groups[1].Value) : null;

        static string? Montar(string ano, string mes) =>
            int.TryParse(mes, out var m) && m is >= 1 and <= 12 ? $"{ano}-{m:D2}" : null;
    }

    private static string DescreverStatus(StatusFaturaCartao status) => status switch
    {
        StatusFaturaCartao.Aberta => "aberta",
        StatusFaturaCartao.Fechada => "fechada",
        StatusFaturaCartao.Paga => "paga",
        _ => status.ToString()
    };

    [GeneratedRegex(@"^(\d{4})[-/](\d{1,2})$")]
    private static partial Regex AnoMes();

    [GeneratedRegex(@"^(\d{1,2})[-/](\d{4})$")]
    private static partial Regex MesAno();

    internal sealed record FaturaLocalizada(
        Guid Id,
        Guid CartaoId,
        string Cartao,
        string Competencia,
        decimal ValorTotal,
        DateOnly DataVencimento,
        StatusFaturaCartao Status,
        Guid? ContaPagamentoPadraoId,
        string? CodigoPagamento = null);
}
