using ControleFinanceiro.Application.Common.Extensions;
using ControleFinanceiro.Application.Common.Pagination;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.Transferencias;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Financeiro.Movimentacoes;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Movimentacoes;

public sealed class MovimentacaoFinanceiraAppService(IAppDbContext dbContext)
{
    public async Task<MovimentacaoListResponse> ListarAsync(
        MovimentacaoListQueryRequest query,
        CancellationToken cancellationToken)
    {
        var consulta =
            from movimento in dbContext.MovimentacoesFinanceiras.AsNoTracking()
            join status in dbContext.StatusMovimentacoes.AsNoTracking() on movimento.StatusMovimentacaoId equals status.Id
            join contaBancaria in dbContext.ContasBancarias.AsNoTracking() on movimento.ContaBancariaId equals contaBancaria.Id into contasJoin
            from contaBancaria in contasJoin.DefaultIfEmpty()
            join contaPagar in dbContext.ContasPagar.AsNoTracking() on movimento.ContaPagarId equals contaPagar.Id into contasPagarJoin
            from contaPagar in contasPagarJoin.DefaultIfEmpty()
            join contaReceber in dbContext.ContasReceber.AsNoTracking() on movimento.ContaReceberId equals contaReceber.Id into contasReceberJoin
            from contaReceber in contasReceberJoin.DefaultIfEmpty()
            join responsavelPagar in dbContext.Pessoas.AsNoTracking() on contaPagar.PagadorId equals responsavelPagar.Id into respPagarJoin
            from responsavelPagar in respPagarJoin.DefaultIfEmpty()
            join responsavelReceber in dbContext.Pessoas.AsNoTracking() on contaReceber.RecebedorId equals responsavelReceber.Id into respReceberJoin
            from responsavelReceber in respReceberJoin.DefaultIfEmpty()
            join transferencia in dbContext.Transferencias.AsNoTracking() on movimento.TransferenciaId equals transferencia.Id into transfJoin
            from transferencia in transfJoin.DefaultIfEmpty()
            // Perna de transferência: saída → responsável da conta de origem; entrada → da conta de destino.
            join contaResponsavelTransf in dbContext.ContasBancarias.AsNoTracking()
                on (transferencia == null ? null : (Guid?)(movimento.Tipo == TipoMovimentacao.Saida ? transferencia.ContaBancariaOrigemId : transferencia.ContaBancariaDestinoId))
                equals (Guid?)contaResponsavelTransf.Id into contaRespTransfJoin
            from contaResponsavelTransf in contaRespTransfJoin.DefaultIfEmpty()
            join responsavelTransf in dbContext.Pessoas.AsNoTracking() on contaResponsavelTransf.ResponsavelPessoaId equals responsavelTransf.Id into respTransfJoin
            from responsavelTransf in respTransfJoin.DefaultIfEmpty()
            select new
            {
                movimento.Id,
                movimento.DataMovimentacao,
                movimento.Tipo,
                movimento.Natureza,
                StatusCodigo = status.Codigo,
                StatusNome = status.Nome,
                movimento.Valor,
                movimento.ContaBancariaId,
                ContaBancariaNome = contaBancaria != null ? contaBancaria.Nome : null,
                movimento.ContaPagarId,
                movimento.ContaReceberId,
                movimento.FaturaCartaoId,
                movimento.TransferenciaId,
                ContaPagarResponsavelId = contaPagar != null ? contaPagar.PagadorId : null,
                ContaReceberResponsavelId = contaReceber != null ? contaReceber.RecebedorId : null,
                ContaPagarRecebedorId = contaPagar != null ? (Guid?)contaPagar.RecebedorId : null,
                ContaReceberPagadorId = contaReceber != null ? (Guid?)contaReceber.PagadorId : null,
                TransferenciaResponsavelId = responsavelTransf != null ? (Guid?)responsavelTransf.Id : null,
                ResponsavelId = responsavelPagar != null ? (Guid?)responsavelPagar.Id
                    : responsavelReceber != null ? (Guid?)responsavelReceber.Id
                    : responsavelTransf != null ? (Guid?)responsavelTransf.Id : null,
                ResponsavelNome = responsavelPagar != null ? responsavelPagar.Nome
                    : responsavelReceber != null ? responsavelReceber.Nome
                    : responsavelTransf != null ? responsavelTransf.Nome : null,
                movimento.Observacao,
                movimento.CreatedAtUtc,
                movimento.UpdatedAtUtc
            };

        // LOG-26: canceladas ficam fora por padrão, mas o filtro explícito por status as encontra.
        if (string.IsNullOrWhiteSpace(query.StatusCodigo))
            consulta = consulta.Where(x => x.StatusCodigo != "CANCELADA");

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var termo = PadraoLike.Contem(query.Search);
            consulta = consulta.Where(x => EF.Functions.Like((x.Observacao ?? "").ToLower(), termo, PadraoLike.Escape));
        }

        var contaBancariaIds = NormalizarGuidList(query.ContaBancariaIds);

        if (contaBancariaIds.Length > 0)
        {
            consulta = consulta.Where(x => x.ContaBancariaId.HasValue)
                .WhereIn(x => x.ContaBancariaId!.Value, contaBancariaIds);
        }
        else if (query.ContaBancariaId.HasValue)
        {
            consulta = consulta.Where(x => x.ContaBancariaId == query.ContaBancariaId.Value);
        }

        var responsavelIds = NormalizarGuidList(query.ResponsavelIds);

        if (responsavelIds.Length > 0)
        {
            consulta = consulta.Where(x =>
                (x.ContaPagarResponsavelId.HasValue && responsavelIds.Contains(x.ContaPagarResponsavelId.Value)) ||
                (x.ContaReceberResponsavelId.HasValue && responsavelIds.Contains(x.ContaReceberResponsavelId.Value)) ||
                (x.TransferenciaResponsavelId.HasValue && responsavelIds.Contains(x.TransferenciaResponsavelId.Value)));
        }

        var pessoaIds = NormalizarGuidList(query.PessoaIds);

        if (pessoaIds.Length > 0)
        {
            consulta = consulta.Where(x =>
                (x.ContaPagarRecebedorId.HasValue && pessoaIds.Contains(x.ContaPagarRecebedorId.Value)) ||
                (x.ContaReceberPagadorId.HasValue && pessoaIds.Contains(x.ContaReceberPagadorId.Value)));
        }

        if (!string.IsNullOrWhiteSpace(query.StatusCodigo))
        {
            var statusCodigo = query.StatusCodigo.Trim().ToUpperInvariant();
            consulta = consulta.Where(x => x.StatusCodigo == statusCodigo);
        }

        if (query.Tipo.HasValue)
        {
            var tipo = MapearTipo(query.Tipo.Value);
            consulta = consulta.Where(x => x.Tipo == tipo);
        }

        if (query.Natureza.HasValue)
        {
            var natureza = MapearNatureza(query.Natureza.Value);
            consulta = consulta.Where(x => x.Natureza == natureza);
        }

        if (query.DataInicial.HasValue)
        {
            consulta = consulta.Where(x => x.DataMovimentacao >= query.DataInicial.Value);
        }

        if (query.DataFinal.HasValue)
        {
            consulta = consulta.Where(x => x.DataMovimentacao <= query.DataFinal.Value);
        }

        consulta = (query.SortBy ?? string.Empty).ToLowerInvariant() switch
        {
            "observacao" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.Observacao).ThenByDescending(x => x.DataMovimentacao)
                : consulta.OrderBy(x => x.Observacao).ThenBy(x => x.DataMovimentacao),
            "natureza" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.Natureza).ThenByDescending(x => x.DataMovimentacao)
                : consulta.OrderBy(x => x.Natureza).ThenBy(x => x.DataMovimentacao),
            "contabancarianome" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.ContaBancariaNome).ThenByDescending(x => x.DataMovimentacao)
                : consulta.OrderBy(x => x.ContaBancariaNome).ThenBy(x => x.DataMovimentacao),
            "responsavelnome" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.ResponsavelNome).ThenByDescending(x => x.DataMovimentacao)
                : consulta.OrderBy(x => x.ResponsavelNome).ThenBy(x => x.DataMovimentacao),
            "valor" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.Valor).ThenByDescending(x => x.DataMovimentacao)
                : consulta.OrderBy(x => x.Valor).ThenBy(x => x.DataMovimentacao),
            _ => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.DataMovimentacao).ThenByDescending(x => x.Id)
                : consulta.OrderBy(x => x.DataMovimentacao).ThenBy(x => x.Id)
        };

        var totalItems = await consulta.CountAsync(cancellationToken);
        var summaryProjection = await consulta
            .GroupBy(_ => 1)
            .Select(group => new
            {
                TotalEntradas = group
                    .Where(x => x.Tipo == TipoMovimentacao.Entrada && x.TransferenciaId == null)
                    .Sum(x => x.Valor),
                TotalSaidas = group
                    .Where(x => x.Tipo == TipoMovimentacao.Saida && x.TransferenciaId == null)
                    .Sum(x => x.Valor)
            })
            .SingleOrDefaultAsync(cancellationToken);
        var items = (await consulta
                .ApplyPagination(query)
                .ToArrayAsync(cancellationToken))
            .Select(x => new MovimentacaoResumoResponse(
                x.Id,
                x.DataMovimentacao,
                MapearTipo(x.Tipo),
                MapearNatureza(x.Natureza),
                x.StatusCodigo,
                x.StatusNome,
                x.Valor,
                x.ContaBancariaId,
                x.ContaBancariaNome,
                x.ContaPagarId,
                x.ContaReceberId,
                x.FaturaCartaoId,
                x.Observacao,
                x.ResponsavelNome,
                x.ResponsavelId,
                x.TransferenciaId))
            .ToArray();

        // BUG-20 (frontend): saldo por conta bancária sobre todos os registros filtrados, não só a página.
        // Aqui as transferências entram: elas mudam o saldo de cada conta (no total geral se anulam).
        var porConta = (await consulta
                .GroupBy(x => new { x.ContaBancariaId, x.ContaBancariaNome })
                .Select(g => new
                {
                    g.Key.ContaBancariaId,
                    g.Key.ContaBancariaNome,
                    Quantidade = g.Count(),
                    Entradas = g.Where(x => x.Tipo == TipoMovimentacao.Entrada).Sum(x => x.Valor),
                    Saidas = g.Where(x => x.Tipo == TipoMovimentacao.Saida).Sum(x => x.Valor)
                })
                .ToListAsync(cancellationToken))
            .OrderBy(x => x.ContaBancariaNome ?? "\uffff", StringComparer.CurrentCultureIgnoreCase)
            .Select(x => new MovimentacaoResumoContaBancariaResponse(
                x.ContaBancariaId,
                x.ContaBancariaNome,
                x.Quantidade,
                decimal.Round(x.Entradas, 2, MidpointRounding.AwayFromZero),
                decimal.Round(x.Saidas, 2, MidpointRounding.AwayFromZero),
                decimal.Round(x.Entradas - x.Saidas, 2, MidpointRounding.AwayFromZero)))
            .ToArray();

        var paged = PagedResult<MovimentacaoResumoResponse>.Create(items, query.Page, query.PageSize, totalItems);
        var totalEntradas = decimal.Round(summaryProjection?.TotalEntradas ?? 0m, 2, MidpointRounding.AwayFromZero);
        var totalSaidas = decimal.Round(summaryProjection?.TotalSaidas ?? 0m, 2, MidpointRounding.AwayFromZero);

        return new MovimentacaoListResponse(
            paged.Items,
            paged.Page,
            paged.PageSize,
            paged.TotalItems,
            paged.TotalPages,
            new MovimentacaoListSummaryResponse(
                totalItems,
                totalEntradas,
                totalSaidas,
                decimal.Round(totalEntradas - totalSaidas, 2, MidpointRounding.AwayFromZero),
                porConta));
    }

    public async Task<MovimentacaoDetalheResponse?> ObterPorIdAsync(Guid id, CancellationToken cancellationToken)
    {
        var item = await (
            from movimento in dbContext.MovimentacoesFinanceiras.AsNoTracking()
            join status in dbContext.StatusMovimentacoes.AsNoTracking() on movimento.StatusMovimentacaoId equals status.Id
            join contaBancaria in dbContext.ContasBancarias.AsNoTracking() on movimento.ContaBancariaId equals contaBancaria.Id into contasJoin
            from contaBancaria in contasJoin.DefaultIfEmpty()
            where movimento.Id == id
            select new
            {
                movimento.Id,
                movimento.DataMovimentacao,
                movimento.Tipo,
                movimento.Natureza,
                StatusCodigo = status.Codigo,
                StatusNome = status.Nome,
                movimento.Valor,
                movimento.ContaBancariaId,
                ContaBancariaNome = contaBancaria != null ? contaBancaria.Nome : null,
                movimento.ContaPagarId,
                movimento.ContaReceberId,
                movimento.FaturaCartaoId,
                movimento.TransferenciaId,
                movimento.Observacao,
                movimento.CreatedAtUtc,
                movimento.UpdatedAtUtc
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (item is null)
            return null;

        var vinculo = await CarregarVinculoTransferenciaAsync(item.Id, item.Tipo, item.TransferenciaId, cancellationToken);
        var (responsavelId, responsavelNome) = vinculo is not null
            ? (vinculo.ResponsavelId, vinculo.ResponsavelNome)
            : await CarregarResponsavelLancamentoAsync(item.ContaPagarId, item.ContaReceberId, cancellationToken);

        var podeEditar = item.TransferenciaId.HasValue
            && await EdicaoTransferenciaRegras.MotivoBloqueioAsync(dbContext, item.TransferenciaId, cancellationToken) is null;

        return new MovimentacaoDetalheResponse(
                item.Id,
                item.DataMovimentacao,
                MapearTipo(item.Tipo),
                MapearNatureza(item.Natureza),
                item.StatusCodigo,
                item.StatusNome,
                item.Valor,
                item.ContaBancariaId,
                item.ContaBancariaNome,
                item.ContaPagarId,
                item.ContaReceberId,
                item.FaturaCartaoId,
                item.Observacao,
                item.CreatedAtUtc,
                item.UpdatedAtUtc,
                item.TransferenciaId,
                podeEditar)
        {
            ResponsavelId = responsavelId,
            ResponsavelNome = responsavelNome,
            ContaBancariaOrigemId = vinculo?.OrigemId,
            ContaBancariaOrigemNome = vinculo?.OrigemNome,
            ContaBancariaDestinoId = vinculo?.DestinoId,
            ContaBancariaDestinoNome = vinculo?.DestinoNome,
            MovimentacaoVinculadaId = vinculo?.VinculadaId,
            MovimentacaoVinculadaTipo = vinculo?.VinculadaTipo is { } t ? MapearTipo(t) : null,
            MovimentacaoVinculadaContaBancariaNome = vinculo?.VinculadaContaNome
        };
    }

    private sealed record VinculoTransferencia(
        Guid OrigemId,
        string? OrigemNome,
        Guid DestinoId,
        string? DestinoNome,
        Guid? VinculadaId,
        TipoMovimentacao? VinculadaTipo,
        string? VinculadaContaNome,
        Guid? ResponsavelId,
        string? ResponsavelNome);

    private async Task<VinculoTransferencia?> CarregarVinculoTransferenciaAsync(
        Guid movimentacaoId,
        TipoMovimentacao tipo,
        Guid? transferenciaId,
        CancellationToken cancellationToken)
    {
        if (transferenciaId is null)
            return null;

        var transferencia = await dbContext.Transferencias.AsNoTracking()
            .Where(t => t.Id == transferenciaId.Value)
            .Select(t => new { t.ContaBancariaOrigemId, t.ContaBancariaDestinoId })
            .SingleOrDefaultAsync(cancellationToken);

        if (transferencia is null)
            return null;

        Guid[] contaIds = [transferencia.ContaBancariaOrigemId, transferencia.ContaBancariaDestinoId];
        var contas = await (
                from conta in dbContext.ContasBancarias.AsNoTracking()
                join pessoa in dbContext.Pessoas.AsNoTracking() on conta.ResponsavelPessoaId equals pessoa.Id into pessoaJoin
                from pessoa in pessoaJoin.DefaultIfEmpty()
                where contaIds.Contains(conta.Id)
                select new { conta.Id, conta.Nome, ResponsavelId = pessoa != null ? (Guid?)pessoa.Id : null, ResponsavelNome = pessoa != null ? pessoa.Nome : null })
            .ToDictionaryAsync(x => x.Id, cancellationToken);

        var vinculada = await (
                from movimento in dbContext.MovimentacoesFinanceiras.AsNoTracking()
                join conta in dbContext.ContasBancarias.AsNoTracking() on movimento.ContaBancariaId equals conta.Id into contaJoin
                from conta in contaJoin.DefaultIfEmpty()
                where movimento.TransferenciaId == transferenciaId && movimento.Id != movimentacaoId
                orderby movimento.CreatedAtUtc
                select new { movimento.Id, movimento.Tipo, ContaNome = conta != null ? conta.Nome : null })
            .FirstOrDefaultAsync(cancellationToken);

        var origem = contas.GetValueOrDefault(transferencia.ContaBancariaOrigemId);
        var destino = contas.GetValueOrDefault(transferencia.ContaBancariaDestinoId);
        var contaResponsavel = tipo == TipoMovimentacao.Saida ? origem : destino;

        return new VinculoTransferencia(
            transferencia.ContaBancariaOrigemId,
            origem?.Nome,
            transferencia.ContaBancariaDestinoId,
            destino?.Nome,
            vinculada?.Id,
            vinculada?.Tipo,
            vinculada?.ContaNome,
            contaResponsavel?.ResponsavelId,
            contaResponsavel?.ResponsavelNome);
    }

    private async Task<(Guid? Id, string? Nome)> CarregarResponsavelLancamentoAsync(
        Guid? contaPagarId,
        Guid? contaReceberId,
        CancellationToken cancellationToken)
    {
        Guid? pessoaId = null;
        if (contaPagarId.HasValue)
            pessoaId = await dbContext.ContasPagar.AsNoTracking().Where(c => c.Id == contaPagarId.Value).Select(c => c.PagadorId).FirstOrDefaultAsync(cancellationToken);
        else if (contaReceberId.HasValue)
            pessoaId = await dbContext.ContasReceber.AsNoTracking().Where(c => c.Id == contaReceberId.Value).Select(c => c.RecebedorId).FirstOrDefaultAsync(cancellationToken);

        if (pessoaId is null)
            return (null, null);

        var nome = await dbContext.Pessoas.AsNoTracking().Where(p => p.Id == pessoaId.Value).Select(p => p.Nome).FirstOrDefaultAsync(cancellationToken);
        return nome is null ? (null, null) : (pessoaId, nome);
    }

    private static TipoMovimentacao MapearTipo(TipoMovimentacaoResponse tipo)
    {
        return tipo switch
        {
            TipoMovimentacaoResponse.Entrada => TipoMovimentacao.Entrada,
            TipoMovimentacaoResponse.Saida => TipoMovimentacao.Saida,
            // R2-BE-26: valor fora do enum vindo do filtro é erro de entrada (400), não regra de negócio.
            _ => throw ValidationExceptionFactory.Create("Tipo", "Tipo de movimentação inválido.")
        };
    }

    private static TipoMovimentacaoResponse MapearTipo(TipoMovimentacao tipo)
    {
        return tipo switch
        {
            TipoMovimentacao.Entrada => TipoMovimentacaoResponse.Entrada,
            TipoMovimentacao.Saida => TipoMovimentacaoResponse.Saida,
            _ => throw new ArgumentOutOfRangeException(nameof(tipo))
        };
    }

    private static NaturezaMovimentacao MapearNatureza(NaturezaMovimentacaoResponse natureza)
    {
        return natureza switch
        {
            NaturezaMovimentacaoResponse.Prevista => NaturezaMovimentacao.Prevista,
            NaturezaMovimentacaoResponse.Realizada => NaturezaMovimentacao.Realizada,
            NaturezaMovimentacaoResponse.Economica => NaturezaMovimentacao.Economica,
            _ => throw ValidationExceptionFactory.Create("Natureza", "Natureza de movimentação inválida.")
        };
    }

    private static NaturezaMovimentacaoResponse MapearNatureza(NaturezaMovimentacao natureza)
    {
        return natureza switch
        {
            NaturezaMovimentacao.Prevista => NaturezaMovimentacaoResponse.Prevista,
            NaturezaMovimentacao.Realizada => NaturezaMovimentacaoResponse.Realizada,
            NaturezaMovimentacao.Economica => NaturezaMovimentacaoResponse.Economica,
            _ => throw new ArgumentOutOfRangeException(nameof(natureza))
        };
    }

    private static Guid[] NormalizarGuidList(string? values)
    {
        if (string.IsNullOrWhiteSpace(values))
        {
            return [];
        }

        return values
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(value => Guid.TryParse(value, out var parsed) ? parsed : Guid.Empty)
            .Where(value => value != Guid.Empty)
            .Distinct()
            .ToArray();
    }

}
