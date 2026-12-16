using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Conciliacao;

/// <summary>
/// Confirmação da revisão de fatura numa operação de servidor, usada pela tela e pelo MCP
/// (<c>processar_revisao_fatura</c>). Antes a tela orquestrava blocos de lote, o aceite da leitura
/// parcial e a releitura da sessão; agora a regra fica aqui:
/// <list type="bullet">
/// <item>leitura parcial (soma dos itens diferente do total do documento) só é confirmada com aceite;</item>
/// <item>os itens vão em blocos de <see cref="ConciliacaoFaturaLoteAppService.MaximoItens"/>, cada item na própria transação;</item>
/// </list>
/// </summary>
public sealed class RevisaoFaturaAppService(IAppDbContext db, ConciliacaoFaturaAppService conciliacao,
    ConciliacaoFaturaLoteAppService lote, IClock clock)
{
    public const string MensagemLeituraParcial =
        "A leitura da fatura ficou parcial (a soma dos itens não fecha com o total do documento). Confira e aceite a leitura parcial antes de confirmar.";

    public async Task<ProcessarRevisaoFaturaResponse?> ProcessarAsync(Guid faturaId, Guid id, ProcessarRevisaoFaturaRequest request, CancellationToken ct)
    {
        if (request.Itens is null || request.Itens.Count == 0) throw Erro("Nenhum item para processar.");
        if (request.Itens.Select(x => x.ItemId).Distinct().Count() != request.Itens.Count) throw Erro("Há itens repetidos na revisão.");

        var sessao = await db.Conciliacoes.AsNoTracking().Include(x => x.Itens)
            .SingleOrDefaultAsync(x => x.Id == id && x.FaturaId == faturaId, ct);
        if (sessao is null) return null;

        var leituraPendente = sessao.LeituraParcial && !sessao.LeituraParcialAceitaEmUtc.HasValue;
        if (leituraPendente && !request.AceitarLeituraParcial) throw Erro(MensagemLeituraParcial);

        if (leituraPendente)
            await conciliacao.AceitarLeituraParcialAsync(faturaId, id, clock.UtcNow, ct);

        var resultados = new List<ResultadoItemLoteFaturaResponse>(request.Itens.Count);
        ConciliacaoFaturaResponse? final = null;
        foreach (var bloco in request.Itens.Chunk(ConciliacaoFaturaLoteAppService.MaximoItens))
        {
            var resposta = await lote.ProcessarAsync(faturaId, id, new ProcessarLoteFaturaRequest(bloco), ct);
            if (resposta is null) return null;
            resultados.AddRange(resposta.Resultados);
            final = resposta.Sessao;
        }

        return Montar(resultados, final!);
    }

    private static ProcessarRevisaoFaturaResponse Montar(IReadOnlyList<ResultadoItemLoteFaturaResponse> resultados, ConciliacaoFaturaResponse sessao) =>
        new(resultados.Count, resultados.Count(x => x.Ok), resultados.Count(x => !x.Ok),
            sessao.Itens.All(x => x.Status != StatusItemConciliacao.Pendente.ToString()), resultados, sessao);

    private static Exception Erro(string message) => ValidationExceptionFactory.Create("Conciliacao", message);
}
