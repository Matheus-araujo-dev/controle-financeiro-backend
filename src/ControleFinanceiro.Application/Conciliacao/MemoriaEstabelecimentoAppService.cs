using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Conciliacao;

/// <summary>
/// Preenchimento sugerido para os itens da fatura sem o usuário pedir (R2-IMP-07): memória do
/// estabelecimento neste cartão, depois memória em outro cartão do mesmo workspace, depois o histórico
/// de contas a pagar do mesmo estabelecimento. O que sobrar vai para o modelo de linguagem
/// (<see cref="ConciliacaoSugestaoService"/>).
/// </summary>
public sealed class MemoriaEstabelecimentoAppService(IAppDbContext db, IClock clock)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Confiança da memória confirmada em outro cartão: mesma loja, outro contexto.</summary>
    internal const double ConfiancaOutroCartao = 0.8;

    /// <summary>Janela e teto do histórico consultado (uma consulta, sem coluna dedicada).</summary>
    internal const int MesesDeHistorico = 24;
    internal const int MaximoContasHistorico = 4000;
    internal const int ContasPorEstabelecimento = 12;

    /// <summary>Preferências por chave do estabelecimento (<see cref="EstabelecimentoKey.Normalizar"/>).</summary>
    public async Task<IReadOnlyDictionary<string, PreferenciasFaturaResponse>> ConsultarAsync(
        Guid cartaoId, IEnumerable<string> descricoes, CancellationToken ct, bool incluirHistorico = true)
    {
        // Chave nova → chave antiga da mesma descrição (memórias gravadas antes da rodada 2).
        var legado = new Dictionary<string, string>();
        foreach (var descricao in descricoes)
        {
            var chave = EstabelecimentoKey.Normalizar(descricao);
            if (chave.Length > 0) legado.TryAdd(chave, EstabelecimentoKey.NormalizarLegado(descricao));
        }

        if (legado.Count == 0) return new Dictionary<string, PreferenciasFaturaResponse>();

        var procuradas = legado.Keys.Concat(legado.Values).Distinct().ToArray();
        // O filtro de tenant limita ao workspace; o cartão não entra no filtro para permitir o
        // aproveitamento entre cartões da mesma família.
        var memorias = await db.MemoriasEstabelecimento.AsNoTracking()
            .Where(x => procuradas.Contains(x.Chave))
            .Select(x => new { x.CartaoId, x.Chave, x.PreferenciasJson, x.Confirmacoes, x.UpdatedAtUtc })
            .ToListAsync(ct);

        var resultado = new Dictionary<string, PreferenciasFaturaResponse>();
        foreach (var (chave, chaveLegada) in legado)
        {
            var melhor = memorias
                .Where(m => m.Chave == chave || m.Chave == chaveLegada)
                .OrderByDescending(m => m.CartaoId == cartaoId)
                .ThenByDescending(m => m.Chave == chave)
                .ThenByDescending(m => m.Confirmacoes)
                .ThenByDescending(m => m.UpdatedAtUtc)
                .FirstOrDefault();
            if (melhor is null) continue;

            var preferencias = JsonSerializer.Deserialize<PreferenciasFaturaResponse>(melhor.PreferenciasJson, JsonOptions)!;
            resultado[chave] = melhor.CartaoId == cartaoId
                ? preferencias with { Origem = OrigemSugestaoFatura.Memoria, Confianca = 1 }
                // Outro cartão costuma ser de outra pessoa: pagador e reembolso não são aproveitados.
                : preferencias with
                {
                    PagadorId = null, PagadoresAdicionaisIds = null, GerarReembolso = null, ReembolsoPagadoresIds = null,
                    ReembolsoFormaPagamentoId = null, ReembolsoRateios = null,
                    Origem = OrigemSugestaoFatura.Memoria, Confianca = ConfiancaOutroCartao
                };
        }

        if (incluirHistorico)
        {
            var semMemoria = legado.Keys.Where(k => !resultado.ContainsKey(k)).ToHashSet();
            foreach (var (chave, preferencias) in await ConsultarHistoricoAsync(semMemoria, ct))
                resultado[chave] = preferencias;
        }

        return resultado;
    }

    /// <summary>
    /// Moda de recebedor, pagador e conta gerencial nas contas a pagar recentes do workspace cuja
    /// descrição tem a mesma chave de estabelecimento. Duas consultas no total, limitadas por janela
    /// e teto; a chave é calculada em memória (sem coluna dedicada nem backfill).
    /// </summary>
    internal async Task<IReadOnlyDictionary<string, PreferenciasFaturaResponse>> ConsultarHistoricoAsync(
        IReadOnlySet<string> chaves, CancellationToken ct)
    {
        var resultado = new Dictionary<string, PreferenciasFaturaResponse>();
        if (chaves.Count == 0) return resultado;

        var desde = DataReferencia.Hoje(clock).AddMonths(-MesesDeHistorico);
        var recentes = await db.ContasPagar.AsNoTracking()
            .Where(x => x.StatusContaId != StatusConta.CanceladaId && x.DataEmissao >= desde)
            .OrderByDescending(x => x.DataEmissao).ThenByDescending(x => x.Id)
            .Select(x => new { x.Id, x.Descricao, x.RecebedorId, x.PagadorId })
            .Take(MaximoContasHistorico)
            .ToListAsync(ct);

        var porChave = recentes
            .Select(x => (Conta: x, Chave: EstabelecimentoKey.Normalizar(x.Descricao)))
            .Where(x => chaves.Contains(x.Chave))
            .GroupBy(x => x.Chave)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Conta).Take(ContasPorEstabelecimento).ToArray());
        if (porChave.Count == 0) return resultado;

        var ids = porChave.Values.SelectMany(x => x).Select(x => x.Id).ToArray();
        var rateios = await db.RateiosContaGerencial.AsNoTracking()
            .Where(x => x.ContaPagarId.HasValue && ids.Contains(x.ContaPagarId.Value))
            .Select(x => new { ContaPagarId = x.ContaPagarId!.Value, x.ContaGerencialId, x.Valor })
            .ToListAsync(ct);
        // Conta gerencial principal de cada conta: a de maior valor no rateio.
        var principal = rateios.GroupBy(x => x.ContaPagarId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(r => Math.Abs(r.Valor)).ThenBy(r => r.ContaGerencialId).First().ContaGerencialId);

        foreach (var (chave, contas) in porChave)
        {
            var categorias = contas.Where(c => principal.ContainsKey(c.Id)).Select(c => principal[c.Id]).ToArray();
            var categoria = Moda(categorias);
            var recebedor = Moda(contas.Select(c => c.RecebedorId).ToArray());
            var pagador = Moda(contas.Where(c => c.PagadorId.HasValue).Select(c => c.PagadorId!.Value).ToArray());
            if (categoria is null && recebedor is null) continue;

            // Uma ocorrência só é indício fraco; várias ocorrências concordantes aproximam de 0,9.
            var concordancia = categoria is null ? 0d : (double)categoria.Value.Ocorrencias / categorias.Length;
            var confianca = Math.Round(Math.Min(0.9, 0.5 + 0.1 * Math.Min(contas.Length, 3) + 0.1 * concordancia), 2);
            resultado[chave] = new PreferenciasFaturaResponse(
                Descricao: null,
                PagadorId: pagador?.Valor,
                RecebedorId: recebedor?.Valor,
                Rateios: categoria is null ? null : [new RateioMemoriaResponse(categoria.Value.Valor, 1m)],
                EhRecorrente: null, GerarReembolso: null, ReembolsoPagadoresIds: null,
                Origem: OrigemSugestaoFatura.Historico, Confianca: confianca);
        }

        return resultado;
    }

    private static (Guid Valor, int Ocorrencias)? Moda(IReadOnlyList<Guid> valores)
    {
        if (valores.Count == 0) return null;
        // Empate: fica o que aparece primeiro, isto é, o mais recente.
        return valores.Select((valor, indice) => (valor, indice))
            .GroupBy(x => x.valor)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Min(x => x.indice))
            .Select(g => (g.Key, g.Count()))
            .First();
    }

    public async Task AprenderAsync(ItemConciliacao item, ContaPagar conta, bool aprender, IReadOnlyList<string>? campos, CancellationToken ct, string? descricaoPreferida = null)
    {
        if (!aprender || campos is { Count: 0 } || !conta.CartaoId.HasValue) return;
        var key = EstabelecimentoKey.Normalizar(item.Descricao);
        if (key.Length == 0) return;
        var rateios = conta.Rateios.Count > 0 ? conta.Rateios.ToList()
            : await db.RateiosContaGerencial.AsNoTracking().Where(x => x.ContaPagarId == conta.Id).ToListAsync(ct);
        var reembolsos = conta.GrupoReembolsoId.HasValue
            ? await db.ContasReceber.AsNoTracking().Where(x => x.GrupoReembolsoId == conta.GrupoReembolsoId && x.StatusContaId != StatusConta.CanceladaId)
                .OrderBy(x => x.DataVencimento).ThenBy(x => x.Id)
                .Select(x => new { x.Id, x.PagadorId, x.FormaPagamentoId, x.ValorOriginal }).ToListAsync(ct) : [];
        var pagadores = reembolsos.Select(x => x.PagadorId).Distinct().ToArray();
        // R2-IMP-09: forma de pagamento e rateio de receita do reembolso também são lembrados.
        IReadOnlyList<RateioMemoriaResponse> reembolsoRateios = [];
        if (reembolsos.Count > 0)
        {
            var primeira = reembolsos[0];
            var rateiosReceita = await db.RateiosContaGerencial.AsNoTracking().Where(x => x.ContaReceberId == primeira.Id)
                .Select(x => new { x.ContaGerencialId, x.Valor }).ToListAsync(ct);
            var totalReceita = rateiosReceita.Sum(x => x.Valor);
            if (totalReceita != 0)
                reembolsoRateios = rateiosReceita.Select(r => new RateioMemoriaResponse(r.ContaGerencialId, r.Valor / totalReceita)).ToArray();
        }
        var coPagadores = conta.GrupoPagadoresId.HasValue
            ? await db.ContasPagar.AsNoTracking()
                .Where(x => x.GrupoPagadoresId == conta.GrupoPagadoresId && x.PagadorId != conta.PagadorId && x.StatusContaId != StatusConta.CanceladaId)
                .Select(x => x.PagadorId).Distinct().ToArrayAsync(ct) : [];
        var valores = new Dictionary<string, string>
        {
            ["descricao"] = JsonSerializer.Serialize(descricaoPreferida ?? conta.Descricao, JsonOptions),
            ["pagadorId"] = JsonSerializer.Serialize(conta.PagadorId, JsonOptions),
            ["recebedorId"] = JsonSerializer.Serialize(conta.RecebedorId, JsonOptions),
            ["rateios"] = JsonSerializer.Serialize(rateios.Select(r => new RateioMemoriaResponse(r.ContaGerencialId, r.Valor / conta.ValorLiquido)), JsonOptions),
            ["ehRecorrente"] = JsonSerializer.Serialize(conta.EhRecorrente, JsonOptions),
            ["gerarReembolso"] = JsonSerializer.Serialize(conta.GrupoReembolsoId.HasValue, JsonOptions),
            ["reembolsoPagadoresIds"] = JsonSerializer.Serialize(pagadores, JsonOptions),
            ["pagadoresAdicionaisIds"] = JsonSerializer.Serialize(coPagadores, JsonOptions)
        };
        if (reembolsos.Count > 0)
        {
            valores["reembolsoFormaPagamentoId"] = JsonSerializer.Serialize(reembolsos[0].FormaPagamentoId, JsonOptions);
            if (reembolsoRateios.Count > 0) valores["reembolsoRateios"] = JsonSerializer.Serialize(reembolsoRateios, JsonOptions);
        }
        if (campos is not null)
        {
            // Os detalhes do reembolso acompanham a decisão de lembrar o reembolso.
            var lembrarReembolso = campos.Contains("gerarReembolso") || campos.Contains("reembolsoPagadoresIds");
            valores = valores.Where(x => campos.Contains(x.Key) || (lembrarReembolso && x.Key.StartsWith("reembolso", StringComparison.Ordinal)))
                .ToDictionary(x => x.Key, x => x.Value);
            if (valores.Count == 0) return;
        }
        var chaveLegada = EstabelecimentoKey.NormalizarLegado(item.Descricao);
        var existentes = await db.MemoriasEstabelecimento
            .Where(x => x.CartaoId == conta.CartaoId && (x.Chave == key || x.Chave == chaveLegada)).ToListAsync(ct);
        var memoria = existentes.FirstOrDefault(x => x.Chave == key);
        if (memoria is null)
        {
            // Memória gravada com a chave antiga passa para a chave nova na primeira confirmação.
            memoria = existentes.FirstOrDefault();
            if (memoria is not null) memoria.RenomearChave(key);
            else { memoria = MemoriaEstabelecimento.Criar(conta.CartaoId.Value, key); db.MemoriasEstabelecimento.Add(memoria); }
        }
        memoria.AplicarDecisao(valores);
    }
}
