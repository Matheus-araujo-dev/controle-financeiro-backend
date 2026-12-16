using ControleFinanceiro.Application.Financeiro.Participantes;
using ControleFinanceiro.Application.Common.Extensions;
using ControleFinanceiro.Application.Common.Cache;
using ControleFinanceiro.Application.Common.Pagination;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Common;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Contracts.Financeiro.Reembolsos;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.ContasReceber;

public sealed class ContaReceberQueryService(IAppDbContext dbContext, ILookupCacheService lookupCache, IClock clock, ParticipantesContaHelper participantes) : IContaReceberQueryService
{
    private readonly ILookupCacheService _lookupCache = lookupCache;

    public async Task<ContaReceberListResponse> ListarAsync(
        ContaReceberListQueryRequest query,
        CancellationToken cancellationToken)
    {
        var consulta =
            from conta in dbContext.ContasReceber.AsNoTracking()
            join pagador in dbContext.Pessoas.AsNoTracking() on conta.PagadorId equals pagador.Id
            join forma in dbContext.FormasPagamento.AsNoTracking() on conta.FormaPagamentoId equals forma.Id
            join status in dbContext.StatusContas.AsNoTracking() on conta.StatusContaId equals status.Id
            select new
            {
                conta.Id,
                conta.NumeroDocumento,
                conta.Descricao,
                conta.PagadorId,
                PagadorNome = pagador.Nome,
                conta.RecebedorId,
                RecebedorNome = dbContext.Pessoas
                    .Where(pessoa => pessoa.Id == conta.RecebedorId)
                    .Select(pessoa => pessoa.Nome)
                    .FirstOrDefault(),
                conta.DataEmissao,
                conta.DataVencimento,
                conta.DataLiquidacao,
                conta.FormaPagamentoId,
                FormaPagamentoNome = forma.Nome,
                conta.ValorLiquido,
                StatusCodigo = status.Codigo,
                StatusNome = status.Nome,
                conta.QuantidadeParcelas,
                conta.NumeroParcela,
                conta.GrupoParcelamentoId,
                conta.EhRecorrente,
                conta.ContaVinculadaId,
                // Já pago das contas PARCIAL (PRD-06): os totais em aberto usam o saldo, não o valor cheio.
                ValorPagoParcial = conta.StatusContaId == StatusConta.ParcialId
                    ? dbContext.MovimentacoesFinanceiras
                        .Where(m => m.ContaReceberId == conta.Id &&
                                    m.Natureza == NaturezaMovimentacao.Realizada &&
                                    m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
                        .Sum(m => (decimal?)m.Valor) ?? 0m
                    : 0m
            };

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var termo = PadraoLike.Contem(query.Search);
            consulta = consulta.Where(x =>
                EF.Functions.Like(x.Descricao.ToLower(), termo, PadraoLike.Escape) ||
                (x.NumeroDocumento != null && EF.Functions.Like(x.NumeroDocumento.ToLower(), termo, PadraoLike.Escape)) ||
                EF.Functions.Like(x.PagadorNome.ToLower(), termo, PadraoLike.Escape));
        }

        if (!string.IsNullOrWhiteSpace(query.NumeroDocumento))
        {
            var termo = PadraoLike.Contem(query.NumeroDocumento);
            consulta = consulta.Where(x => x.NumeroDocumento != null && EF.Functions.Like(x.NumeroDocumento.ToLower(), termo, PadraoLike.Escape));
        }

        if (!string.IsNullOrWhiteSpace(query.Descricao))
        {
            var termo = PadraoLike.Contem(query.Descricao);
            consulta = consulta.Where(x => EF.Functions.Like(x.Descricao.ToLower(), termo, PadraoLike.Escape));
        }

        var pagadorIds = NormalizarIds(query.PagadorId, query.PagadorIds);
        if (pagadorIds.Length > 0)
            consulta = consulta.Where(x => pagadorIds.Contains(x.PagadorId));

        var recebedorIds = NormalizarIds(null, query.RecebedorIds);
        if (recebedorIds.Length > 0)
            consulta = consulta.Where(x => x.RecebedorId.HasValue && recebedorIds.Contains(x.RecebedorId.Value));

        var formaPagamentoIds = NormalizarIds(query.FormaPagamentoId, query.FormaPagamentoIds);
        if (formaPagamentoIds.Length > 0)
            consulta = consulta.Where(x => formaPagamentoIds.Contains(x.FormaPagamentoId));

        if (query.DataVencimentoInicial.HasValue)
            consulta = consulta.Where(x => x.DataVencimento >= query.DataVencimentoInicial.Value);

        if (query.DataVencimentoFinal.HasValue)
            consulta = consulta.Where(x => x.DataVencimento <= query.DataVencimentoFinal.Value);

        if (query.DataEmissaoInicial.HasValue)
            consulta = consulta.Where(x => x.DataEmissao >= query.DataEmissaoInicial.Value);

        if (query.DataEmissaoFinal.HasValue)
            consulta = consulta.Where(x => x.DataEmissao <= query.DataEmissaoFinal.Value);

        if (query.ValorMinimo.HasValue)
            consulta = consulta.Where(x => x.ValorLiquido >= query.ValorMinimo.Value);

        if (query.ValorMaximo.HasValue)
            consulta = consulta.Where(x => x.ValorLiquido <= query.ValorMaximo.Value);

        if (!string.IsNullOrWhiteSpace(query.PagadorNome))
        {
            var termo = PadraoLike.Contem(query.PagadorNome);
            consulta = consulta.Where(x => EF.Functions.Like(x.PagadorNome.ToLower(), termo, PadraoLike.Escape));
        }

        if (!string.IsNullOrWhiteSpace(query.RecebedorNome))
        {
            var termo = PadraoLike.Contem(query.RecebedorNome);
            consulta = consulta.Where(x => x.RecebedorNome != null && EF.Functions.Like(x.RecebedorNome.ToLower(), termo, PadraoLike.Escape));
        }

        if (!string.IsNullOrWhiteSpace(query.FormaPagamentoNome))
        {
            var termo = PadraoLike.Contem(query.FormaPagamentoNome);
            consulta = consulta.Where(x => EF.Functions.Like(x.FormaPagamentoNome.ToLower(), termo, PadraoLike.Escape));
        }

        var contaGerencialIds = NormalizarIds(null, query.ContaGerencialIds);
        if (contaGerencialIds.Length > 0)
            consulta = consulta.Where(x => dbContext.RateiosContaGerencial.Any(r => r.ContaReceberId == x.Id && contaGerencialIds.Contains(r.ContaGerencialId)));

        if (!string.IsNullOrWhiteSpace(query.ContaGerencialNome))
        {
            var termo = PadraoLike.Contem(query.ContaGerencialNome);
            consulta = consulta.Where(x => dbContext.RateiosContaGerencial.Any(r => r.ContaReceberId == x.Id &&
                dbContext.ContasGerenciais.Any(c => c.Id == r.ContaGerencialId && EF.Functions.Like(c.Descricao.ToLower(), termo, PadraoLike.Escape))));
        }

        if (query.EhParcelado.HasValue)
            consulta = query.EhParcelado.Value
                ? consulta.Where(x => x.QuantidadeParcelas > 1)
                : consulta.Where(x => x.QuantidadeParcelas <= 1);

        var consultaBaseSummary = consulta;

        var statusCodigosFiltro = NormalizarStatusCodigos(query.StatusCodigo, query.StatusCodigos);
        if (statusCodigosFiltro.Length > 0)
        {
            var incluiVencida = statusCodigosFiltro.Contains("VENCIDA");
            var statusFiltrados = statusCodigosFiltro.Where(status => status != "VENCIDA").ToArray();

            if (incluiVencida)
            {
                var hojeFiltro = DataReferencia.Hoje(clock);
                consulta = consulta.Where(x =>
                    statusFiltrados.Contains(x.StatusCodigo) ||
                    x.StatusCodigo == "VENCIDA" ||
                    (x.StatusCodigo == "PENDENTE" && x.DataVencimento < hojeFiltro));
            }
            else if (statusFiltrados.Length > 0)
            {
                consulta = consulta.Where(x => statusFiltrados.Contains(x.StatusCodigo));
            }
        }

        if (query.EhRecorrente.HasValue)
            consulta = consulta.Where(x => x.EhRecorrente == query.EhRecorrente.Value);

        var consultaFiltrada = consulta;

        consulta = (query.SortBy ?? string.Empty).ToLowerInvariant() switch
        {
            "pagadornome" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.PagadorNome).ThenByDescending(x => x.DataVencimento)
                : consulta.OrderBy(x => x.PagadorNome).ThenBy(x => x.DataVencimento),
            "descricao" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.Descricao).ThenByDescending(x => x.DataVencimento)
                : consulta.OrderBy(x => x.Descricao).ThenBy(x => x.DataVencimento),
            "formapagamentonome" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.FormaPagamentoNome).ThenByDescending(x => x.DataVencimento)
                : consulta.OrderBy(x => x.FormaPagamentoNome).ThenBy(x => x.DataVencimento),
            "statuscodigo" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.StatusCodigo).ThenByDescending(x => x.DataVencimento)
                : consulta.OrderBy(x => x.StatusCodigo).ThenBy(x => x.DataVencimento),
            "valorliquido" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.ValorLiquido).ThenByDescending(x => x.DataVencimento)
                : consulta.OrderBy(x => x.ValorLiquido).ThenBy(x => x.DataVencimento),
            "datavencimento" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.DataVencimento).ThenByDescending(x => x.Descricao)
                : consulta.OrderBy(x => x.DataVencimento).ThenBy(x => x.Descricao),
            _ => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.DataVencimento).ThenByDescending(x => x.Descricao)
                : consulta.OrderBy(x => x.DataVencimento).ThenBy(x => x.Descricao)
        };

        var hoje = DataReferencia.Hoje(clock);

        var totais = await consultaFiltrada
            .GroupBy(_ => 1)
            .Select(g => new { Total = g.Count(), Valor = g.Sum(x => x.ValorLiquido) })
            .FirstOrDefaultAsync(cancellationToken);
        var totalItems = totais?.Total ?? 0;
        var valorTotal = totais?.Valor ?? 0m;

        var resumo = await consultaBaseSummary
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Pendente = g.Sum(x => x.StatusCodigo == "PENDENTE" || x.StatusCodigo == "VENCIDA" || x.StatusCodigo == "PARCIAL"
                    ? x.ValorLiquido - x.ValorPagoParcial : 0m),
                Vencido = g.Sum(x => x.DataVencimento < hoje && (x.StatusCodigo == "PENDENTE" || x.StatusCodigo == "VENCIDA" || x.StatusCodigo == "PARCIAL")
                    ? x.ValorLiquido - x.ValorPagoParcial : 0m),
                VencendoHoje = g.Sum(x => x.DataVencimento == hoje && (x.StatusCodigo == "PENDENTE" || x.StatusCodigo == "VENCIDA" || x.StatusCodigo == "PARCIAL")
                    ? x.ValorLiquido - x.ValorPagoParcial : 0m),
                Liquidado = g.Sum(x => x.StatusCodigo == "LIQUIDADA" ? x.ValorLiquido : 0m)
            })
            .FirstOrDefaultAsync(cancellationToken);
        var totalPendente = resumo?.Pendente ?? 0m;
        var totalVencido = resumo?.Vencido ?? 0m;
        var totalVencendoHoje = resumo?.VencendoHoje ?? 0m;
        var totalLiquidado = resumo?.Liquidado ?? 0m;

        // Desempate por Id (PRD-06): sem ele, itens com a mesma chave de ordenação repetiam ou sumiam entre páginas.
        var paginados = await consulta.DesempatarPor(x => x.Id).ApplyPagination(query).ToArrayAsync(cancellationToken);

        var parcialIds = paginados.Where(x => x.StatusCodigo == "PARCIAL").Select(x => x.Id).ToArray();
        var valorPagoPorId = new Dictionary<Guid, decimal>();
        if (parcialIds.Length > 0)
        {
            valorPagoPorId = await dbContext.MovimentacoesFinanceiras
                .Where(m => m.ContaReceberId != null && parcialIds.Contains(m.ContaReceberId.Value) &&
                            m.Natureza == NaturezaMovimentacao.Realizada &&
                            m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
                .GroupBy(m => m.ContaReceberId!.Value)
                .Select(g => new { Id = g.Key, Total = g.Sum(m => m.Valor) })
                .ToDictionaryAsync(x => x.Id, x => x.Total, cancellationToken);
        }

        var items = paginados
            .Select(x =>
            {
                var (statusCodigo, statusNome) = ResolverStatusEfetivo(x.StatusCodigo, x.StatusNome, x.DataVencimento, hoje);
                var valorPago = valorPagoPorId.TryGetValue(x.Id, out var vp) ? vp : (decimal?)null;
                return new ContaReceberResumoResponse(
                    x.Id, x.NumeroDocumento, x.Descricao, x.PagadorId, x.PagadorNome,
                    x.RecebedorNome, x.DataEmissao, x.DataVencimento, x.DataLiquidacao,
                    x.FormaPagamentoId, x.FormaPagamentoNome, x.ValorLiquido, valorPago,
                    statusCodigo, statusNome, x.QuantidadeParcelas, x.NumeroParcela,
                    x.GrupoParcelamentoId, x.EhRecorrente, ContaVinculadaId: x.ContaVinculadaId);
            })
            .ToArray();

        var participantesPorConta = await participantes.CarregarContasReceberAsync(items.Select(x => x.Id).ToArray(), cancellationToken);
        items = items.Select(x => x with { Participantes = participantesPorConta.GetValueOrDefault(x.Id) ?? [] }).ToArray();
        var paged = PagedResult<ContaReceberResumoResponse>.Create(items, query.Page, query.PageSize, totalItems);
        return new ContaReceberListResponse(
            paged.Items, paged.Page, paged.PageSize, paged.TotalItems, paged.TotalPages,
            new ContaReceberListSummaryResponse(
                totalItems,
                decimal.Round(valorTotal, 2, MidpointRounding.AwayFromZero),
                decimal.Round(totalPendente, 2, MidpointRounding.AwayFromZero),
                decimal.Round(totalVencido, 2, MidpointRounding.AwayFromZero),
                decimal.Round(totalVencendoHoje, 2, MidpointRounding.AwayFromZero),
                decimal.Round(totalLiquidado, 2, MidpointRounding.AwayFromZero)));
    }

    public async Task<ContaReceberDetalheResponse?> ObterPorIdAsync(Guid id, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasReceber
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);

        return conta is null ? null : await MapearDetalheAsync(conta, cancellationToken);
    }

    internal async Task<ContaReceberDetalheResponse> MapearDetalheAsync(ContaReceber conta, CancellationToken cancellationToken)
    {
        var pagador = await dbContext.Pessoas.AsNoTracking().SingleAsync(x => x.Id == conta.PagadorId, cancellationToken);
        var recebedor = conta.RecebedorId.HasValue
            ? await dbContext.Pessoas.AsNoTracking().SingleOrDefaultAsync(x => x.Id == conta.RecebedorId.Value, cancellationToken)
            : null;
        var formaPagamento = await _lookupCache.GetFormaPagamentoByIdAsync(conta.FormaPagamentoId, cancellationToken)
            ?? throw new InvalidOperationException("FormaPagamento not found");
        var cartao = conta.CartaoId.HasValue
            ? await dbContext.Cartoes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == conta.CartaoId.Value, cancellationToken)
            : null;
        var contaBancaria = conta.ContaBancariaId.HasValue
            ? await dbContext.ContasBancarias.AsNoTracking().SingleOrDefaultAsync(x => x.Id == conta.ContaBancariaId.Value, cancellationToken)
            : null;
        var status = await _lookupCache.GetStatusContaByIdAsync(conta.StatusContaId, cancellationToken)
            ?? throw new InvalidOperationException("StatusConta not found");
        var regra = conta.RegraRecorrenciaId.HasValue
            ? await dbContext.RegrasRecorrencia.AsNoTracking().SingleOrDefaultAsync(x => x.Id == conta.RegraRecorrenciaId.Value, cancellationToken)
            : null;
        var contaVinculada = await ObterContaVinculadaAsync(conta.ContaVinculadaId, conta.TipoContaVinculada, cancellationToken);
        var grupoReembolso = await ObterGrupoReembolsoAsync(conta.GrupoReembolsoId, cancellationToken);
        var grupoRecebedores = await ObterGrupoRecebedoresAsync(conta.GrupoRecebedoresId, cancellationToken);

        var rateios = await (
            from rateio in dbContext.RateiosContaGerencial.AsNoTracking()
            join contaGerencial in dbContext.ContasGerenciais.AsNoTracking() on rateio.ContaGerencialId equals contaGerencial.Id
            where rateio.ContaReceberId == conta.Id
            orderby contaGerencial.Descricao
            select new RateioResponse(
                rateio.Id, rateio.ContaGerencialId, contaGerencial.Codigo,
                contaGerencial.Descricao, rateio.Valor, rateio.Percentual))
            .ToArrayAsync(cancellationToken);

        var valorPago = conta.StatusContaId == StatusConta.ParcialId
            ? await dbContext.MovimentacoesFinanceiras
                .Where(m => m.ContaReceberId == conta.Id &&
                            m.Natureza == NaturezaMovimentacao.Realizada &&
                            m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
                .SumAsync(m => (decimal?)m.Valor, cancellationToken)
            : (decimal?)null;

        return new ContaReceberDetalheResponse(
            conta.Id, conta.NumeroDocumento, conta.DataEmissao,
            conta.RecebedorId, recebedor?.Nome,
            conta.PagadorId, pagador.Nome,
            conta.DataVencimento, conta.DataLiquidacao,
            conta.FormaPagamentoId, formaPagamento.Nome, formaPagamento.EhCartao, formaPagamento.BaixarAutomaticamente,
            conta.CartaoId, cartao?.Nome,
            conta.ContaBancariaId, contaBancaria?.Nome,
            conta.ValorOriginal, conta.ValorDesconto, conta.ValorJuros, conta.ValorMulta, conta.ValorLiquido,
            valorPago, conta.QuantidadeParcelas, conta.NumeroParcela, conta.GrupoParcelamentoId,
            conta.Descricao, conta.Observacao, status.Codigo, status.Nome,
            conta.EhRecorrente,
            ContaReceberSharedHelper.MapearOrigem(conta.Origem),
            ContaReceberSharedHelper.MapearRecorrencia(regra),
            rateios, conta.CreatedAtUtc, conta.UpdatedAtUtc, contaVinculada,
            conta.GrupoReembolsoId, conta.GrupoRecebedoresId, grupoReembolso, grupoRecebedores)
        {
            Participantes = (await participantes.CarregarContasReceberAsync([conta.Id], cancellationToken)).GetValueOrDefault(conta.Id) ?? []
        };
    }

    private async Task<ContaVinculadaResumo?> ObterContaVinculadaAsync(
        Guid? contaVinculadaId,
        Domain.Financeiro.TipoContaVinculada? tipoContaVinculada,
        CancellationToken cancellationToken)
    {
        if (!contaVinculadaId.HasValue || !tipoContaVinculada.HasValue)
        {
            return null;
        }

        if (tipoContaVinculada == Domain.Financeiro.TipoContaVinculada.Pagar)
        {
            return await (
                from cp in dbContext.ContasPagar.AsNoTracking()
                join s in dbContext.StatusContas.AsNoTracking() on cp.StatusContaId equals s.Id
                where cp.Id == contaVinculadaId.Value
                select new ContaVinculadaResumo(
                    cp.Id,
                    Contracts.Financeiro.Common.TipoContaVinculada.Pagar,
                    cp.Descricao,
                    cp.ValorLiquido,
                    s.Codigo,
                    s.Nome,
                    cp.DataVencimento,
                    null,
                    1,
                    1))
                .SingleOrDefaultAsync(cancellationToken);
        }

        return await (
            from cr in dbContext.ContasReceber.AsNoTracking()
            join s in dbContext.StatusContas.AsNoTracking() on cr.StatusContaId equals s.Id
            where cr.Id == contaVinculadaId.Value
            select new ContaVinculadaResumo(
                cr.Id,
                Contracts.Financeiro.Common.TipoContaVinculada.Receber,
                cr.Descricao,
                cr.ValorLiquido,
                s.Codigo,
                s.Nome,
                cr.DataVencimento,
                null,
                1,
                1))
            .SingleOrDefaultAsync(cancellationToken);
    }

    private async Task<GrupoReembolsoInfo?> ObterGrupoReembolsoAsync(Guid? grupoReembolsoId, CancellationToken cancellationToken)
    {
        if (!grupoReembolsoId.HasValue) return null;

        // Contas geradas pelo reembolso (apontam para a parcela de origem), nos dois sentidos:
        // pagar→receber lista as a receber geradas; receber→pagar, as a pagar geradas. A origem,
        // que só carrega o grupo, fica fora — como já era no sentido conta a pagar.
        var receber = await (
            from cr in dbContext.ContasReceber.AsNoTracking()
            join p in dbContext.Pessoas.AsNoTracking() on cr.PagadorId equals p.Id
            join st in dbContext.StatusContas.AsNoTracking() on cr.StatusContaId equals st.Id
            where cr.GrupoReembolsoId == grupoReembolsoId && cr.ContaVinculadaId != null
            select new ContaVinculadaResumo(
                cr.Id,
                Contracts.Financeiro.Common.TipoContaVinculada.Receber,
                cr.Descricao,
                cr.ValorLiquido,
                st.Codigo,
                st.Nome,
                cr.DataVencimento,
                p.Nome,
                cr.NumeroParcela,
                cr.QuantidadeParcelas))
            .ToArrayAsync(cancellationToken);

        var pagar = await (
            from cp in dbContext.ContasPagar.AsNoTracking()
            join p in dbContext.Pessoas.AsNoTracking() on cp.RecebedorId equals p.Id
            join st in dbContext.StatusContas.AsNoTracking() on cp.StatusContaId equals st.Id
            where cp.GrupoReembolsoId == grupoReembolsoId && cp.ContaVinculadaId != null
            select new ContaVinculadaResumo(
                cp.Id,
                Contracts.Financeiro.Common.TipoContaVinculada.Pagar,
                cp.Descricao,
                cp.ValorLiquido,
                st.Codigo,
                st.Nome,
                cp.DataVencimento,
                p.Nome,
                cp.NumeroParcela,
                cp.QuantidadeParcelas))
            .ToArrayAsync(cancellationToken);

        var contas = receber.Concat(pagar)
            .OrderBy(c => c.NumeroParcela).ThenBy(c => c.PessoaNome)
            .ToArray();
        if (contas.Length == 0) return null;
        var recorrente = await Reembolsos.ReembolsoAppService.ObterInfoRecorrenteAsync(dbContext, grupoReembolsoId.Value, cancellationToken);
        // Recorrência da despesa de origem (para oferecer "Aplicar a toda a recorrência" no avulso).
        var origemIds = receber.Select(x => x.Id).ToArray();
        var regraOrigemId = await (
            from cr in dbContext.ContasReceber.AsNoTracking()
            join cp in dbContext.ContasPagar.AsNoTracking() on cr.ContaVinculadaId equals cp.Id
            where origemIds.Contains(cr.Id) && cr.TipoContaVinculada == Domain.Financeiro.TipoContaVinculada.Pagar
            select cp.RegraRecorrenciaId).FirstOrDefaultAsync(cancellationToken);
        return new GrupoReembolsoInfo(grupoReembolsoId.Value, contas, recorrente, regraOrigemId);
    }

    private async Task<GrupoPagadoresInfo?> ObterGrupoRecebedoresAsync(Guid? grupoRecebedoresId, CancellationToken cancellationToken)
    {
        if (!grupoRecebedoresId.HasValue) return null;

        var contas = await (
            from cr in dbContext.ContasReceber.AsNoTracking()
            join s in dbContext.StatusContas.AsNoTracking() on cr.StatusContaId equals s.Id
            join p in dbContext.Pessoas.AsNoTracking() on cr.PagadorId equals p.Id
            where cr.GrupoRecebedoresId == grupoRecebedoresId.Value
            orderby cr.NumeroParcela
            select new ContaVinculadaResumo(
                cr.Id,
                Contracts.Financeiro.Common.TipoContaVinculada.Receber,
                cr.Descricao,
                cr.ValorLiquido,
                s.Codigo,
                s.Nome,
                cr.DataVencimento,
                p.Nome,
                cr.NumeroParcela,
                cr.QuantidadeParcelas))
            .ToArrayAsync(cancellationToken);

        return contas.Length == 0 ? null : new GrupoPagadoresInfo(grupoRecebedoresId.Value, contas);
    }

    private static Guid[] NormalizarIds(Guid? idSingular, IReadOnlyCollection<Guid>? ids)
    {
        if (ids is not null && ids.Count > 0) return ids.Distinct().ToArray();
        return idSingular.HasValue ? [idSingular.Value] : [];
    }

    private static string[] NormalizarStatusCodigos(string? statusCodigo, IReadOnlyCollection<string>? statusCodigos)
    {
        var valores = new List<string>();
        if (!string.IsNullOrWhiteSpace(statusCodigo))
            valores.AddRange(statusCodigo.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.ToUpperInvariant()));
        if (statusCodigos is not null)
            valores.AddRange(statusCodigos.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim().ToUpperInvariant()));
        return valores.Distinct().ToArray();
    }

    // O status "Vencida" não é gravado em tempo real (só pelo worker diário). Para a listagem nunca
    // exibir "Pendente" em conta já vencida — e ficar consistente com o filtro de status —, calcula-se
    // o status efetivo: PENDENTE com vencimento no passado é apresentado como VENCIDA.
    private static (string Codigo, string Nome) ResolverStatusEfetivo(
        string statusCodigo, string statusNome, DateOnly dataVencimento, DateOnly hoje) =>
        statusCodigo == "PENDENTE" && dataVencimento < hoje
            ? ("VENCIDA", "Vencida")
            : (statusCodigo, statusNome);

    public async Task<IReadOnlyList<HistoricoEntradaResponse>> ObterHistoricoAsync(Guid id, CancellationToken cancellationToken)
    {
        // A trilha de auditoria não tem tenant; só devolve o histórico se a conta
        // pertencer à família corrente (o DbSet abaixo aplica o filtro global).
        if (!await dbContext.ContasReceber.AnyAsync(c => c.Id == id, cancellationToken))
        {
            return [];
        }

        var entries = await dbContext.GetAuditEntriesAsync("ContaReceber", id, cancellationToken);
        var autores = await HistoricoAutores.ResolverAsync(dbContext, entries, cancellationToken);
        return HistoricoMapper.Mapear(entries, autores);
    }
}
