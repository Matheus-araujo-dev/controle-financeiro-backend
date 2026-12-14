using System.Globalization;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.Importacao;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Domain.Cadastros.Cartoes;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Conciliacao;

/// <summary>O que foi lido de um arquivo (ou informado pelo agente) e onde o usuário pediu para importar.</summary>
public sealed record PedidoAberturaRevisao(
    string NomeArquivo,
    string Hash,
    FormatoArquivo Formato,
    CsvFaturaParser.ParseResult Leitura,
    Guid? CartaoId = null,
    Guid? FaturaId = null,
    // Falso quando quem chama já traz os dados de cada item (agente): não consulta o modelo de linguagem.
    bool Sugerir = true);

public sealed record ResultadoAberturaRevisao(
    Guid? FaturaId,
    Guid? ConciliacaoId,
    CartaoImportacaoResponse? Cartao,
    string? CriterioCartao,
    DateOnly? Vencimento,
    bool VencimentoInferido,
    bool FaturaCriada,
    bool SessaoReutilizada,
    string? StatusFatura,
    int TotalItens,
    bool LeituraParcial,
    decimal? DiferencaLeitura,
    AmbiguidadeImportacaoResponse? Ambiguidade,
    IReadOnlyList<string> Avisos);

/// <summary>
/// Núcleo do fluxo único de importação (R2-IMP-04/05): a partir dos itens lidos, descobre o cartão e
/// a fatura (criando a fatura quando ainda não há compras na competência) e abre a revisão. É usado
/// pelo processamento em segundo plano do envio e pelas ferramentas do agente — as regras são as mesmas.
/// </summary>
public sealed class AberturaRevisaoFaturaAppService(IAppDbContext db, ConciliacaoFaturaAppService conciliacao)
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    public async Task<ResultadoAberturaRevisao> AbrirAsync(PedidoAberturaRevisao pedido, CancellationToken ct,
        Func<CancellationToken, Task>? antesDasSugestoes = null)
    {
        var leitura = pedido.Leitura;
        if (leitura.Itens.Count == 0) throw Erro("arquivo", leitura.AvisoFormato ?? "Nenhum lançamento foi encontrado no arquivo.");

        var avisos = new List<string>();
        if (!string.IsNullOrWhiteSpace(leitura.AvisoFormato)) avisos.Add(leitura.AvisoFormato!);

        FaturaCartao? fatura = null;
        if (pedido.FaturaId.HasValue)
        {
            fatura = await db.FaturasCartao.SingleOrDefaultAsync(x => x.Id == pedido.FaturaId.Value, ct)
                ?? throw Erro("faturaId", "Fatura não encontrada.");
            if (pedido.CartaoId.HasValue && pedido.CartaoId.Value != fatura.CartaoId)
                throw Erro("cartaoId", "A fatura selecionada é de outro cartão.");
        }

        var finais = (leitura.FinaisCartao ?? []).Distinct().ToArray();
        var (cartao, criterio, ambiguidade) = await DetectarCartaoAsync(fatura?.CartaoId ?? pedido.CartaoId, finais, avisos, ct);
        if (ambiguidade is not null)
        {
            return new ResultadoAberturaRevisao(null, null, null, null, VencimentoDoArquivo(leitura), false, false, false, null,
                leitura.Itens.Count, leitura.LeituraParcial, leitura.LeituraParcial ? leitura.DiferencaTotal : null, ambiguidade, avisos);
        }

        var vencimentoArquivo = VencimentoDoArquivo(leitura);
        var vencimento = vencimentoArquivo ?? fatura?.DataVencimento ?? InferirVencimento(leitura.Itens, cartao!);
        var inferido = !vencimentoArquivo.HasValue;
        var calculo = FaturaCartaoCompetencia.CalcularPorDataVencimento(vencimento, cartao!.DiaFechamentoFatura, cartao.DiaVencimentoFatura);

        var faturaNova = false;
        if (fatura is not null)
        {
            if (vencimentoArquivo.HasValue && calculo.Competencia != fatura.Competencia)
                throw Erro("faturaId", $"O vencimento do arquivo ({vencimentoArquivo.Value.ToString("dd/MM/yyyy", Pt)}) não corresponde à fatura selecionada (vencimento em {fatura.DataVencimento.ToString("dd/MM/yyyy", Pt)}).");
        }
        else
        {
            fatura = await db.FaturasCartao.SingleOrDefaultAsync(x => x.CartaoId == cartao.Id && x.Competencia == calculo.Competencia, ct);
            if (fatura is null)
            {
                // Ainda não há compras nesta competência: a fatura nasce com a revisão. O sincronizador
                // não apaga fatura referenciada por uma conciliação.
                fatura = FaturaCartao.Criar(cartao.Id, calculo.Competencia, calculo.DataFechamento, calculo.DataVencimento, 0m, null);
                faturaNova = true;
            }
        }

        if (vencimentoArquivo.HasValue && vencimentoArquivo.Value != fatura.DataVencimento)
            avisos.Add($"O vencimento do arquivo ({vencimentoArquivo.Value.ToString("dd/MM/yyyy", Pt)}) é diferente do vencimento da fatura no sistema ({fatura.DataVencimento.ToString("dd/MM/yyyy", Pt)}).");
        if (fatura.Status != StatusFaturaCartao.Aberta)
            avisos.Add("Esta fatura já está fechada ou paga: novos lançamentos só podem ser vinculados a compras existentes.");

        var (sessaoId, reutilizada) = await conciliacao.CriarOuReabrirSessaoAsync(fatura, faturaNova, pedido.NomeArquivo, pedido.Hash,
            leitura.Itens, leitura.AvisoFormato, leitura.TotalDocumento, pedido.Formato, ct,
            leitura.LeituraParcial ? leitura.DiferencaTotal ?? 0m : null, antesDasSugestoes, pedido.Sugerir);

        return new ResultadoAberturaRevisao(fatura.Id, sessaoId, Resumo(cartao), criterio, vencimento, inferido, faturaNova, reutilizada,
            fatura.Status.ToString(), leitura.Itens.Count, leitura.LeituraParcial, leitura.LeituraParcial ? leitura.DiferencaTotal ?? 0m : null,
            null, avisos);
    }

    private async Task<(Cartao? Cartao, string? Criterio, AmbiguidadeImportacaoResponse? Ambiguidade)> DetectarCartaoAsync(
        Guid? cartaoId, string[] finais, List<string> avisos, CancellationToken ct)
    {
        if (cartaoId.HasValue)
        {
            var informado = await db.Cartoes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == cartaoId.Value, ct)
                ?? throw Erro("cartaoId", "Cartão não encontrado.");
            return (informado, CriterioDeteccaoCartao.Informado, null);
        }

        var ativos = await db.Cartoes.AsNoTracking().Where(x => x.Ativo).OrderBy(x => x.Nome).ToListAsync(ct);
        if (ativos.Count == 0) throw Erro("cartaoId", "Cadastre um cartão de crédito antes de importar a fatura.");

        var porFinal = ativos.Where(x => finais.Contains(x.NumeroFinal)).ToList();
        if (porFinal.Count == 1) return (porFinal[0], CriterioDeteccaoCartao.FinalDoCartao, null);
        if (porFinal.Count > 1)
        {
            return (null, null, new AmbiguidadeImportacaoResponse(MotivoAmbiguidadeImportacao.VariosCartoesCorrespondem,
                "Mais de um cartão corresponde a esta fatura. Escolha o cartão para continuar.", finais, porFinal.Select(Resumo).ToArray()));
        }

        if (ativos.Count == 1)
        {
            if (finais.Length > 0)
                avisos.Add($"O final do cartão no arquivo ({string.Join(", ", finais)}) não corresponde ao cartão {ativos[0].Nome} (final {ativos[0].NumeroFinal}). Confira se a fatura é deste cartão.");
            return (ativos[0], CriterioDeteccaoCartao.UnicoCartaoAtivo, null);
        }

        return (null, null, new AmbiguidadeImportacaoResponse(MotivoAmbiguidadeImportacao.CartaoNaoIdentificado,
            "Não foi possível identificar o cartão desta fatura. Escolha o cartão para continuar.", finais, ativos.Select(Resumo).ToArray()));
    }

    private static DateOnly? VencimentoDoArquivo(CsvFaturaParser.ParseResult leitura) =>
        leitura.Itens.Where(x => x.DataVencimentoFatura.HasValue).GroupBy(x => x.DataVencimentoFatura!.Value)
            .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).Select(g => (DateOnly?)g.Key).FirstOrDefault();

    /// <summary>
    /// Arquivo sem vencimento (CSV, OFX): cada lançamento aponta para a fatura em que cairia pelos dias
    /// do cartão, e vale a fatura mais votada. Votam só as compras à vista (e a 1ª parcela) quando há
    /// alguma: nas demais parcelas cada banco mostra uma data (a da compra original ou a do mês).
    /// Havendo só parcelas, supõe-se a data da compra: a parcela N cai N-1 faturas depois.
    /// </summary>
    internal static DateOnly InferirVencimento(IReadOnlyList<CsvFaturaItem> itens, Cartao cartao) =>
        (itens.Any(x => x.NumeroParcela <= 1) ? itens.Where(x => x.NumeroParcela <= 1) : itens)
            .Select(x => FaturaCartaoCompetencia.CalcularParcela(x.DataTransacao, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura,
                Math.Max(0, x.NumeroParcela - 1)).DataVencimento)
            .GroupBy(x => x).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).First().Key;

    internal static CartaoImportacaoResponse Resumo(Cartao c) => new(c.Id, c.Nome, c.Bandeira, c.NumeroFinal, c.PagadorPadraoId);

    private static Exception Erro(string campo, string mensagem) => ValidationExceptionFactory.Create(campo, mensagem);
}
