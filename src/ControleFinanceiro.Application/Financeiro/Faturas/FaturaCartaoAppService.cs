using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Extensions;
using ControleFinanceiro.Application.Common.Pagination;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Financeiro.Faturas;
using ControleFinanceiro.Contracts.Filters;
using ControleFinanceiro.Domain.Cadastros.Cartoes;
using ControleFinanceiro.Domain.Cadastros.ContasBancarias;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Faturas;

public sealed class FaturaCartaoAppService(IAppDbContext dbContext, IClock clock)
{
    /// <summary>
    /// Sincronização completa de todas as faturas do workspace. As gravações de compras já
    /// sincronizam as competências afetadas (ver <see cref="FaturaCartaoSincronizador"/>); este
    /// método fica para rotinas que reprocessam lotes inteiros, como a aprovação de importação.
    /// </summary>
    public async Task SincronizarAsync(CancellationToken cancellationToken)
    {
        await FaturaCartaoSincronizador.SincronizarAsync(
            dbContext, EscopoSincronizacaoFaturas.Completo, DataReferencia.Hoje(clock), cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<FaturaListResponse> ListarAsync(
        FaturaListQueryRequest query,
        CancellationToken cancellationToken)
    {
        var consulta =
            from fatura in dbContext.FaturasCartao.AsNoTracking()
            join cartao in dbContext.Cartoes.AsNoTracking() on fatura.CartaoId equals cartao.Id
            select new
            {
                fatura.Id,
                fatura.CartaoId,
                CartaoNome = cartao.Nome,
                fatura.Competencia,
                fatura.DataFechamento,
                fatura.DataVencimento,
                fatura.ValorTotal,
                fatura.ValorConferido,
                fatura.ValorDocumento,
                fatura.DataPagamento,
                fatura.Status,
                fatura.CodigoPagamento,
                fatura.TipoCodigoPagamento
            };

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var termo = PadraoLike.Contem(query.Search);
            consulta = consulta.Where(x =>
                EF.Functions.Like(x.CartaoNome.ToLower(), termo, PadraoLike.Escape) ||
                EF.Functions.Like(x.Competencia.ToLower(), termo, PadraoLike.Escape));
        }

        var cartaoIds = query.CartaoIds?
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToHashSet() ?? [];

        if (query.CartaoId.HasValue && query.CartaoId.Value != Guid.Empty)
        {
            cartaoIds.Add(query.CartaoId.Value);
        }

        if (cartaoIds.Count > 0)
        {
            consulta = consulta.Where(x => cartaoIds.Contains(x.CartaoId));
        }

        var competenciasSelecionadas = query.Competencias?
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim())
            .Distinct()
            .ToHashSet() ?? [];

        if (competenciasSelecionadas.Count > 0)
        {
            consulta = consulta.Where(x => competenciasSelecionadas.Contains(x.Competencia));
        }
        else if (!string.IsNullOrWhiteSpace(query.Competencia))
        {
            var competencia = query.Competencia.Trim();
            consulta = consulta.Where(x => x.Competencia == competencia);
        }

        var statusSelecionados = query.StatusCodigos?
            .Where(status => !string.IsNullOrWhiteSpace(status))
            .Select(NormalizarStatus)
            .Distinct()
            .ToHashSet() ?? [];

        if (!string.IsNullOrWhiteSpace(query.StatusCodigo))
        {
            statusSelecionados.Add(NormalizarStatus(query.StatusCodigo));
        }

        if (statusSelecionados.Count > 0)
        {
            consulta = consulta.Where(x => statusSelecionados.Contains(x.Status));
        }

        if (query.DataVencimentoInicial.HasValue)
        {
            consulta = consulta.Where(x => x.DataVencimento >= query.DataVencimentoInicial.Value);
        }

        if (query.DataVencimentoFinal.HasValue)
        {
            consulta = consulta.Where(x => x.DataVencimento <= query.DataVencimentoFinal.Value);
        }

        if (query.DataFechamentoInicial.HasValue)
        {
            consulta = consulta.Where(x => x.DataFechamento >= query.DataFechamentoInicial.Value);
        }

        if (query.DataFechamentoFinal.HasValue)
        {
            consulta = consulta.Where(x => x.DataFechamento <= query.DataFechamentoFinal.Value);
        }

        var totais = await consulta
            .GroupBy(_ => 1)
            .Select(g => new { Total = g.Count(), Valor = g.Sum(x => x.ValorTotal) })
            .FirstOrDefaultAsync(cancellationToken);
        var totalItems = totais?.Total ?? 0;
        var valorTotal = totais?.Valor ?? 0m;
        var totalPorCartaoBruto = await consulta
            .GroupBy(x => new { x.CartaoId, x.CartaoNome })
            .Select(group => new
            {
                group.Key.CartaoId,
                group.Key.CartaoNome,
                QuantidadeFaturas = group.Count(),
                ValorTotal = group.Sum(x => x.ValorTotal)
            })
            .ToArrayAsync(cancellationToken);

        var totalPorCartao = totalPorCartaoBruto
            .Select(item => new FaturaAgrupamentoResumoResponse(
                item.CartaoId.ToString(),
                item.CartaoNome,
                item.QuantidadeFaturas,
                decimal.Round(item.ValorTotal, 2, MidpointRounding.AwayFromZero)))
            .OrderByDescending(item => item.ValorTotal)
            .ThenBy(item => item.Label)
            .ToArray();

        var totalPorCompetenciaBruto = await consulta
            .GroupBy(x => x.Competencia)
            .Select(group => new
            {
                Competencia = group.Key,
                QuantidadeFaturas = group.Count(),
                ValorTotal = group.Sum(x => x.ValorTotal)
            })
            .ToArrayAsync(cancellationToken);

        var totalPorCompetencia = totalPorCompetenciaBruto
            .Select(item => new FaturaAgrupamentoResumoResponse(
                item.Competencia,
                item.Competencia,
                item.QuantidadeFaturas,
                decimal.Round(item.ValorTotal, 2, MidpointRounding.AwayFromZero)))
            .OrderByDescending(item => item.Chave)
            .ToArray();

        consulta = (query.SortBy ?? string.Empty).ToLowerInvariant() switch
        {
            "cartaonome" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.CartaoNome).ThenByDescending(x => x.Competencia)
                : consulta.OrderBy(x => x.CartaoNome).ThenBy(x => x.Competencia),
            "competencia" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.Competencia).ThenByDescending(x => x.CartaoNome)
                : consulta.OrderBy(x => x.Competencia).ThenBy(x => x.CartaoNome),
            "datafechamento" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.DataFechamento).ThenByDescending(x => x.CartaoNome)
                : consulta.OrderBy(x => x.DataFechamento).ThenBy(x => x.CartaoNome),
            "datavencimento" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.DataVencimento).ThenByDescending(x => x.CartaoNome)
                : consulta.OrderBy(x => x.DataVencimento).ThenBy(x => x.CartaoNome),
            "valortotal" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.ValorTotal).ThenByDescending(x => x.Competencia)
                : consulta.OrderBy(x => x.ValorTotal).ThenBy(x => x.Competencia),
            "statuscodigo" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.Status).ThenByDescending(x => x.DataVencimento)
                : consulta.OrderBy(x => x.Status).ThenBy(x => x.DataVencimento),
            _ => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.DataVencimento).ThenByDescending(x => x.Competencia)
                : consulta.OrderBy(x => x.DataVencimento).ThenBy(x => x.Competencia)
        };

        var ordenarPorQuantidade = string.Equals(query.SortBy, "quantidadeitens", StringComparison.OrdinalIgnoreCase);
        var selecionadas = ordenarPorQuantidade
            ? await consulta.ToArrayAsync(cancellationToken)
            : await consulta.ApplyPagination(query with { SortBy = null }).ToArrayAsync(cancellationToken);

        var contagemItens = await CarregarQuantidadeItensAsync(
            selecionadas.Select(x => new FaturaLookupKey(x.CartaoId, x.Competencia)).ToArray(),
            cancellationToken);

        if (ordenarPorQuantidade)
        {
            // LOG-26: a quantidade de itens é apurada fora do banco (por intervalo de vencimentos de cada
            // cartão); a ordenação e a página são feitas depois da contagem, sobre as faturas filtradas.
            var ordenadas = query.SortDirection == SortDirection.Desc
                ? selecionadas.OrderByDescending(x => contagemItens.GetValueOrDefault(new FaturaLookupKey(x.CartaoId, x.Competencia)))
                    .ThenByDescending(x => x.DataVencimento)
                : selecionadas.OrderBy(x => contagemItens.GetValueOrDefault(new FaturaLookupKey(x.CartaoId, x.Competencia)))
                    .ThenBy(x => x.DataVencimento);
            selecionadas = ordenadas
                .Skip((query.NormalizedPage - 1) * query.NormalizedPageSize)
                .Take(query.NormalizedPageSize)
                .ToArray();
        }

        var contasDaFatura = await CarregarContasDaFaturaAsync(selecionadas.Select(x => x.Id).ToArray(), cancellationToken);

        var items = selecionadas
            .Select(x =>
            {
                var status = MapearStatus(x.Status);
                return new FaturaResumoResponse(
                    x.Id,
                    x.CartaoId,
                    x.CartaoNome,
                    x.Competencia,
                    x.DataFechamento,
                    x.DataVencimento,
                    x.ValorTotal,
                    x.DataPagamento,
                    status.Codigo,
                    status.Nome,
                    contagemItens.GetValueOrDefault(new FaturaLookupKey(x.CartaoId, x.Competencia)),
                    x.ValorConferido,
                    x.ValorDocumento,
                    x.CodigoPagamento,
                    TipoCodigoContrato(x.TipoCodigoPagamento),
                    TipoCodigoDescricao(x.TipoCodigoPagamento),
                    contasDaFatura.TryGetValue(x.Id, out var contaFaturaId) ? contaFaturaId : null);
            })
            .ToArray();

        var paged = PagedResult<FaturaResumoResponse>.Create(items, query.Page, query.PageSize, totalItems);
        return new FaturaListResponse(
            paged.Items,
            paged.Page,
            paged.PageSize,
            paged.TotalItems,
            paged.TotalPages,
            new FaturaListSummaryResponse(
                totalItems,
                decimal.Round(valorTotal, 2, MidpointRounding.AwayFromZero),
                totalPorCartao,
                totalPorCompetencia));
    }

    public async Task<FaturaDetalheResponse?> ObterPorIdAsync(Guid id, CancellationToken cancellationToken)
    {
        var item = await (
            from fatura in dbContext.FaturasCartao.AsNoTracking()
            join cartao in dbContext.Cartoes.AsNoTracking() on fatura.CartaoId equals cartao.Id
            join contaBancaria in dbContext.ContasBancarias.AsNoTracking() on fatura.ContaBancariaPagamentoId equals contaBancaria.Id into contasJoin
            from contaBancaria in contasJoin.DefaultIfEmpty()
            where fatura.Id == id
            select new
            {
                fatura.Id,
                fatura.CartaoId,
                CartaoNome = cartao.Nome,
                fatura.Competencia,
                fatura.DataFechamento,
                fatura.DataVencimento,
                fatura.ValorTotal,
                fatura.ValorConferido,
                fatura.ValorDocumento,
                fatura.DataPagamento,
                fatura.ContaBancariaPagamentoId,
                ContaBancariaPagamentoNome = contaBancaria != null ? contaBancaria.Nome : null,
                fatura.Status,
                fatura.Observacao,
                fatura.CodigoPagamento,
                fatura.TipoCodigoPagamento,
                fatura.CreatedAtUtc,
                fatura.UpdatedAtUtc
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (item is null)
        {
            return null;
        }

        var itens = await ListarItensAsync(item.CartaoId, item.Competencia, pagadorId: null, cancellationToken);
        var status = MapearStatus(item.Status);
        var contasDaFatura = await CarregarContasDaFaturaAsync([item.Id], cancellationToken);

        return new FaturaDetalheResponse(
            item.Id,
            item.CartaoId,
            item.CartaoNome,
            item.Competencia,
            item.DataFechamento,
            item.DataVencimento,
            item.ValorTotal,
            item.DataPagamento,
            item.ContaBancariaPagamentoId,
            item.ContaBancariaPagamentoNome,
            status.Codigo,
            status.Nome,
            item.Observacao,
            itens,
            item.CreatedAtUtc,
            item.UpdatedAtUtc,
            item.ValorConferido,
            item.ValorDocumento,
            item.CodigoPagamento,
            TipoCodigoContrato(item.TipoCodigoPagamento),
            TipoCodigoDescricao(item.TipoCodigoPagamento),
            contasDaFatura.TryGetValue(item.Id, out var contaFaturaId) ? contaFaturaId : null);
    }

    public async Task<FaturaDetalheResponse?> PagarAsync(
        Guid id,
        PagarFaturaRequest request,
        CancellationToken cancellationToken)
    {
        var fatura = await dbContext.FaturasCartao.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (fatura is null)
        {
            return null;
        }

        if (!await dbContext.ContasBancarias.AnyAsync(x => x.Id == request.ContaBancariaPagamentoId, cancellationToken))
        {
            throw ValidationExceptionFactory.Create("ContaBancariaPagamentoId", "Conta bancária de pagamento não encontrada.");
        }

        if (fatura.Status == StatusFaturaCartao.Paga)
        {
            throw ValidationExceptionFactory.Create("Status", "Fatura ja foi paga.");
        }

        if (await dbContext.MovimentacoesFinanceiras.AnyAsync(
                x => x.FaturaCartaoId == fatura.Id &&
                     x.StatusMovimentacaoId != StatusMovimentacao.CanceladaId,
                cancellationToken))
        {
            throw ValidationExceptionFactory.Create("Status", "Pagamento da fatura ja foi registrado.");
        }

        var cartao = await dbContext.Cartoes
            .AsNoTracking()
            .SingleAsync(x => x.Id == fatura.CartaoId, cancellationToken);

        var itensDaFatura = await CarregarItensDaFaturaAsync(fatura, cartao, cancellationToken);

        var contaPagarFatura = await dbContext.ContasPagar
            .SingleOrDefaultAsync(
                x => x.FaturaCartaoId == fatura.Id && !x.CartaoId.HasValue && x.StatusContaId != StatusConta.CanceladaId,
                cancellationToken);

        // Fatura com o total do documento importado pode ser paga antes da revisão dos itens.
        if (itensDaFatura.Count == 0 && !fatura.ValorDocumento.HasValue)
        {
            throw ValidationExceptionFactory.Create("Fatura", "Não há itens para pagamento nesta fatura.");
        }

        if (fatura.ValorTotal <= 0)
        {
            throw ValidationExceptionFactory.Create("Fatura", "A fatura não tem saldo a pagar (créditos cobrem as compras).");
        }

        try
        {
            fatura.Pagar(request.DataPagamento, request.ContaBancariaPagamentoId, request.Observacao);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            throw ValidationExceptionFactory.Create("Request", exception.Message);
        }

        foreach (var conta in itensDaFatura.Where(x => x.StatusContaId != StatusConta.LiquidadaId))
        {
            conta.Liquidar(request.DataPagamento, request.ContaBancariaPagamentoId);
        }

        if (contaPagarFatura is not null && contaPagarFatura.StatusContaId != StatusConta.LiquidadaId)
        {
            contaPagarFatura.Liquidar(request.DataPagamento, request.ContaBancariaPagamentoId);
            dbContext.MovimentacoesFinanceiras.Add(
                MovimentacaoFinanceira.CriarLiquidacaoContaPagar(
                    contaPagarFatura.Id,
                    request.ContaBancariaPagamentoId,
                    request.DataPagamento,
                    contaPagarFatura.ValorLiquido,
                    StatusMovimentacao.EfetivadaId,
                    request.Observacao ?? $"Pagamento da fatura {fatura.Competencia}",
                    fatura.Id));
        }
        else
        {
            dbContext.MovimentacoesFinanceiras.Add(
                MovimentacaoFinanceira.CriarPagamentoFatura(
                    fatura.Id,
                    request.ContaBancariaPagamentoId,
                    request.DataPagamento,
                    fatura.ValorTotal,
                    StatusMovimentacao.EfetivadaId,
                    request.Observacao ?? $"Pagamento da fatura {fatura.Competencia}"));
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return await ObterPorIdAsync(id, cancellationToken);
    }

    public Task<FaturaDetalheResponse?> FecharAsync(Guid id, CancellationToken cancellationToken) =>
        FecharAsync(id, codigoPagamento: null, cancellationToken);

    /// <summary>
    /// Fecha a fatura e, se informado, grava o código de pagamento (mesma regra de
    /// <see cref="DefinirCodigoPagamentoAsync"/>). Código inválido barra o fechamento inteiro.
    /// </summary>
    public async Task<FaturaDetalheResponse?> FecharAsync(Guid id, string? codigoPagamento, CancellationToken cancellationToken)
    {
        var codigo = InterpretarCodigo(codigoPagamento);
        var fatura = await dbContext.FaturasCartao.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (fatura is null)
        {
            return null;
        }

        try
        {
            fatura.Fechar();
        }
        catch (InvalidOperationException exception)
        {
            throw ValidationExceptionFactory.Create("Status", exception.Message);
        }

        var cartao = await dbContext.Cartoes
            .AsNoTracking()
            .SingleAsync(x => x.Id == fatura.CartaoId, cancellationToken);

        if (cartao.RecebedorPadraoFaturaId.HasValue && cartao.FormaPagamentoPadraoFaturaId.HasValue && fatura.ValorTotal > 0)
        {
            var contaPagarExistente = await dbContext.ContasPagar
                .AnyAsync(x => x.FaturaCartaoId == fatura.Id && !x.CartaoId.HasValue && x.StatusContaId != StatusConta.CanceladaId, cancellationToken);

            if (!contaPagarExistente)
            {
                var contaPagar = ContaPagar.CriarParaFatura(
                    cartao.RecebedorPadraoFaturaId.Value,
                    fatura.DataVencimento,
                    cartao.FormaPagamentoPadraoFaturaId.Value,
                    fatura.ValorTotal,
                    $"Fatura {cartao.Nome} — {fatura.Competencia}",
                    DataReferencia.Hoje(clock));
                contaPagar.VincularFaturaCartao(fatura.Id);
                // A conta da fatura nasce com o mesmo código da fatura (informado agora ou mantido).
                contaPagar.DefinirCodigoPagamento(codigo ?? CodigoGravado(fatura));
                dbContext.ContasPagar.Add(contaPagar);
            }
        }

        if (codigo is not null)
        {
            fatura.DefinirCodigoPagamento(codigo);
            await EspelharCodigoNaContaDaFaturaAsync(fatura, cancellationToken);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return await ObterPorIdAsync(id, cancellationToken);
    }

    /// <summary>
    /// Grava, troca ou remove (nulo/vazio) o código de pagamento da fatura fechada ou paga. Usa a
    /// mesma detecção/validação das contas a pagar (<see cref="CodigoPagamento.Analisar"/>). Não
    /// altera valor, status nem itens; a conta a pagar consolidada da fatura, quando existe,
    /// recebe o mesmo código. Tela (API) e MCP (gerenciar_fatura e alterar_lancamento na conta da
    /// fatura) passam por aqui.
    /// </summary>
    public async Task<FaturaDetalheResponse?> DefinirCodigoPagamentoAsync(
        Guid id, string? codigoPagamento, CancellationToken cancellationToken)
    {
        var codigo = InterpretarCodigo(codigoPagamento);
        var fatura = await dbContext.FaturasCartao.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (fatura is null)
        {
            return null;
        }

        try
        {
            fatura.DefinirCodigoPagamento(codigo);
        }
        catch (InvalidOperationException exception)
        {
            throw ValidationExceptionFactory.Create("CodigoPagamento", exception.Message);
        }

        await EspelharCodigoNaContaDaFaturaAsync(fatura, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
        return await ObterPorIdAsync(id, cancellationToken);
    }

    private async Task EspelharCodigoNaContaDaFaturaAsync(FaturaCartao fatura, CancellationToken cancellationToken)
    {
        var contaDaFatura = await ContasDaFatura(dbContext.ContasPagar, [fatura.Id]).FirstOrDefaultAsync(cancellationToken);
        contaDaFatura?.DefinirCodigoPagamento(CodigoGravado(fatura));
    }

    private static CodigoPagamento? CodigoGravado(FaturaCartao fatura) =>
        fatura.CodigoPagamento is null ? null : CodigoPagamento.Analisar(fatura.CodigoPagamento);

    private static CodigoPagamento? InterpretarCodigo(string? codigoPagamento)
    {
        try
        {
            return CodigoPagamentoContaHelper.Interpretar(codigoPagamento);
        }
        catch (ArgumentException exception)
        {
            throw ValidationExceptionFactory.Create("CodigoPagamento", exception.Message.Split(" (Parameter", 2)[0]);
        }
    }

    public static string? TipoCodigoContrato(TipoCodigoPagamento? tipo) =>
        tipo.HasValue ? CodigoPagamentoContaHelper.TipoContrato(tipo.Value) : null;

    public static string? TipoCodigoDescricao(TipoCodigoPagamento? tipo) =>
        tipo.HasValue ? CodigoPagamento.DescreverTipo(tipo.Value) : null;

    /// <summary>Conta a pagar consolidada (não cancelada) de cada fatura, quando existe.</summary>
    public async Task<Dictionary<Guid, Guid?>> CarregarContasDaFaturaAsync(
        IReadOnlyCollection<Guid> faturaIds, CancellationToken cancellationToken)
    {
        if (faturaIds.Count == 0) return [];
        var ids = faturaIds.ToArray();
        var contas = await ContasDaFatura(dbContext.ContasPagar.AsNoTracking(), ids)
            .Select(x => new { FaturaId = x.FaturaCartaoId!.Value, x.Id })
            .ToArrayAsync(cancellationToken);
        // A consulta já vem na ordem canônica: a primeira de cada fatura é a mesma que o espelho usa.
        return contas.GroupBy(x => x.FaturaId).ToDictionary(g => g.Key, g => (Guid?)g.First().Id);
    }

    /// <summary>
    /// Conta a pagar consolidada (não cancelada) das faturas, na ordem canônica (mais antiga primeiro).
    /// Carga (detalhe/listagem), espelho do código e reabertura usam a mesma consulta e a mesma
    /// semântica (a primeira da ordem), para nunca apontarem contas diferentes.
    /// </summary>
    private static IQueryable<ContaPagar> ContasDaFatura(IQueryable<ContaPagar> contas, IReadOnlyCollection<Guid> faturaIds) =>
        contas
            .Where(x => x.FaturaCartaoId.HasValue && faturaIds.Contains(x.FaturaCartaoId.Value)
                        && !x.CartaoId.HasValue && x.StatusContaId != StatusConta.CanceladaId)
            .OrderBy(x => x.CreatedAtUtc)
            .ThenBy(x => x.Id);

    public async Task<FaturaDetalheResponse?> ReabrirAsync(Guid id, CancellationToken cancellationToken)
    {
        var fatura = await dbContext.FaturasCartao.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (fatura is null)
        {
            return null;
        }

        var contaPagarFatura = await ContasDaFatura(dbContext.ContasPagar, [fatura.Id]).FirstOrDefaultAsync(cancellationToken);

        if (contaPagarFatura is not null && contaPagarFatura.StatusContaId == StatusConta.LiquidadaId)
        {
            throw ValidationExceptionFactory.Create("Status", "Não é possível reabrir a fatura pois a conta a pagar já foi liquidada. Estorne o pagamento primeiro.");
        }

        try
        {
            fatura.Reabrir();
        }
        catch (InvalidOperationException exception)
        {
            throw ValidationExceptionFactory.Create("Status", exception.Message);
        }

        if (contaPagarFatura is not null)
        {
            // Movimentações estornadas continuam referenciando a obrigação antiga.
            // Cancelar preserva esse histórico e permite consolidar novamente ao fechar.
            // O código de pagamento sai junto com o da fatura (limpo em FaturaCartao.Reabrir):
            // boleto/Pix antigo não pode reaparecer em lugar nenhum.
            contaPagarFatura.DefinirCodigoPagamento(null);
            contaPagarFatura.Cancelar();
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return await ObterPorIdAsync(id, cancellationToken);
    }

    public async Task<FaturaDetalheResponse?> EstornarAsync(Guid id, CancellationToken cancellationToken)
    {
        var fatura = await dbContext.FaturasCartao.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (fatura is null)
        {
            return null;
        }

        try
        {
            fatura.ReabrirPagamento(DataReferencia.Hoje(clock));
        }
        catch (InvalidOperationException exception)
        {
            throw ValidationExceptionFactory.Create("Status", exception.Message);
        }

        var movimentos = await dbContext.MovimentacoesFinanceiras
            .Where(x => x.FaturaCartaoId == fatura.Id && x.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
            .ToListAsync(cancellationToken);

        foreach (var movimento in movimentos)
        {
            movimento.Cancelar(StatusMovimentacao.CanceladaId);
        }

        var contaPagarFatura = await ContasDaFatura(dbContext.ContasPagar, [fatura.Id]).FirstOrDefaultAsync(cancellationToken);

        if (contaPagarFatura is not null && contaPagarFatura.StatusContaId == StatusConta.LiquidadaId)
        {
            contaPagarFatura.Estornar();
        }

        var cartao = await dbContext.Cartoes
            .AsNoTracking()
            .SingleAsync(x => x.Id == fatura.CartaoId, cancellationToken);

        var itensDaFatura = (await CarregarItensDaFaturaAsync(fatura, cartao, cancellationToken))
            .Where(x => x.StatusContaId == StatusConta.LiquidadaId)
            .ToArray();

        foreach (var item in itensDaFatura)
        {
            // Compras de cartão voltam para "Em fatura": seguem pertencendo à fatura reaberta.
            item.Estornar();
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return await ObterPorIdAsync(id, cancellationToken);
    }

    public async Task<FaturaItensResponse?> ListarItensPaginadoAsync(
        Guid faturaId,
        FaturaItensQueryRequest query,
        CancellationToken cancellationToken)
    {
        var fatura = await dbContext.FaturasCartao
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == faturaId, cancellationToken);

        if (fatura is null) return null;

        var todos = await ListarItensAsync(fatura.CartaoId, fatura.Competencia, query.PagadorId, cancellationToken);

        var ordenados = (query.SortBy ?? string.Empty).ToLowerInvariant() switch
        {
            "descricao" => query.SortDirection == SortDirection.Desc
                ? todos.OrderByDescending(x => x.Descricao).ToArray()
                : todos.OrderBy(x => x.Descricao).ToArray(),
            "recebedornome" => query.SortDirection == SortDirection.Desc
                ? todos.OrderByDescending(x => x.RecebedorNome).ToArray()
                : todos.OrderBy(x => x.RecebedorNome).ToArray(),
            "pagadornome" => query.SortDirection == SortDirection.Desc
                ? todos.OrderByDescending(x => x.PagadorNome).ToArray()
                : todos.OrderBy(x => x.PagadorNome).ToArray(),
            "valorliquido" or "valor" => query.SortDirection == SortDirection.Desc
                ? todos.OrderByDescending(x => x.ValorLiquido).ToArray()
                : todos.OrderBy(x => x.ValorLiquido).ToArray(),
            "statuscodigo" => query.SortDirection == SortDirection.Desc
                ? todos.OrderByDescending(x => x.StatusCodigo).ToArray()
                : todos.OrderBy(x => x.StatusCodigo).ToArray(),
            "datacompra" => query.SortDirection == SortDirection.Desc
                ? todos.OrderByDescending(x => x.DataCompra).ThenByDescending(x => x.NumeroParcela).ToArray()
                : todos.OrderBy(x => x.DataCompra).ThenBy(x => x.NumeroParcela).ToArray(),
            _ => todos.OrderBy(x => x.DataCompra).ThenBy(x => x.NumeroParcela).ToArray()
        };

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var termo = query.Search.Trim().ToLowerInvariant();
            ordenados = ordenados
                .Where(x => x.Descricao.Contains(termo, StringComparison.OrdinalIgnoreCase)
                         || x.RecebedorNome.Contains(termo, StringComparison.OrdinalIgnoreCase)
                         || (x.PagadorNome?.Contains(termo, StringComparison.OrdinalIgnoreCase) ?? false))
                .ToArray();
        }

        ordenados = AplicarFiltrosItens(ordenados, query);

        var totalItems = ordenados.Length;
        var pageSize = query.NormalizedPageSize > 0 ? query.NormalizedPageSize : 50;
        var page = query.NormalizedPage;
        var totalPages = (int)Math.Ceiling((double)totalItems / pageSize);
        var items = ordenados.Skip((page - 1) * pageSize).Take(pageSize).ToArray();

        return new FaturaItensResponse(items, page, pageSize, totalItems, totalPages);
    }

    private static FaturaItemResponse[] AplicarFiltrosItens(FaturaItemResponse[] itens, FaturaItensQueryRequest query)
    {
        IEnumerable<FaturaItemResponse> filtrados = itens;

        if (!string.IsNullOrWhiteSpace(query.Descricao))
        {
            var termo = SemAcentoMinusculo(query.Descricao.Trim());
            filtrados = filtrados.Where(x => SemAcentoMinusculo(x.Descricao).Contains(termo, StringComparison.Ordinal));
        }

        var recebedorIds = query.RecebedorIds?.Where(id => id != Guid.Empty).ToHashSet() ?? [];
        if (recebedorIds.Count > 0)
            filtrados = filtrados.Where(x => x.RecebedorId.HasValue && recebedorIds.Contains(x.RecebedorId.Value));

        var pagadorIds = query.PagadorIds?.Where(id => id != Guid.Empty).ToHashSet() ?? [];
        if (pagadorIds.Count > 0)
            filtrados = filtrados.Where(x => x.PagadorId.HasValue && pagadorIds.Contains(x.PagadorId.Value));

        if (query.DataInicial.HasValue)
            filtrados = filtrados.Where(x => x.DataCompra >= query.DataInicial.Value);
        if (query.DataFinal.HasValue)
            filtrados = filtrados.Where(x => x.DataCompra <= query.DataFinal.Value);
        if (query.ValorMinimo.HasValue)
            filtrados = filtrados.Where(x => x.ValorLiquido >= query.ValorMinimo.Value);
        if (query.ValorMaximo.HasValue)
            filtrados = filtrados.Where(x => x.ValorLiquido <= query.ValorMaximo.Value);
        if (query.GerouReembolso.HasValue)
            filtrados = filtrados.Where(x => x.GerouReembolso == query.GerouReembolso.Value);
        if (query.Parcelado.HasValue)
            filtrados = filtrados.Where(x => (x.QuantidadeParcelas > 1) == query.Parcelado.Value);
        if (query.EhRecorrente.HasValue)
            filtrados = filtrados.Where(x => x.EhRecorrente == query.EhRecorrente.Value);

        return filtrados as FaturaItemResponse[] ?? filtrados.ToArray();
    }

    private static string SemAcentoMinusculo(string texto)
    {
        var decomposto = texto.Normalize(System.Text.NormalizationForm.FormD);
        var semMarcas = new string(decomposto
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .ToArray());
        return semMarcas.ToLowerInvariant();
    }

    private async Task<IReadOnlyCollection<FaturaItemResponse>> ListarItensAsync(
        Guid cartaoId,
        string competencia,
        Guid? pagadorId,
        CancellationToken cancellationToken)
    {
        var cartao = await dbContext.Cartoes
            .AsNoTracking()
            .SingleAsync(x => x.Id == cartaoId, cancellationToken);

        var contas = await (
            from conta in dbContext.ContasPagar.AsNoTracking()
                .DaCompetencia(cartaoId, competencia, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura)
            join recebedor in dbContext.Pessoas.AsNoTracking() on conta.RecebedorId equals recebedor.Id
            join status in dbContext.StatusContas.AsNoTracking() on conta.StatusContaId equals status.Id
            join pagador in dbContext.Pessoas.AsNoTracking() on conta.PagadorId equals pagador.Id into pagJoin
            from pagador in pagJoin.DefaultIfEmpty()
            where !conta.RemovidaDaFatura
            select new
            {
                conta.Id,
                conta.Descricao,
                RecebedorNome = recebedor.Nome,
                PagadorNome = (string?)pagador.Nome,
                conta.PagadorId,
                conta.RecebedorId,
                EhRecorrente = conta.EhRecorrente || conta.RegraRecorrenciaId != null,
                conta.DataEmissao,
                conta.DataCompra,
                conta.DataVencimento,
                conta.ValorLiquido,
                StatusCodigo = status.Codigo,
                conta.GrupoReembolsoId,
                conta.NumeroParcela,
                conta.QuantidadeParcelas,
                EhCancelada = conta.StatusContaId == StatusConta.CanceladaId
            })
            .ToArrayAsync(cancellationToken);

        var filtrados = contas
            .Where(conta => !pagadorId.HasValue || conta.PagadorId == pagadorId)
            .OrderBy(conta => conta.DataEmissao)
            .ThenBy(conta => conta.NumeroParcela)
            .ToArray();

        var reembolsos = await CarregarReembolsosAsync(
            filtrados.Where(c => c.GrupoReembolsoId.HasValue).Select(c => (c.Id, c.GrupoReembolsoId!.Value)).ToArray(),
            cancellationToken);

        var resultado = new List<FaturaItemResponse>(filtrados.Length);
        foreach (var conta in filtrados)
        {
            var reembolsoIds = reembolsos.GetValueOrDefault(conta.Id);
            // PRD-01: o cancelado entra como o par compra + estorno (soma zero), para a soma dos itens
            // bater com o total da fatura, que já exclui cancelados.
            resultado.Add(new FaturaItemResponse(
                conta.Id,
                conta.Descricao,
                conta.RecebedorNome,
                conta.PagadorNome,
                conta.DataCompra ?? conta.DataEmissao,
                conta.ValorLiquido,
                conta.StatusCodigo,
                conta.NumeroParcela,
                conta.QuantidadeParcelas,
                GerouReembolso: reembolsoIds is { Count: > 0 },
                ReembolsoContaReceberIds: reembolsoIds ?? [],
                EhRecorrente: conta.EhRecorrente,
                RecebedorId: conta.RecebedorId,
                PagadorId: conta.PagadorId));

            if (conta.EhCancelada)
            {
                resultado.Add(new FaturaItemResponse(
                    conta.Id,
                    $"Estorno: {conta.Descricao}",
                    conta.RecebedorNome,
                    conta.PagadorNome,
                    conta.DataCompra ?? conta.DataEmissao,
                    -conta.ValorLiquido,
                    "ESTORNO",
                    conta.NumeroParcela,
                    conta.QuantidadeParcelas,
                    EhEstorno: true,
                    EhRecorrente: conta.EhRecorrente,
                    RecebedorId: conta.RecebedorId,
                    PagadorId: conta.PagadorId));
            }
        }

        return resultado;
    }

    /// <summary>
    /// Contas a receber ativas do reembolso de cada item, numa única consulta (sem N+1). Prefere as
    /// vinculadas à própria parcela; sem vínculo direto, usa as do grupo de reembolso.
    /// </summary>
    private async Task<Dictionary<Guid, IReadOnlyList<Guid>>> CarregarReembolsosAsync(
        IReadOnlyCollection<(Guid ContaPagarId, Guid GrupoReembolsoId)> itens,
        CancellationToken cancellationToken)
    {
        if (itens.Count == 0) return [];

        var grupos = itens.Select(i => i.GrupoReembolsoId).Distinct().ToArray();
        var receber = await dbContext.ContasReceber
            .AsNoTracking()
            .WhereIn(x => x.GrupoReembolsoId, grupos)
            .Where(x => x.StatusContaId != StatusConta.CanceladaId)
            .Select(x => new { x.Id, GrupoReembolsoId = x.GrupoReembolsoId!.Value, x.ContaVinculadaId, x.NumeroParcela, x.DataVencimento })
            .ToArrayAsync(cancellationToken);

        var porGrupo = receber
            .OrderBy(x => x.DataVencimento).ThenBy(x => x.NumeroParcela)
            .GroupBy(x => x.GrupoReembolsoId)
            .ToDictionary(g => g.Key, g => g.ToArray());

        var resultado = new Dictionary<Guid, IReadOnlyList<Guid>>();
        foreach (var (contaPagarId, grupo) in itens)
        {
            if (!porGrupo.TryGetValue(grupo, out var contas)) continue;
            var diretas = contas.Where(c => c.ContaVinculadaId == contaPagarId).Select(c => c.Id).ToArray();
            resultado[contaPagarId] = diretas.Length > 0 ? diretas : contas.Select(c => c.Id).ToArray();
        }

        return resultado;
    }

    private async Task<Dictionary<FaturaLookupKey, int>> CarregarQuantidadeItensAsync(
        IReadOnlyCollection<FaturaLookupKey> chaves,
        CancellationToken cancellationToken)
    {
        if (chaves.Count == 0)
        {
            return [];
        }

        var cartaoIds = chaves.Select(chave => chave.CartaoId).Distinct().ToArray();

        var cartoes = await dbContext.Cartoes
            .AsNoTracking()
            .WhereIn(x => x.Id, cartaoIds)
            .Select(x => new CartaoProjection(x.Id, x.DiaFechamentoFatura, x.DiaVencimentoFatura))
            .ToDictionaryAsync(x => x.Id, cancellationToken);

        var intervalos = chaves
            .Where(chave => cartoes.ContainsKey(chave.CartaoId))
            .Select(chave => FaturaCartaoCompetencia.IntervaloDeVencimentos(
                chave.Competencia,
                cartoes[chave.CartaoId].DiaFechamentoFatura,
                cartoes[chave.CartaoId].DiaVencimentoFatura))
            .ToArray();
        if (intervalos.Length == 0)
        {
            return [];
        }

        var vencimentoInicial = intervalos.Min(x => x.Inicio);
        var vencimentoFinal = intervalos.Max(x => x.Fim);

        var contas = await dbContext.ContasPagar
            .AsNoTracking()
            .Where(x => x.CartaoId.HasValue && x.StatusContaId != StatusConta.CanceladaId &&
                        x.DataVencimento >= vencimentoInicial && x.DataVencimento <= vencimentoFinal)
            .WhereIn(x => x.CartaoId!.Value, cartaoIds)
            .Select(x => new { x.CartaoId, x.DataVencimento })
            .ToArrayAsync(cancellationToken);

        return contas
            .Select(conta =>
            {
                var cartao = cartoes[conta.CartaoId!.Value];
                var competencia = FaturaCartaoCompetencia.CalcularPorDataVencimento(
                    conta.DataVencimento,
                    cartao.DiaFechamentoFatura,
                    cartao.DiaVencimentoFatura);
                return new FaturaLookupKey(conta.CartaoId.Value, competencia.Competencia);
            })
            .Where(chaves.Contains)
            .GroupBy(x => x)
            .ToDictionary(x => x.Key, x => x.Count());
    }

    /// <summary>
    /// Compras (rastreadas) que compõem a fatura, pela regra única de <see cref="ItensDaFatura"/> — a
    /// mesma da sincronização (<see cref="FaturaCartaoSincronizador"/>).
    /// </summary>
    private Task<List<ContaPagar>> CarregarItensDaFaturaAsync(
        FaturaCartao fatura,
        Cartao cartao,
        CancellationToken cancellationToken) =>
        dbContext.ContasPagar.ItensAtivos(fatura, cartao).ToListAsync(cancellationToken);

    private static StatusFaturaCartao NormalizarStatus(string statusCodigo)
    {
        return statusCodigo.Trim().ToUpperInvariant() switch
        {
            "ABERTA" => StatusFaturaCartao.Aberta,
            "PAGA" => StatusFaturaCartao.Paga,
            "FECHADA" => StatusFaturaCartao.Fechada,
            _ => throw ValidationExceptionFactory.Create("StatusCodigo", "Status de fatura inválido.")
        };
    }

    private static (string Codigo, string Nome) MapearStatus(StatusFaturaCartao status)
    {
        return status switch
        {
            StatusFaturaCartao.Aberta => ("ABERTA", "Aberta"),
            StatusFaturaCartao.Paga => ("PAGA", "Paga"),
            StatusFaturaCartao.Fechada => ("FECHADA", "Fechada"),
            _ => throw new ArgumentOutOfRangeException(nameof(status))
        };
    }

    private sealed record CartaoProjection(Guid Id, int DiaFechamentoFatura, int DiaVencimentoFatura);

    private sealed record FaturaLookupKey(Guid CartaoId, string Competencia);
}
