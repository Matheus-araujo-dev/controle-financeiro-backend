using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Faturas;
using ControleFinanceiro.Application.ImportacoesWhatsapp;
using ControleFinanceiro.Domain.Cadastros.ContasGerenciais;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.ImportacoesWhatsapp;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Application.Dashboard;

/// <summary>Shared DB query helpers injected into all focused dashboard services.</summary>
public sealed class DashboardDbHelpers(
    IAppDbContext dbContext,
    ICurrentUser currentUser,
    ILogger<DashboardDbHelpers> logger)
{
    /// <summary>
    /// Contas a pagar que entram em somas, séries e projeções de dashboard: a compra de cartão é
    /// contada pelos itens e a conta consolidada da fatura fica de fora (<see cref="DespesaCartao"/>).
    /// </summary>
    internal IQueryable<ContaPagar> ContasPagarSemDuplicarFatura() =>
        dbContext.ContasPagar.AsNoTracking().SemContaConsolidadaDeFatura();

    internal Task<decimal> CalcularSaldoRealizadoAteAsync(DateOnly dataLimite, CancellationToken cancellationToken)
        => CalcularSaldoRealizadoAteAsync(dataLimite, null, cancellationToken);

    internal async Task<decimal> CalcularSaldoRealizadoAteAsync(DateOnly dataLimite, IReadOnlyCollection<Guid>? contaBancariaIds, CancellationToken cancellationToken)
    {
        var contasQuery = dbContext.ContasBancarias.AsNoTracking().Where(c => c.Ativo);
        if (contaBancariaIds is { Count: > 0 })
            contasQuery = contasQuery.Where(c => contaBancariaIds.Contains(c.Id));

        var saldoInicialContas = await contasQuery
            .SumAsync(c => (decimal?)c.SaldoInicial, cancellationToken) ?? 0m;

        var movQuery =
            from m in dbContext.MovimentacoesFinanceiras.AsNoTracking()
            join c in contasQuery on m.ContaBancariaId equals c.Id
            where m.Natureza == NaturezaMovimentacao.Realizada
               && m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId
               && m.DataMovimentacao <= dataLimite
               && m.DataMovimentacao >= c.DataSaldoInicial
            select m;

        var movimentos = await movQuery
            .GroupBy(_ => 1)
            .Select(g => new
            {
                TotalEntradas = g.Sum(m => m.Tipo == TipoMovimentacao.Entrada ? m.Valor : 0),
                TotalSaidas = g.Sum(m => m.Tipo == TipoMovimentacao.Saida ? m.Valor : 0)
            })
            .FirstOrDefaultAsync(cancellationToken);

        return decimal.Round(
            saldoInicialContas + (movimentos?.TotalEntradas ?? 0) - (movimentos?.TotalSaidas ?? 0),
            2, MidpointRounding.AwayFromZero);
    }

    internal async Task<IReadOnlyDictionary<Guid, string>> CarregarPessoasAsync(CancellationToken cancellationToken) =>
        await dbContext.Pessoas.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Nome, cancellationToken);

    internal async Task<IReadOnlyDictionary<Guid, string>> CarregarPessoasAsync(
        IReadOnlyCollection<Guid> pessoaIds, CancellationToken cancellationToken)
    {
        if (pessoaIds.Count == 0) return new Dictionary<Guid, string>();
        return await dbContext.Pessoas.AsNoTracking()
            .Where(p => pessoaIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Nome, cancellationToken);
    }

    internal async Task<IReadOnlyDictionary<Guid, ContaGerencialInfo>> CarregarContasGerenciaisAsync(CancellationToken cancellationToken) =>
        await dbContext.ContasGerenciais
            .AsNoTracking()
            .ToDictionaryAsync(c => c.Id, c => new ContaGerencialInfo(c.Codigo, c.Descricao, c.Tipo), cancellationToken);

    internal async Task<(Dictionary<Guid, Guid?> PorContaPagar, Dictionary<Guid, Guid?> PorContaReceber)> CarregarRateioPrincipalAsync(
        IReadOnlyCollection<Guid> contasPagarIds,
        IReadOnlyCollection<Guid> contasReceberIds,
        CancellationToken cancellationToken)
    {
        if (contasPagarIds.Count == 0 && contasReceberIds.Count == 0)
            return ([], []);

        var rateios = await dbContext.RateiosContaGerencial
            .AsNoTracking()
            .Where(r =>
                (r.ContaPagarId != null && contasPagarIds.Contains(r.ContaPagarId.Value)) ||
                (r.ContaReceberId != null && contasReceberIds.Contains(r.ContaReceberId.Value)))
            .Select(r => new { r.ContaPagarId, r.ContaReceberId, r.ContaGerencialId, r.Valor })
            .ToListAsync(cancellationToken);

        var porContaPagar = rateios
            .Where(r => r.ContaPagarId.HasValue)
            .GroupBy(r => r.ContaPagarId!.Value)
            .ToDictionary(g => g.Key, g => (Guid?)g.OrderByDescending(r => r.Valor).First().ContaGerencialId);

        var porContaReceber = rateios
            .Where(r => r.ContaReceberId.HasValue)
            .GroupBy(r => r.ContaReceberId!.Value)
            .ToDictionary(g => g.Key, g => (Guid?)g.OrderByDescending(r => r.Valor).First().ContaGerencialId);

        return (porContaPagar, porContaReceber);
    }

    /// <summary>
    /// Rateios por categoria (conta gerencial) dos lançamentos que compõem o resultado do mês: mesma base de
    /// <see cref="ResultadoMes"/> (data de vencimento, sem canceladas, sem a conta consolidada da fatura).
    /// Usado por Despesas por categoria, Orçamento e DRE, que assim fecham com o resultado do mês.
    /// </summary>
    internal async Task<List<RateioLancamentoInfo>> CarregarRateiosPorVencimentoAsync(
        DateOnly dataInicial,
        DateOnly dataFinal,
        CancellationToken cancellationToken)
    {
        var rateiosPagar = await (
            from rateio in dbContext.RateiosContaGerencial.AsNoTracking()
            join conta in ResultadoMes.Despesas(dbContext, dataInicial, dataFinal) on rateio.ContaPagarId equals (Guid?)conta.Id
            select new RateioLancamentoInfo(
                conta.Id, "ContaPagar", conta.Descricao, conta.RecebedorId,
                conta.DataEmissao, conta.DataVencimento, conta.ValorLiquido,
                rateio.Valor, conta.StatusContaId, rateio.ContaGerencialId, conta.PagadorId))
            .ToListAsync(cancellationToken);

        var rateiosReceber = await (
            from rateio in dbContext.RateiosContaGerencial.AsNoTracking()
            join conta in ResultadoMes.Receitas(dbContext, dataInicial, dataFinal) on rateio.ContaReceberId equals (Guid?)conta.Id
            select new RateioLancamentoInfo(
                conta.Id, "ContaReceber", conta.Descricao, conta.PagadorId,
                conta.DataEmissao, conta.DataVencimento, conta.ValorLiquido,
                rateio.Valor, conta.StatusContaId, rateio.ContaGerencialId, conta.RecebedorId))
            .ToListAsync(cancellationToken);

        rateiosPagar.AddRange(rateiosReceber);
        return rateiosPagar;
    }

    internal async Task<List<ImportacaoCompraInfo>> CarregarComprasImportadasAsync(CancellationToken cancellationToken)
    {
        var familiaId = dbContext.WorkspaceCorrente ?? currentUser.WorkspaceId ?? currentUser.FamiliaId;

        // Só itens ainda não materializados em contas a pagar (PERF-02): os materializados já estão nas contas
        // e nenhum consumidor os usa. Antes vinha todo o histórico aprovado a cada abertura do dashboard.
        var registros = await dbContext.ItensImportadosWhatsapp
            .AsNoTracking()
            .Where(i =>
                i.TipoSugestao == TipoSugestaoImportacaoWhatsapp.CompraCartao &&
                i.Status == StatusItemImportadoWhatsapp.Confirmado &&
                (familiaId.HasValue && i.FamiliaId == familiaId.Value) &&
                !dbContext.ContasPagar.Any(c => c.OrigemImportacaoWhatsappId == i.ImportacaoWhatsappId))
            .Select(i => new { i.Id, i.PayloadSugeridoJson, i.DescricaoAjustada, i.MarcarComoRecorrente, i.ContaGerencialId, i.PagadorId,
                Materializada = false })
            .ToListAsync(cancellationToken);

        var compras = new List<ImportacaoCompraInfo>(registros.Count);

        foreach (var item in registros)
        {
            ImportacaoWhatsappSuggestionPayload payload;
            try
            {
                payload = ImportacaoWhatsappSuggestionPayload.Parse(item.PayloadSugeridoJson);
            }
            catch (JsonException exception)
            {
                logger.LogWarning(exception, "Payload inválido no item importado {ItemId}; item ignorado no dashboard.", item.Id);
                continue;
            }

            var dataVencimento = payload.DataVencimento ?? payload.DataIdentificada;
            var dataCompra = payload.DataIdentificada ?? payload.DataVencimento;

            if (!dataVencimento.HasValue || !dataCompra.HasValue || !payload.Valor.HasValue)
                continue;

            var tipo = string.Equals(payload.TipoMovimentacaoSugerido, "Entrada", StringComparison.OrdinalIgnoreCase)
                ? TipoMovimentacao.Entrada
                : TipoMovimentacao.Saida;

            compras.Add(new ImportacaoCompraInfo(
                item.Id,
                item.DescricaoAjustada ?? payload.Descricao ?? "Compra importada",
                payload.Valor.Value,
                dataCompra.Value,
                dataVencimento.Value,
                tipo,
                item.MarcarComoRecorrente,
                payload.GetParcelamentoCompraCartaoInfo(),
                payload.BuildRecurringSeriesKey(),
                payload.BuildInstallmentSeriesKey(),
                item.ContaGerencialId,
                item.PagadorId, item.Materializada));
        }

        return compras;
    }

    internal async Task<List<ContaJanelaInfo>> CarregarContasJanelaAsync(
        string tipo, DateOnly dataInicial, DateOnly dataFinal, CancellationToken cancellationToken)
    {
        if (tipo == "ContaPagar")
        {
            return await ContasPagarSemDuplicarFatura()
                .Where(c => c.StatusContaId != StatusConta.CanceladaId &&
                            c.DataVencimento >= dataInicial && c.DataVencimento <= dataFinal)
                .Select(c => new ContaJanelaInfo(c.Id, "ContaPagar", c.Descricao, c.DataVencimento,
                    c.ValorLiquido, c.StatusContaId, c.RecebedorId, c.PagadorId,
                    c.RegraRecorrenciaId, c.Origem))
                .ToListAsync(cancellationToken);
        }

        return await dbContext.ContasReceber
            .AsNoTracking()
            .Where(c => c.StatusContaId != StatusConta.CanceladaId &&
                        c.DataVencimento >= dataInicial && c.DataVencimento <= dataFinal)
            .Select(c => new ContaJanelaInfo(c.Id, "ContaReceber", c.Descricao, c.DataVencimento,
                c.ValorLiquido, c.StatusContaId, c.PagadorId, c.RecebedorId,
                c.RegraRecorrenciaId, c.Origem))
            .ToListAsync(cancellationToken);
    }

    /// <summary>Última conta a receber de cada reembolso recorrente: a categoria da entrada projetada sai dela.</summary>
    private async Task<Dictionary<Guid, Guid>> TemplatesReembolsoAsync(
        IEnumerable<RegraRecorrencia> regras, CancellationToken cancellationToken)
    {
        var grupos = regras.Where(r => r.GrupoReembolsoRecorrenteId != null)
            .Select(r => r.GrupoReembolsoRecorrenteId!.Value).ToArray();
        return (await dbContext.ContasReceber.AsNoTracking()
                .Where(c => c.GrupoReembolsoId != null && grupos.Contains(c.GrupoReembolsoId.Value) && c.ContaVinculadaId != null)
                .Select(c => new { Grupo = c.GrupoReembolsoId!.Value, c.Id, c.DataVencimento })
                .ToListAsync(cancellationToken))
            .GroupBy(c => c.Grupo)
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.DataVencimento).Last().Id);
    }

    internal async Task<List<RecorrenciaProjetada>> ProjetarRecorrenciasAsync(
        DateOnly dataInicial,
        DateOnly dataFinal,
        CancellationToken cancellationToken)
    {
        var regras = await dbContext.RegrasRecorrencia
            .AsNoTracking()
            .Where(r => r.Ativa)
            .ToListAsync(cancellationToken);

        if (regras.Count == 0) return [];

        var regraIds = regras.Select(r => r.Id).ToArray();

        // PERF-02: só o necessário — as ocorrências dos meses da janela (para não projetar mês já lançado) e o
        // modelo de cada regra (a conta de origem não recorrente; na falta dela, a última ocorrência).
        var inicioJanela = new DateOnly(dataInicial.Year, dataInicial.Month, 1);
        var fimJanela = new DateOnly(dataFinal.Year, dataFinal.Month, DateTime.DaysInMonth(dataFinal.Year, dataFinal.Month));

        var contasPagarRegra = await dbContext.ContasPagar
            .AsNoTracking()
            .Where(c => c.RegraRecorrenciaId != null && regraIds.Contains(c.RegraRecorrenciaId.Value) && c.StatusContaId != StatusConta.CanceladaId
                && ((c.DataVencimento >= inicioJanela && c.DataVencimento <= fimJanela) || c.Origem != OrigemLancamento.Recorrencia))
            .Select(c => new ContaRecorrenciaInfo(c.Id, c.RegraRecorrenciaId!.Value, c.DataVencimento, c.ValorLiquido, c.Descricao, c.Origem, c.RecebedorId, c.PagadorId))
            .ToListAsync(cancellationToken);

        var contasReceberRegra = await dbContext.ContasReceber
            .AsNoTracking()
            .Where(c => c.RegraRecorrenciaId != null && regraIds.Contains(c.RegraRecorrenciaId.Value) && c.StatusContaId != StatusConta.CanceladaId
                && ((c.DataVencimento >= inicioJanela && c.DataVencimento <= fimJanela) || c.Origem != OrigemLancamento.Recorrencia))
            .Select(c => new ContaRecorrenciaInfo(c.Id, c.RegraRecorrenciaId!.Value, c.DataVencimento, c.ValorLiquido, c.Descricao, c.Origem, c.PagadorId, c.RecebedorId))
            .ToListAsync(cancellationToken);

        // Regras sem modelo não recorrente: a última ocorrência (fora da janela) serve de modelo, como antes.
        var regrasSemModelo = regras
            .Where(r => !(r.TipoLancamento == TipoLancamentoRecorrencia.ContaPagar ? contasPagarRegra : contasReceberRegra)
                .Any(c => c.RegraId == r.Id && c.Origem != OrigemLancamento.Recorrencia))
            .ToList();
        var pagarSemModelo = regrasSemModelo.Where(r => r.TipoLancamento == TipoLancamentoRecorrencia.ContaPagar).Select(r => r.Id).ToArray();
        var receberSemModelo = regrasSemModelo.Where(r => r.TipoLancamento != TipoLancamentoRecorrencia.ContaPagar).Select(r => r.Id).ToArray();
        if (pagarSemModelo.Length > 0)
        {
            var ultimas = await dbContext.ContasPagar.AsNoTracking()
                .Where(c => c.RegraRecorrenciaId != null && pagarSemModelo.Contains(c.RegraRecorrenciaId.Value) && c.StatusContaId != StatusConta.CanceladaId)
                .GroupBy(c => c.RegraRecorrenciaId!.Value)
                .Select(g => g.OrderByDescending(c => c.DataVencimento).ThenByDescending(c => c.Id)
                    .Select(c => new ContaRecorrenciaInfo(c.Id, c.RegraRecorrenciaId!.Value, c.DataVencimento, c.ValorLiquido, c.Descricao, c.Origem, c.RecebedorId, c.PagadorId))
                    .First())
                .ToListAsync(cancellationToken);
            contasPagarRegra.AddRange(ultimas.Where(u => !contasPagarRegra.Any(c => c.Id == u.Id)));
        }

        if (receberSemModelo.Length > 0)
        {
            var ultimas = await dbContext.ContasReceber.AsNoTracking()
                .Where(c => c.RegraRecorrenciaId != null && receberSemModelo.Contains(c.RegraRecorrenciaId.Value) && c.StatusContaId != StatusConta.CanceladaId)
                .GroupBy(c => c.RegraRecorrenciaId!.Value)
                .Select(g => g.OrderByDescending(c => c.DataVencimento).ThenByDescending(c => c.Id)
                    .Select(c => new ContaRecorrenciaInfo(c.Id, c.RegraRecorrenciaId!.Value, c.DataVencimento, c.ValorLiquido, c.Descricao, c.Origem, c.PagadorId, c.RecebedorId))
                    .First())
                .ToListAsync(cancellationToken);
            contasReceberRegra.AddRange(ultimas.Where(u => !contasReceberRegra.Any(c => c.Id == u.Id)));
        }

        var projecoes = new List<RecorrenciaProjetada>();
        Dictionary<Guid, Guid>? templatesReembolso = null;

        foreach (var regra in regras)
        {
            var ehContaPagar = regra.TipoLancamento == TipoLancamentoRecorrencia.ContaPagar;
            var contasDaRegra = (ehContaPagar ? contasPagarRegra : contasReceberRegra)
                .Where(c => c.RegraId == regra.Id)
                .OrderBy(c => c.DataVencimento)
                .ToList();

            if (contasDaRegra.Count == 0) continue;

            var template = contasDaRegra.FirstOrDefault(c => c.Origem != OrigemLancamento.Recorrencia) ?? contasDaRegra[^1];
            var mesesComOcorrencia = contasDaRegra
                .Select(c => new DateOnly(c.DataVencimento.Year, c.DataVencimento.Month, 1))
                .ToHashSet();

            var reembolso = ehContaPagar ? Financeiro.Reembolsos.ModeloReembolsoRecorrente.Ler(regra.ReembolsoRecorrenteJson) : null;
            foreach (var data in DashboardHelpers.CalcularDatasProjetadas(regra, mesesComOcorrencia, dataInicial, dataFinal))
            {
                projecoes.Add(new RecorrenciaProjetada(
                    regra.Id, data,
                    ehContaPagar ? TipoMovimentacao.Saida : TipoMovimentacao.Entrada,
                    template.ValorLiquido, template.Descricao,
                    template.PessoaId, template.ResponsavelId,
                    template.Id, ehContaPagar));

                // Reembolso recorrente: a ocorrência projetada da despesa (mês ainda sem conta) também ganha a
                // entrada do reembolso — uma vez só. Meses já gerados têm a conta a receber, contada como conta.
                if (reembolso is null) continue;
                var vencimento = reembolso.VencimentoDaOcorrencia(Financeiro.Reembolsos.ModeloReembolsoRecorrente.Competencia(data));
                if (vencimento < dataInicial || vencimento > dataFinal) continue;
                templatesReembolso ??= await TemplatesReembolsoAsync(regras, cancellationToken);
                projecoes.Add(new RecorrenciaProjetada(
                    regra.Id, vencimento, TipoMovimentacao.Entrada,
                    reembolso.ValorTotal, reembolso.Descricao,
                    reembolso.PagadoresIds.FirstOrDefault(), reembolso.RecebedorId,
                    templatesReembolso.GetValueOrDefault(reembolso.GrupoReembolsoId), EhContaPagar: false));
            }
        }

        return projecoes;
    }
}
