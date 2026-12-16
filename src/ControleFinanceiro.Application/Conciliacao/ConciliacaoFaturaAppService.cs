using System.Text.Json;
using System.Text.RegularExpressions;
using ControleFinanceiro.Application.Financeiro.Reembolsos;
using ControleFinanceiro.Contracts.Financeiro.Reembolsos;
using System.Security.Cryptography;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.Faturas;
using ControleFinanceiro.Application.Financeiro.Importacao;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Application.Conciliacao;

public sealed class ConciliacaoFaturaAppService(IAppDbContext db, ContaPagarSharedHelper helper, MemoriaEstabelecimentoAppService memoria, IAtomicOperation atomic, IReembolsoAppService reembolsos, ConciliacaoSugestaoService sugestaoIa, ILogger<ConciliacaoFaturaAppService> logger, IOptions<ConciliacaoSugestaoOptions>? sugestaoOptions = null)
{
    private static readonly JsonSerializerOptions JsonWeb = new(JsonSerializerDefaults.Web);

    /// <summary>Confiança mínima para a sugestão automática ser gravada no item.</summary>
    internal const double ConfiancaMinimaSugestao = 0.5;

    /// <summary>
    /// Abre a revisão dos itens lidos do arquivo. Reaproveita a sessão quando o mesmo arquivo (hash) ou
    /// o mesmo conjunto de itens (arquivo baixado de novo, com bytes diferentes — R2-IMP-18) já foi
    /// enviado para esta fatura. <paramref name="faturaNova"/> grava a fatura junto com a sessão, na
    /// mesma gravação: fatura sem compras só existe enquanto houver revisão apontando para ela.
    /// </summary>
    internal async Task<(Guid SessaoId, bool Reutilizada)> CriarOuReabrirSessaoAsync(FaturaCartao fatura, bool faturaNova, string nome,
        string hash, IReadOnlyList<CsvFaturaItem> lidos, string? aviso, decimal? totalDocumento, FormatoArquivo formato, CancellationToken ct, decimal? diferencaLeitura = null,
        Func<CancellationToken, Task>? antesDasSugestoes = null, bool sugerir = true)
    {
        var ocorrencias = new Dictionary<string, int>();
        var itens = lidos.Select(x =>
        {
            var key = CsvFaturaParser.GerarChave(x);
            ocorrencias.TryGetValue(key, out var count);
            ocorrencias[key] = ++count;
            if (count > 1) key += $"-{count}";
            var descricao = LimparDescricaoParcela(x.Descricao, x.NumeroParcela, x.QuantidadeParcelas);
            return ItemConciliacao.CriarFatura(x.DataTransacao, descricao.Length == 0 ? x.Descricao : descricao,
                decimal.Round(x.Valor, 2, MidpointRounding.AwayFromZero), key, x.NumeroParcela, x.QuantidadeParcelas);
        }).ToArray();

        if (!faturaNova)
        {
            var porHash = await db.Conciliacoes.AsNoTracking().Where(x => x.FaturaId == fatura.Id && x.HashArquivo == hash)
                .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
            if (porHash.HasValue)
            {
                await AplicarTotalDocumentoAsync(fatura, totalDocumento, ct);
                return (porHash.Value, true);
            }

            var chavesNovas = itens.Select(x => x.ChaveOrigem!).ToHashSet();
            var chavesExistentes = await (from i in db.ItensConciliacao.AsNoTracking()
                join s in db.Conciliacoes.AsNoTracking() on i.ConciliacaoId equals s.Id
                where s.FaturaId == fatura.Id && s.Status != StatusConciliacao.Cancelada && i.ChaveOrigem != null
                select new { s.Id, s.CreatedAtUtc, i.ChaveOrigem }).ToListAsync(ct);
            var mesmaLeitura = chavesExistentes.GroupBy(x => (x.Id, x.CreatedAtUtc))
                .Where(g => g.Count() == chavesNovas.Count && g.All(x => chavesNovas.Contains(x.ChaveOrigem!)))
                .OrderByDescending(g => g.Key.CreatedAtUtc).Select(g => (Guid?)g.Key.Id).FirstOrDefault();
            if (mesmaLeitura.HasValue)
            {
                await AplicarTotalDocumentoAsync(fatura, totalDocumento, ct);
                return (mesmaLeitura.Value, true);
            }
        }
        else
        {
            db.FaturasCartao.Add(fatura);
        }

        if (aviso?.Length > 2000) aviso = aviso[..2000];
        var session = Domain.Conciliacao.Conciliacao.CriarFatura(Path.GetFileName(nome), fatura.Id, hash, itens, aviso, totalDocumento, formato);
        if (diferencaLeitura.HasValue) session.MarcarLeituraParcial(decimal.Round(diferencaLeitura.Value, 2, MidpointRounding.AwayFromZero));
        db.Conciliacoes.Add(session);

        // O total impresso no documento vale como valor da fatura desde já, mesmo sem nenhum item
        // revisado; a soma dos itens lançados continua em FaturaCartao.ValorConferido.
        await AplicarTotalDocumentoAsync(fatura, totalDocumento, ct, gravar: false);
        await db.SaveChangesAsync(ct);

        if (!sugerir) return (session.Id, false);
        if (antesDasSugestoes is not null) await antesDasSugestoes(ct);
        await AutoSugerirAsync(fatura.Id, session, ct);

        return (session.Id, false);
    }

    /// <summary>
    /// Leva o total lido do documento para a fatura (inclusive em leitura parcial: vale o total impresso,
    /// não a soma lida) e para a conta a pagar consolidada ainda não paga. Sem total no arquivo (CSV/OFX
    /// sem resumo) nada muda; fatura paga também não muda.
    /// </summary>
    private async Task AplicarTotalDocumentoAsync(FaturaCartao fatura, decimal? totalDocumento, CancellationToken ct, bool gravar = true)
    {
        if (!totalDocumento.HasValue || !fatura.InformarValorDocumento(totalDocumento.Value)) return;
        await FaturaCartaoSincronizador.AtualizarContasDasFaturasFechadasAsync(db, [fatura], ct);
        if (gravar) await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Sugestões para o que memória e histórico não resolveram, gravadas em <c>SugestaoJson</c>
    /// (R2-IMP-01: antes iam para o rascunho, num formato que a tela descartava). O tempo é limitado e
    /// qualquer falha é só registrada: o envio do arquivo nunca falha por causa da sugestão.
    /// </summary>
    private async Task AutoSugerirAsync(Guid faturaId, Domain.Conciliacao.Conciliacao session, CancellationToken ct)
    {
        try
        {
            var limite = (sugestaoOptions?.Value ?? new ConciliacaoSugestaoOptions()).LimiteNoEnvio;
            var sugestoes = await sugestaoIa.SugerirAsync(faturaId, session.Id, ct, limite);
            if (sugestoes is null || !AplicarSugestoes(session, sugestoes.Sugestoes)) return;

            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Falha nas sugestões não bloqueia a importação, mas fica registrada (CC-06).
            logger.LogWarning(ex, "Falha ao gravar sugestões automáticas da conciliação {ConciliacaoId}", session.Id);
            // O que não foi gravado não pode ir junto na próxima gravação desta unidade de trabalho.
            db.LimparChangeTracker();
        }
    }

    private async Task<Guid?> PagadorUnicoAsync(CancellationToken ct)
    {
        var pagadores = await db.Pessoas.AsNoTracking().Where(x => x.Ativo && x.EhPagador).Select(x => x.Id).Take(2).ToListAsync(ct);
        return pagadores.Count == 1 ? pagadores[0] : null;
    }

    private static bool AplicarSugestoes(Domain.Conciliacao.Conciliacao session, IReadOnlyList<SugestaoItemConciliacaoResponse> sugestoes)
    {
        var pendentes = session.Itens.Where(x => x.StatusItem == StatusItemConciliacao.Pendente).Select(x => x.Id).ToHashSet();
        var aplicou = false;
        // Baixa confiança também é gravada: a revisão destaca o item (com a descrição limpa e as
        // sugestões de criação) em vez de esconder que a IA não teve base para categorizar.
        foreach (var s in sugestoes.Where(s => pendentes.Contains(s.ItemId)
            && (s.Confianca >= ConfiancaMinimaSugestao || s.BaixaConfianca)
            && (s.Descricao is not null || s.RecebedorId.HasValue || s.PagadorId.HasValue || s.ContaGerencialId.HasValue
                || s.CategoriaSugeridaNova is not null || s.RecebedorSugeridoNovo is not null)))
        {
            session.DefinirSugestaoFatura(s.ItemId, JsonSerializer.Serialize(s, JsonWeb));
            aplicou = true;
        }
        return aplicou;
    }

    /// <summary>Pedido explícito de sugestões ("Sugerir com IA"): sem limite de tempo e também gravado.</summary>
    public async Task<SugestoesConciliacaoResponse?> SugerirAsync(Guid faturaId, Guid id, CancellationToken ct)
    {
        var sugestoes = await sugestaoIa.SugerirAsync(faturaId, id, ct);
        if (sugestoes is null) return null;
        var session = await db.Conciliacoes.Include(x => x.Itens).SingleOrDefaultAsync(x => x.Id == id && x.FaturaId == faturaId, ct);
        if (session is not null && AplicarSugestoes(session, sugestoes.Sugestoes)) await db.SaveChangesAsync(ct);
        return sugestoes;
    }

    public async Task<ConciliacaoFaturaResponse?> ObterAsync(Guid faturaId, Guid id, CancellationToken ct)
    {
        var session = await db.Conciliacoes.AsNoTracking().Include(x => x.Itens)
            .SingleOrDefaultAsync(x => x.Id == id && x.FaturaId == faturaId, ct);
        if (session is null) return null;
        var fatura = await db.FaturasCartao.AsNoTracking().SingleOrDefaultAsync(x => x.Id == faturaId, ct);
        if (fatura is null) return null;
        var contas = await db.ContasPagar.AsNoTracking()
            .Where(x => x.CartaoId == fatura.CartaoId && x.DataVencimento == fatura.DataVencimento
                && (!x.FaturaCartaoId.HasValue || x.FaturaCartaoId == faturaId)
                && x.StatusContaId != StatusConta.CanceladaId).ToListAsync(ct);
        var contaIds = contas.Select(x => x.Id).ToArray();
        var rateios = (await db.RateiosContaGerencial.AsNoTracking().Where(x => x.ContaPagarId.HasValue && contaIds.Contains(x.ContaPagarId.Value)).ToListAsync(ct))
            .ToLookup(x => x.ContaPagarId!.Value);
        var consumidas = session.Itens.Where(x => x.ContaPagarVinculadaId.HasValue).Select(x => x.ContaPagarVinculadaId!.Value).ToHashSet();
        var comparaveis = contas.Where(x => !consumidas.Contains(x.Id)).Select(Comparavel).ToArray();
        var cartaoId = fatura.CartaoId;
        // Pagador que a revisão já traz preenchido: o padrão do cartão ou, sem ele, o único pagador ativo
        // da família (mesma regra da confirmação pelo agente).
        var pagadorPadraoId = await db.Cartoes.AsNoTracking().Where(x => x.Id == cartaoId).Select(x => x.PagadorPadraoId).SingleOrDefaultAsync(ct)
            ?? await PagadorUnicoAsync(ct);
        var pendentes = session.Itens.Where(x => x.StatusItem == StatusItemConciliacao.Pendente).ToArray();
        var preferencias = await memoria.ConsultarAsync(cartaoId, pendentes.Select(x => x.Descricao), ct);
        var sugestoes = pendentes
            .ToDictionary(x => x.Id, x => FaturaMatching.Encontrar(new(x.Id, x.Data, x.Descricao, x.Valor, x.NumeroParcela, x.QuantidadeParcelas), comparaveis, preferencias.GetValueOrDefault(EstabelecimentoKey.Normalizar(x.Descricao))?.Descricao));
        var sugestoesGravadas = pendentes.ToDictionary(x => x.Id, LerSugestao);
        var contasPorItem = pendentes.ToDictionary(x => x.Id, x => PagadorSugeridoFatura.ContasDoItem(
            preferencias.GetValueOrDefault(EstabelecimentoKey.Normalizar(x.Descricao)), sugestoesGravadas[x.Id]));
        var membros = await PagadorSugeridoFatura.CarregarMembrosPadraoAsync(db, contasPorItem.Values.SelectMany(x => x), ct);
        (Guid? PagadorId, string? Origem) PagadorDoItem(ItemConciliacao item)
        {
            var preferencia = preferencias.GetValueOrDefault(EstabelecimentoKey.Normalizar(item.Descricao));
            var daMemoria = preferencia?.Origem == OrigemSugestaoFatura.Memoria ? preferencia.PagadorId : null;
            var sugerido = (preferencia?.Origem == OrigemSugestaoFatura.Memoria ? null : preferencia?.PagadorId)
                ?? sugestoesGravadas[item.Id]?.PagadorId;
            return PagadorSugeridoFatura.Resolver(daMemoria, PagadorSugeridoFatura.MembroComum(contasPorItem[item.Id], membros),
                sugerido, pagadorPadraoId);
        }
        var disputadas = sugestoes.Values.SelectMany(x => x.Where(c => c.CorrespondenciaClara))
            .GroupBy(x => x.ContaId).Where(x => x.Count() > 1).Select(x => x.Key).ToHashSet();
        return new(session.Id, faturaId, session.NomeArquivo, session.Status.ToString(),
            session.Itens.OrderBy(x => x.Data).ThenBy(x => x.Id).Select(x =>
            {
                var pendente = x.StatusItem == StatusItemConciliacao.Pendente;
                var (pagadorSugeridoId, origemPagador) = pendente ? PagadorDoItem(x) : (null, null);
                return new ItemFaturaConciliacaoResponse(
                    x.Id, x.Data, x.Descricao, x.Valor, x.NumeroParcela, x.QuantidadeParcelas, x.StatusItem.ToString(),
                    x.ContaPagarVinculadaId, x.ValorAnteriorSistema,
                    pendente
                        ? sugestoes[x.Id]
                            .Select(c => new CandidatoConciliacaoResponse(c.ContaId, c.Diferenca, c.Pontos, c.Motivo,
                                c.CorrespondenciaClara && !disputadas.Contains(c.ContaId), c.ParcelamentoDivergente)).ToArray()
                        : [],
                    pendente ? preferencias.GetValueOrDefault(EstabelecimentoKey.Normalizar(x.Descricao)) : null,
                    x.RascunhoJson is null ? null : JsonSerializer.Deserialize<JsonElement>(x.RascunhoJson), x.UpdatedAtUtc,
                    pendente ? sugestoesGravadas[x.Id] : null, pagadorSugeridoId, origemPagador);
            }).ToArray(),
            contas.Select(x => new ContaConciliacaoResponse(x.Id, x.DataCompra ?? x.DataEmissao, x.Descricao, x.ValorLiquido,
                x.NumeroParcela, x.QuantidadeParcelas, x.PagadorId, x.RecebedorId, x.FormaPagamentoId,
                x.RegraRecorrenciaId, x.GrupoReembolsoId, rateios[x.Id].Select(r => new RateioConciliacaoResponse(r.ContaGerencialId, r.Valor)).ToArray())).ToArray(),
            session.AvisoLeitura, session.TotalDocumento, cartaoId, pagadorPadraoId,
            session.LeituraParcial, session.DiferencaLeitura, session.LeituraParcialAceitaEmUtc.HasValue);
    }

    private SugestaoItemConciliacaoResponse? LerSugestao(ItemConciliacao item)
    {
        if (item.SugestaoJson is null) return null;
        try
        {
            return JsonSerializer.Deserialize<SugestaoItemConciliacaoResponse>(item.SugestaoJson, JsonWeb)! with { ItemId = item.Id };
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Sugestão ilegível no item {ItemId}", item.Id);
            return null;
        }
    }

    public Task<bool> VincularAsync(Guid faturaId, Guid id, Guid itemId, VincularItemFaturaRequest request, CancellationToken ct)
    {
        var contexto = new ContextoSessaoFatura(db, faturaId, id);
        return contexto.ExecutarAsync(atomic, () => VincularCoreAsync(contexto, itemId, request, ct), ct);
    }

    internal async Task<bool> VincularCoreAsync(ContextoSessaoFatura contexto, Guid itemId, VincularItemFaturaRequest request, CancellationToken ct)
    {
        if (!await contexto.CarregarAsync(ct)) return false;
        var session = contexto.Sessao!;
        var fatura = contexto.Fatura!;
        var faturaId = contexto.FaturaId;
        var item = session.Itens.SingleOrDefault(x => x.Id == itemId);
        if (item is null) return false;
        if (item.StatusItem == StatusItemConciliacao.Conciliado && item.ContaPagarVinculadaId == request.ContaPagarId) return true;
        if (item.StatusItem != StatusItemConciliacao.Pendente) throw Erro("Este item já foi processado.");
        session.ExigirLeituraAceita();
        if (session.Itens.Any(x => x.Id != itemId && x.ContaPagarVinculadaId == request.ContaPagarId))
            throw Erro("Esta conta já foi vinculada a outro item desta fatura.");
        var conta = await db.ContasPagar
            .SingleOrDefaultAsync(x => x.Id == request.ContaPagarId && x.CartaoId == fatura.CartaoId
                && x.DataVencimento == fatura.DataVencimento
                && (!x.FaturaCartaoId.HasValue || x.FaturaCartaoId == faturaId), ct);
        if (conta is null) throw Erro("Selecione uma conta desta fatura.");
        if (conta.StatusContaId == StatusConta.CanceladaId) throw Erro("Conta cancelada não pode ser conciliada.");
        if (Math.Sign(conta.ValorLiquido) != Math.Sign(item.Valor)) throw Erro("Parcela ou sinal incompatível com o item da fatura.");
        // R2-IMP-19: parcela diferente (lançada 1/1 e parcelada pelo banco, extrato sem parcela) só
        // com confirmação explícita; a parcela registrada na conta não é alterada.
        if ((conta.NumeroParcela != item.NumeroParcela || conta.QuantidadeParcelas != item.QuantidadeParcelas) && !request.AceitarParcelaDivergente)
            throw Erro("Parcela ou sinal incompatível com o item da fatura. Confirme o vínculo com parcelamento diferente para continuar.");
        if (conta.ValorLiquido != request.ValorEsperadoSistema) throw Erro("O valor da conta mudou. Atualize a revisão antes de confirmar.");
        var anterior = conta.ValorLiquido;
        if (anterior != item.Valor)
        {
            if (!request.UsarValorFatura) throw Erro("Confirme o uso do valor da fatura para ajustar esta diferença.");
            if (fatura.Status != StatusFaturaCartao.Aberta || conta.StatusContaId == StatusConta.LiquidadaId)
                throw Erro("Não é permitido ajustar contas liquidadas ou faturas fechadas.");
        }
        conta.VincularFaturaCartao(faturaId);
        session.ConciliarContaPagar(itemId, conta.Id, anterior);
        if (anterior != item.Valor)
        {
            var existentes = await db.RateiosContaGerencial.Where(x => x.ContaPagarId == conta.Id).ToListAsync(ct);
            if (existentes.Count == 0) throw Erro("A conta não possui rateio gerencial. Corrija o cadastro antes de conciliar.");
            var rateios = Ratear(existentes, anterior, item.Valor);
            conta.AjustarValorConciliacaoFatura(item.Valor, rateios);
            await helper.SincronizarRateiosContaAsync(conta, ct);
            // O novo valor da conta chega ao total da fatura pela sincronização na gravação.
        }
        if (request.Reembolso is { } refund && !conta.GrupoReembolsoId.HasValue)
        {
            if (conta.ValorLiquido <= 0 || conta.StatusContaId == StatusConta.CanceladaId)
                throw Erro("Este lançamento não pode gerar reembolso.");
            await reembolsos.CriarReembolsoContaPagarAsync(new CriarReembolsoContaPagarRequest(conta.Id, refund.ParcelarIgual,
                refund.ValorTotal, refund.PagadoresIds, refund.FormaPagamentoId, refund.DataVencimento,
                refund.Descricao, refund.Observacao, refund.Rateios), ct);
        }
        await memoria.AprenderAsync(item, conta, request.Aprender, request.CamposParaAprender, ct);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<RevisaoFaturaResumoResponse>> ListarAsync(Guid faturaId, CancellationToken ct)
        => await db.Conciliacoes.AsNoTracking().Where(x => x.FaturaId == faturaId).OrderByDescending(x => x.CreatedAtUtc)
            .Select(x => new RevisaoFaturaResumoResponse(x.Id, x.NomeArquivo, x.Status.ToString(), x.CreatedAtUtc, x.TotalItens, x.ItensConciliados)).ToListAsync(ct);

    public async Task<RascunhoFaturaResponse?> SalvarRascunhoAsync(Guid faturaId, Guid id, Guid itemId, RascunhoFaturaRequest request, CancellationToken ct)
    {
        var session = await db.Conciliacoes.Include(x => x.Itens).SingleOrDefaultAsync(x => x.Id == id && x.FaturaId == faturaId, ct);
        var item = session?.Itens.SingleOrDefault(x => x.Id == itemId);
        if (item is null) return null;
        if (item.StatusItem != StatusItemConciliacao.Pendente) throw Erro("Item já processado.");
        if (TruncarMicrossegundos(request.AtualizadoEmUtc) != TruncarMicrossegundos(item.UpdatedAtUtc))
            throw new DbUpdateConcurrencyException();
        if (request.Dados.ValueKind != JsonValueKind.Object || request.Dados.GetRawText().Length > 65536)
            throw Erro("Rascunho inválido ou muito grande.");
        session!.SalvarRascunho(itemId, request.Dados.GetRawText());
        await db.SaveChangesAsync(ct);
        var persistedVersion = await db.ItensConciliacao.AsNoTracking().Where(x => x.Id == itemId)
            .Select(x => x.UpdatedAtUtc).SingleAsync(ct);
        return new(persistedVersion);
    }

    /// <summary>Valor do item da revisão e vencimento da fatura, para a prévia de reembolso do MCP.</summary>
    public async Task<(decimal Valor, DateOnly Vencimento)?> ObterItemParaPreviaReembolsoAsync(
        Guid faturaId, Guid conciliacaoId, Guid itemId, CancellationToken ct)
    {
        var item = await db.ItensConciliacao.AsNoTracking()
            .Where(i => i.Id == itemId && i.ConciliacaoId == conciliacaoId)
            .Select(i => new { i.Valor })
            .FirstOrDefaultAsync(ct);
        var vencimento = await db.FaturasCartao.AsNoTracking().Where(f => f.Id == faturaId)
            .Select(f => (DateOnly?)f.DataVencimento).FirstOrDefaultAsync(ct);
        return item is null || vencimento is null ? null : (item.Valor, vencimento.Value);
    }

    public async Task<IReadOnlyList<PreviaReembolsoFaturaResponse>?> PreviaReembolsoAsync(
        Guid faturaId, Guid id, Guid itemId, PreviaReembolsoFaturaRequest request, CancellationToken ct)
    {
        var session = await db.Conciliacoes.AsNoTracking().Include(x => x.Itens)
            .SingleOrDefaultAsync(x => x.Id == id && x.FaturaId == faturaId, ct);
        var item = session?.Itens.SingleOrDefault(x => x.Id == itemId);
        if (item is null) return null;
        if (item.StatusItem != StatusItemConciliacao.Pendente || item.Valor <= 0)
            throw Erro("Este item não pode gerar reembolso.");
        if (request.ValorTotal <= 0 || decimal.Round(request.ValorTotal, 2) != request.ValorTotal
            || request.PagadoresIds is null || request.PagadoresIds.Count == 0 || request.DataVencimento == default)
            throw Erro("Informe valor, pagadores e vencimento válidos para a prévia.");
        var pagadores = request.PagadoresIds.ToArray();
        var idsDistintos = pagadores.Distinct().ToArray();
        var nomes = await db.Pessoas.AsNoTracking().Where(x => idsDistintos.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Nome, ct);
        if (nomes.Count != idsDistintos.Length) throw Erro("Um ou mais pagadores não foram encontrados.");
        var fatura = await db.FaturasCartao.AsNoTracking().SingleAsync(x => x.Id == faturaId, ct);
        DateOnly[] vencimentos = [request.ParcelarIgual ? fatura.DataVencimento : request.DataVencimento];
        if (request.ContaPagarId is { } contaId)
        {
            var conta = await db.ContasPagar.AsNoTracking().SingleOrDefaultAsync(x => x.Id == contaId
                && x.FaturaCartaoId == faturaId && x.CartaoId == fatura.CartaoId, ct);
            if (conta is null || conta.GrupoReembolsoId.HasValue || conta.StatusContaId == StatusConta.CanceladaId
                || conta.ValorLiquido <= 0) throw Erro("Selecione uma conta válida desta fatura sem reembolso existente.");
            if (request.ParcelarIgual)
                vencimentos = conta.GrupoParcelamentoId is { } grupo
                    ? await db.ContasPagar.AsNoTracking().Where(x => x.GrupoParcelamentoId == grupo)
                        .OrderBy(x => x.NumeroParcela).Select(x => x.DataVencimento).ToArrayAsync(ct)
                    : [conta.DataVencimento];
        }
        var valoresPagadores = ParcelamentoHelper.Distribuir(request.ValorTotal, pagadores.Length).ToArray();
        var resultado = new List<PreviaReembolsoFaturaResponse>();
        for (var i = 0; i < pagadores.Length; i++)
        {
            var valores = ParcelamentoHelper.Distribuir(valoresPagadores[i], vencimentos.Length).ToArray();
            if (valores.Any(x => x <= 0)) throw Erro("O valor é insuficiente para dividir entre os pagadores e parcelas.");
            for (var j = 0; j < vencimentos.Length; j++)
                resultado.Add(new(pagadores[i], nomes[pagadores[i]], j + 1, vencimentos.Length, valores[j], vencimentos[j]));
        }
        return resultado;
    }

    /// <summary>
    /// Grava vários rascunhos numa só requisição (R2-IMP-06). O resultado é por item: versão
    /// desatualizada ou item já processado não impedem a gravação dos demais.
    /// </summary>
    public async Task<SalvarRascunhosFaturaResponse?> SalvarRascunhosAsync(Guid faturaId, Guid id, SalvarRascunhosFaturaRequest request, CancellationToken ct)
    {
        if (request.Itens is null || request.Itens.Count == 0) throw Erro("Nenhum rascunho para salvar.");
        if (request.Itens.Count > ConciliacaoFaturaLoteAppService.MaximoItens)
            throw Erro($"Envie no máximo {ConciliacaoFaturaLoteAppService.MaximoItens} rascunhos por chamada.");
        if (request.Itens.Select(x => x.ItemId).Distinct().Count() != request.Itens.Count) throw Erro("Há itens repetidos nos rascunhos.");
        var session = await db.Conciliacoes.Include(x => x.Itens).SingleOrDefaultAsync(x => x.Id == id && x.FaturaId == faturaId, ct);
        if (session is null) return null;
        var itens = session.Itens.ToDictionary(x => x.Id);
        var resultados = new ResultadoRascunhoLoteResponse?[request.Itens.Count];
        var gravados = new List<(int Indice, Guid ItemId)>();
        for (var i = 0; i < request.Itens.Count; i++)
        {
            var rascunho = request.Itens[i];
            if (!itens.TryGetValue(rascunho.ItemId, out var item))
                resultados[i] = new(rascunho.ItemId, false, null, "Item não encontrado nesta revisão.");
            else if (item.StatusItem != StatusItemConciliacao.Pendente)
                resultados[i] = new(rascunho.ItemId, false, item.UpdatedAtUtc, "Item já processado.");
            else if (TruncarMicrossegundos(rascunho.AtualizadoEmUtc) != TruncarMicrossegundos(item.UpdatedAtUtc))
                resultados[i] = new(rascunho.ItemId, false, item.UpdatedAtUtc, "O item foi alterado por outra operação. Recarregue a revisão.", Conflito: true);
            else if (rascunho.Dados.ValueKind != JsonValueKind.Object || rascunho.Dados.GetRawText().Length > 65536)
                resultados[i] = new(rascunho.ItemId, false, item.UpdatedAtUtc, "Rascunho inválido ou muito grande.");
            else
            {
                session.SalvarRascunho(rascunho.ItemId, rascunho.Dados.GetRawText());
                gravados.Add((i, rascunho.ItemId));
            }
        }

        if (gravados.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            var ids = gravados.Select(x => x.ItemId).ToArray();
            var versoes = await db.ItensConciliacao.AsNoTracking().Where(x => ids.Contains(x.Id))
                .Select(x => new { x.Id, x.UpdatedAtUtc }).ToDictionaryAsync(x => x.Id, x => x.UpdatedAtUtc, ct);
            foreach (var (indice, itemId) in gravados) resultados[indice] = new(itemId, true, versoes[itemId]);
        }

        return new(resultados.Select(x => x!).ToArray());
    }

    /// <summary>Aceite explícito da leitura parcial; sem ele vincular e criar são recusados.</summary>
    public async Task<bool> AceitarLeituraParcialAsync(Guid faturaId, Guid id, DateTime agoraUtc, CancellationToken ct)
    {
        var session = await db.Conciliacoes.SingleOrDefaultAsync(x => x.Id == id && x.FaturaId == faturaId, ct);
        if (session is null) return false;
        session.AceitarLeituraParcial(agoraUtc);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public Task<bool> IgnorarAsync(Guid faturaId, Guid id, Guid itemId, CancellationToken ct)
    {
        // R2-IMP-06: antes gravava fora de transação; duas requisições na mesma sessão viravam 409.
        var contexto = new ContextoSessaoFatura(db, faturaId, id);
        return contexto.ExecutarAsync(atomic, () => IgnorarCoreAsync(contexto, itemId, ct), ct);
    }

    internal async Task<bool> IgnorarCoreAsync(ContextoSessaoFatura contexto, Guid itemId, CancellationToken ct)
    {
        if (!await contexto.CarregarAsync(ct)) return false;
        var session = contexto.Sessao!;
        var item = session.Itens.SingleOrDefault(x => x.Id == itemId);
        if (item is null) return false;
        if (item.StatusItem == StatusItemConciliacao.Ignorado) return true;
        if (item.StatusItem != StatusItemConciliacao.Pendente) throw Erro("Não é possível ignorar um item já conciliado.");
        session.IgnorarItem(itemId);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private static readonly Regex ParcelaRegex = new(@"\s*parcela\s+\d+\s+de\s+\d+\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ParcelaNumericaRegex = new(@"[\s\-–]+0*(\d{1,2})/0*(\d{1,3})\s*$", RegexOptions.Compiled);

    internal static string LimparDescricaoParcela(string descricao) => ParcelaRegex.Replace(descricao, "").Trim();

    /// <summary>
    /// Tira da descrição o sufixo de parcela em qualquer formato dos bancos (R2-IMP-10): "parcela N de
    /// M", "Parcela N/M", "Pc. N/M" e, quando confere com a parcela do item, o "NN/MM" solto do Bradesco.
    /// </summary>
    internal static string LimparDescricaoParcela(string descricao, int numeroParcela, int quantidadeParcelas)
    {
        var limpa = EstabelecimentoKey.SufixoParcelaNomeado().Replace(LimparDescricaoParcela(descricao), "").Trim();
        if (quantidadeParcelas <= 1) return limpa;
        var match = ParcelaNumericaRegex.Match(limpa);
        return match.Success && int.Parse(match.Groups[1].Value) == numeroParcela && int.Parse(match.Groups[2].Value) == quantidadeParcelas
            ? limpa[..match.Index].Trim()
            : limpa;
    }

    private static CompraComparavel Comparavel(ContaPagar c) => new(c.Id, c.DataCompra ?? c.DataEmissao, c.Descricao, c.ValorLiquido, c.NumeroParcela, c.QuantidadeParcelas);
    private static DateTime TruncarMicrossegundos(DateTime dt) => new(dt.Ticks - dt.Ticks % 10, dt.Kind);
    private static Exception Erro(string message) => ValidationExceptionFactory.Create("Conciliacao", message);

    private static IReadOnlyCollection<RateioPlano> Ratear(IReadOnlyCollection<RateioContaGerencial> rateios, decimal anterior, decimal novo)
    {
        var ordered = rateios.OrderByDescending(x => Math.Abs(x.Valor)).ThenBy(x => x.ContaGerencialId).ToArray();
        var valores = ordered.Select(x => decimal.Truncate(x.Valor / anterior * novo * 100) / 100).ToArray();
        var restante = novo - valores.Sum();
        var centavo = Math.Sign(restante) * 0.01m;
        for (var i = 0; restante != 0; i = (i + 1) % valores.Length) { valores[i] += centavo; restante -= centavo; }
        return ordered.Select((r, i) => (r.ContaGerencialId, Valor: valores[i])).Where(r => r.Valor != 0).Select(r => RateioPlano.CreateSigned(r.ContaGerencialId, r.Valor)).ToArray();
    }
}
