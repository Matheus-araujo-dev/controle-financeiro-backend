using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.Participantes;
using ControleFinanceiro.Application.Financeiro.Reembolsos;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.Reembolsos;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Conciliacao;

public sealed class CriarItemFaturaAppService(IAppDbContext db, IAtomicOperation atomic, ContaPagarSharedHelper helper,
    IContaPagarRecorrenciaService recorrencias, IReembolsoAppService reembolsos, MemoriaEstabelecimentoAppService memoria,
    IClock clock, ParticipantesContaHelper participantes)
{
    public Task<bool> CriarAsync(Guid faturaId, Guid sessionId, Guid itemId, CriarItemFaturaRequest request, CancellationToken ct)
        => CriarAsync(new ContextoSessaoFatura(db, faturaId, sessionId), itemId, request, ct);

    internal async Task<bool> CriarAsync(ContextoSessaoFatura contexto, Guid itemId, CriarItemFaturaRequest request, CancellationToken ct)
    {
        var (faturaId, sessionId) = (contexto.FaturaId, contexto.SessaoId);
        try
        {
            return await CriarCoreAsync(contexto, itemId, request, ct);
        }
        catch (DbUpdateException ex) when (ViolacaoDeUnicidade.Eh(ex))
        {
            // INT-38: a transação foi revertida. Só é sucesso se outra requisição já conciliou este
            // item (duplo clique); qualquer outra colisão de unicidade é um erro real.
            var conciliado = await db.ItensConciliacao.AsNoTracking()
                .AnyAsync(x => x.Id == itemId && x.ConciliacaoId == sessionId && x.StatusItem == StatusItemConciliacao.Conciliado, ct);
            if (conciliado) return true;
            throw Erro("Já existe uma conta com os mesmos dados deste item. Use o vínculo com o lançamento existente.");
        }
    }

    private Task<bool> CriarCoreAsync(ContextoSessaoFatura contexto, Guid itemId, CriarItemFaturaRequest request, CancellationToken ct)
        => contexto.ExecutarAsync(atomic, async () =>
        {
            if (!await contexto.CarregarAsync(ct)) return false;
            var session = contexto.Sessao!;
            var fatura = contexto.Fatura!;
            var faturaId = contexto.FaturaId;
            var item = session.Itens.SingleOrDefault(x => x.Id == itemId);
            if (item is null) return false;
            if (item.StatusItem == StatusItemConciliacao.Conciliado) return true;
            if (item.StatusItem != StatusItemConciliacao.Pendente) throw Erro("Este item já foi processado.");
            session.ExigirLeituraAceita();
            if (fatura.Status != StatusFaturaCartao.Aberta) throw Erro("Reabra a fatura antes de incluir lançamentos.");
            if (string.IsNullOrWhiteSpace(request.Descricao) || request.Descricao.Length > 200)
                throw Erro("Informe uma descrição com até 200 caracteres.");
            if (request.Rateios is null || request.Rateios.Count == 0 || request.Rateios.Sum(x => x.Valor) != item.Valor)
                throw Erro("Os rateios devem fechar o valor da parcela na fatura.");
            var chave = $"{fatura.CartaoId}|{item.ChaveOrigem}";
            var jaImportada = await db.ContasPagar.AnyAsync(x => x.CartaoId == fatura.CartaoId && x.ChaveSerieImportacaoCartao == chave, ct);
            var jaConciliada = await (from i in db.ItensConciliacao
                join s in db.Conciliacoes on i.ConciliacaoId equals s.Id
                where s.FaturaId == faturaId && i.ChaveOrigem == item.ChaveOrigem && i.ContaPagarVinculadaId != null
                select i.Id).AnyAsync(ct);
            if (jaImportada || jaConciliada) throw Erro("Este item já possui uma conta. Use o vínculo com o lançamento existente.");

            var responsaveisIds = new[] { request.PagadorId ?? Guid.Empty }
                .Concat(request.PagadoresAdicionaisIds ?? []).Where(x => x != Guid.Empty).Distinct().ToArray();
            if (responsaveisIds.Length == 0) throw Erro("Informe ao menos um pagador.");

            var contextoCartao = await helper.ValidarCriacaoOuAtualizacaoAsync(item.Data, request.RecebedorId, responsaveisIds[0],
                request.FormaPagamentoId, fatura.CartaoId, null, null, item.QuantidadeParcelas, request.Rateios, ct, item.Data, faturaImportacaoId: faturaId);
            helper.ValidarRecorrencia(item.Data, request.Recorrencia, item.QuantidadeParcelas);
            if (item.Valor < 0 && (request.Recorrencia is not null || request.Reembolso is not null))
                throw Erro("Créditos de estorno não geram recorrência nem reembolso.");

            if (responsaveisIds.Length > 1)
            {
                // R2-IMP-06: os pagadores adicionais vêm numa consulta só (era uma por pagador).
                var adicionaisIds = responsaveisIds.Skip(1).ToArray();
                var adicionais = await db.Pessoas.AsNoTracking().Where(x => adicionaisIds.Contains(x.Id))
                    .Select(x => new { x.Id, x.Nome, x.Ativo, x.EhPagador }).ToDictionaryAsync(x => x.Id, ct);
                foreach (var id in adicionaisIds)
                {
                    if (!adicionais.TryGetValue(id, out var resp)) throw Erro("Pagador não encontrado.");
                    if (!resp.Ativo) throw Erro($"A pessoa '{resp.Nome}' está inativa e não pode ser usada em lançamentos. Reative-a no cadastro ou escolha outra pessoa.");
                    if (!resp.EhPagador) throw Erro($"A pessoa '{resp.Nome}' não está marcada como pagador.");
                }
            }

            var template = new CriarContaPagarRequest(null, null, item.Data, responsaveisIds[0], request.RecebedorId,
                fatura.DataVencimento, request.FormaPagamentoId, fatura.CartaoId, null, null, item.Valor, 0, 0, 0,
                item.QuantidadeParcelas, request.Descricao, request.Observacao, request.Rateios, request.Recorrencia, item.Data);
            var regra = request.Recorrencia is null ? null : helper.CriarRegraRecorrencia(template, request.Recorrencia);
            if (regra is not null) db.RegrasRecorrencia.Add(regra);

            var baseRateios = request.Rateios.Select(x => RateioPlano.CreateSigned(x.ContaGerencialId, x.Valor)).ToArray();
            // Conta única: uma série de parcelas no primeiro pagador e as cotas de cada participante.
            var contaUnica = ParticipantesContaHelper.EhContaUnica(request.ModoDivisao, responsaveisIds.Length);
            var contasPorPessoa = responsaveisIds.Length > 1 && !contaUnica;
            var grupoResponsaveisId = contasPorPessoa ? Guid.NewGuid() : (Guid?)null;
            // INT-38: valores informados têm de fechar o valor do item, com o mesmo sinal.
            var valoresPorPagador = ContaPagarCriacaoService.ValoresPorPagador(request.ValoresPorPagador, item.Valor, responsaveisIds.Length);
            var cotas = contaUnica
                ? ParticipantesContaHelper.DefinirCotas(responsaveisIds, valoresPorPagador, item.Valor, item.Valor)
                : null;

            ContaPagar? conta = null;
            var todasContas = new List<ContaPagar>();
            for (var i = 0; i < (contaUnica ? 1 : responsaveisIds.Length); i++)
            {
                var valorResp = contasPorPessoa ? valoresPorPagador[i] : item.Valor;
                var rateiosResp = contasPorPessoa
                    ? ParcelamentoHelper.DistribuirRateios(baseRateios, valorResp, item.Valor).ToArray()
                    : baseRateios;

                var contas = ContaPagar.CriarParcelasCartaoImportadas(item.Data, responsaveisIds[i],
                    request.RecebedorId, request.FormaPagamentoId, fatura.CartaoId, valorResp,
                    item.NumeroParcela, item.QuantidadeParcelas, request.Descricao, request.Observacao,
                    regra is not null, regra?.Id, rateiosResp,
                    fatura.DataVencimento, item.Data, contextoCartao.Cartao?.DiaVencimentoFatura).ToArray();

                if (grupoResponsaveisId.HasValue)
                    foreach (var c in contas) c.DefinirGrupoPagadores(grupoResponsaveisId.Value);

                conta ??= contas[0];
                todasContas.AddRange(contas);
            }

            // Todas as contas desta parcela (uma por pagador) pertencem à fatura conciliada.
            foreach (var parcelaDaFatura in todasContas.Where(x => x.NumeroParcela == item.NumeroParcela))
                parcelaDaFatura.VincularFaturaCartao(faturaId);
            foreach (var parcela in todasContas)
            {
                var pagadorSuffix = parcela.PagadorId == conta!.PagadorId ? "" : $"|pagador:{parcela.PagadorId}";
                parcela.DefinirChaveSerieImportacaoCartao(parcela.NumeroParcela == item.NumeroParcela
                    ? $"{chave}{pagadorSuffix}"
                    : $"{chave}|parcela:{parcela.NumeroParcela}{pagadorSuffix}");
            }
            db.ContasPagar.AddRange(todasContas); db.RateiosContaGerencial.AddRange(todasContas.SelectMany(x => x.Rateios));
            if (cotas is not null) participantes.AdicionarContasPagar(todasContas, cotas);
            session.ConciliarContaPagar(itemId, conta!.Id, null);
            await db.SaveChangesAsync(ct);
            if (regra is not null)
            {
                var horizonte = await ControleFinanceiro.Application.Financeiro.Recorrencias.HorizonteRecorrencia
                    .LimiteDaFamiliaAsync(db, DataReferencia.Hoje(clock), ct);
                await recorrencias.GerarPorRegraAsync(regra, horizonte, ct);
            }
            if (request.Reembolso is { } refund)
            {
                await reembolsos.CriarReembolsoContaPagarAsync(new CriarReembolsoContaPagarRequest(conta.Id, refund.ParcelarIgual,
                    refund.ValorTotal, refund.PagadoresIds, refund.FormaPagamentoId, refund.DataVencimento, refund.Descricao,
                    refund.Observacao, refund.Rateios), ct);
            }
            await memoria.AprenderAsync(item, conta, request.Aprender, request.CamposParaAprender, ct, request.Descricao);
            // INT-15: o total da fatura já foi recalculado a partir de todos os itens na gravação das contas.
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    private static Exception Erro(string message) => ValidationExceptionFactory.Create("Conciliacao", message);
}
