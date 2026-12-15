using ControleFinanceiro.Application.Common.Extensions;
using ControleFinanceiro.Application.Common.Pagination;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.PlanejamentoCompras;
using ControleFinanceiro.Domain.Cadastros.ContasGerenciais;
using ControleFinanceiro.Domain.PlanejamentoCompras;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.PlanejamentoCompras;

public sealed class PlanejamentoCompraAppService(IAppDbContext dbContext, IContaPagarCommandService contaPagarCommands)
{
    public async Task<CompraPlanejadaListResponse> ListarAsync(
        CompraPlanejadaListQueryRequest query,
        CancellationToken cancellationToken)
    {
        var consulta =
            from compra in dbContext.ComprasPlanejadas.AsNoTracking()
            join contaGerencial in dbContext.ContasGerenciais.AsNoTracking() on compra.ContaGerencialId equals contaGerencial.Id into contasGerenciaisJoin
            from contaGerencial in contasGerenciaisJoin.DefaultIfEmpty()
            join pagador in dbContext.Pessoas.AsNoTracking() on compra.PagadorId equals pagador.Id into pagadoresJoin
            from pagador in pagadoresJoin.DefaultIfEmpty()
            join contaPagar in dbContext.ContasPagar.AsNoTracking() on compra.ContaPagarGeradaId equals contaPagar.Id into contasPagarJoin
            from contaPagar in contasPagarJoin.DefaultIfEmpty()
            select new
            {
                compra.Id,
                compra.Titulo,
                compra.ValorEstimado,
                compra.DataDesejada,
                compra.Prioridade,
                compra.Status,
                compra.Parcelavel,
                compra.QuantidadeParcelasDesejada,
                compra.ContaGerencialId,
                ContaGerencialDescricao = contaGerencial != null ? contaGerencial.Descricao : "Conta gerencial indisponível",
                compra.PagadorId,
                PagadorNome = pagador != null ? pagador.Nome : "Pagador indisponível",
                compra.Link,
                ContaPagarGeradaId = contaPagar != null && !contaPagar.CartaoId.HasValue ? compra.ContaPagarGeradaId : null,
                ConvertidaEmContaPagarEmUtc = contaPagar != null && !contaPagar.CartaoId.HasValue ? compra.ConvertidaEmContaPagarEmUtc : null
            };

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var termo = PadraoLike.Contem(query.Search);
            consulta = consulta.Where(x =>
                EF.Functions.Like(x.Titulo.ToLower(), termo, PadraoLike.Escape) ||
                EF.Functions.Like(x.ContaGerencialDescricao.ToLower(), termo, PadraoLike.Escape) ||
                EF.Functions.Like(x.PagadorNome.ToLower(), termo, PadraoLike.Escape) ||
                (x.Link != null && EF.Functions.Like(x.Link.ToLower(), termo, PadraoLike.Escape)));
        }

        if (!string.IsNullOrWhiteSpace(query.Prioridade))
        {
            var prioridade = ParsePrioridade(query.Prioridade);
            consulta = consulta.Where(x => x.Prioridade == prioridade);
        }

        if (query.Prioridades is { Count: > 0 })
        {
            var prioridades = query.Prioridades.Select(ParsePrioridade).ToArray();
            consulta = consulta.Where(x => prioridades.Contains(x.Prioridade));
        }

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            var status = ParseStatus(query.Status);
            consulta = consulta.Where(x => x.Status == status);
        }

        if (query.Statuses is { Count: > 0 })
        {
            var statuses = query.Statuses.Select(ParseStatus).ToArray();
            consulta = consulta.Where(x => statuses.Contains(x.Status));
        }

        if (query.PagadorId.HasValue)
        {
            consulta = consulta.Where(x => x.PagadorId == query.PagadorId.Value);
        }

        if (query.ContaGerencialId.HasValue)
        {
            consulta = consulta.Where(x => x.ContaGerencialId == query.ContaGerencialId.Value);
        }

        if (query.Parcelavel.HasValue)
        {
            consulta = consulta.Where(x => x.Parcelavel == query.Parcelavel.Value);
        }

        if (query.DataDesejadaInicial.HasValue)
        {
            consulta = consulta.Where(x => x.DataDesejada.HasValue && x.DataDesejada.Value >= query.DataDesejadaInicial.Value);
        }

        if (query.DataDesejadaFinal.HasValue)
        {
            consulta = consulta.Where(x => x.DataDesejada.HasValue && x.DataDesejada.Value <= query.DataDesejadaFinal.Value);
        }

        if (query.ValorEstimadoMin.HasValue)
        {
            consulta = consulta.Where(x => x.ValorEstimado >= query.ValorEstimadoMin.Value);
        }

        if (query.ValorEstimadoMax.HasValue)
        {
            consulta = consulta.Where(x => x.ValorEstimado <= query.ValorEstimadoMax.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.Link))
        {
            var link = PadraoLike.Contem(query.Link);
            consulta = consulta.Where(x => x.Link != null && EF.Functions.Like(x.Link.ToLower(), link, PadraoLike.Escape));
        }

        consulta = (query.SortBy ?? string.Empty).ToLowerInvariant() switch
        {
            "titulo" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.Titulo)
                : consulta.OrderBy(x => x.Titulo),
            "valorestimado" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.ValorEstimado).ThenByDescending(x => x.Titulo)
                : consulta.OrderBy(x => x.ValorEstimado).ThenBy(x => x.Titulo),
            "prioridade" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.Prioridade).ThenByDescending(x => x.Titulo)
                : consulta.OrderBy(x => x.Prioridade).ThenBy(x => x.Titulo),
            "status" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.Status).ThenByDescending(x => x.Titulo)
                : consulta.OrderBy(x => x.Status).ThenBy(x => x.Titulo),
            "contagerencialdescricao" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.ContaGerencialDescricao).ThenByDescending(x => x.Titulo)
                : consulta.OrderBy(x => x.ContaGerencialDescricao).ThenBy(x => x.Titulo),
            "pagadornome" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.PagadorNome).ThenByDescending(x => x.Titulo)
                : consulta.OrderBy(x => x.PagadorNome).ThenBy(x => x.Titulo),
            "quantidadeparcelasdesejada" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.QuantidadeParcelasDesejada).ThenByDescending(x => x.Titulo)
                : consulta.OrderBy(x => x.QuantidadeParcelasDesejada).ThenBy(x => x.Titulo),
            _ => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.DataDesejada).ThenByDescending(x => x.Titulo)
                : consulta.OrderBy(x => x.DataDesejada).ThenBy(x => x.Titulo)
        };

        var totais = await consulta
            .GroupBy(_ => 1)
            .Select(g => new { Total = g.Count(), Valor = g.Sum(x => x.ValorEstimado) })
            .FirstOrDefaultAsync(cancellationToken);
        var totalItems = totais?.Total ?? 0;
        var valorTotalEstimado = totais?.Valor ?? 0m;
        var items = await consulta
            .ApplyPagination(query)
            .Select(x => new CompraPlanejadaResumoResponse(
                x.Id,
                x.Titulo,
                x.ValorEstimado,
                x.DataDesejada,
                x.Prioridade.ToString(),
                x.Status.ToString(),
                x.Parcelavel,
                x.QuantidadeParcelasDesejada,
                x.ContaGerencialId,
                x.ContaGerencialDescricao,
                x.PagadorId,
                x.PagadorNome,
                x.Link,
                x.ContaPagarGeradaId,
                x.ConvertidaEmContaPagarEmUtc))
            .ToListAsync(cancellationToken);

        var paged = PagedResult<CompraPlanejadaResumoResponse>.Create(items, query.Page, query.PageSize, totalItems);
        return new CompraPlanejadaListResponse(
            paged.Items,
            paged.Page,
            paged.PageSize,
            paged.TotalItems,
            paged.TotalPages,
            new CompraPlanejadaListSummaryResponse(
                totalItems,
                decimal.Round(valorTotalEstimado, 2, MidpointRounding.AwayFromZero)));
    }

    public async Task<CompraPlanejadaDetalheResponse?> ObterPorIdAsync(Guid id, CancellationToken cancellationToken)
    {
        return await (
            from compra in dbContext.ComprasPlanejadas.AsNoTracking()
            join contaGerencial in dbContext.ContasGerenciais.AsNoTracking() on compra.ContaGerencialId equals contaGerencial.Id into contasGerenciaisJoin
            from contaGerencial in contasGerenciaisJoin.DefaultIfEmpty()
            join pagador in dbContext.Pessoas.AsNoTracking() on compra.PagadorId equals pagador.Id into pagadoresJoin
            from pagador in pagadoresJoin.DefaultIfEmpty()
            join contaPagar in dbContext.ContasPagar.AsNoTracking() on compra.ContaPagarGeradaId equals contaPagar.Id into contasPagarJoin
            from contaPagar in contasPagarJoin.DefaultIfEmpty()
            where compra.Id == id
            select new CompraPlanejadaDetalheResponse(
                compra.Id,
                compra.Titulo,
                compra.Descricao,
                compra.ValorEstimado,
                compra.DataDesejada,
                compra.Prioridade.ToString(),
                compra.Status.ToString(),
                compra.Parcelavel,
                compra.QuantidadeParcelasDesejada,
                compra.ContaGerencialId,
                contaGerencial != null ? contaGerencial.Descricao : "Conta gerencial indisponível",
                compra.PagadorId,
                pagador != null ? pagador.Nome : "Pagador indisponível",
                compra.Link,
                compra.Observacao,
                contaPagar != null && !contaPagar.CartaoId.HasValue ? compra.ContaPagarGeradaId : null,
                contaPagar != null && !contaPagar.CartaoId.HasValue ? compra.ConvertidaEmContaPagarEmUtc : null,
                compra.CreatedAtUtc,
                compra.UpdatedAtUtc))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<CompraPlanejadaDetalheResponse> CriarAsync(
        CriarCompraPlanejadaRequest request,
        CancellationToken cancellationToken)
    {
        await ValidarReferenciasAsync(request.ContaGerencialId, request.PagadorId, cancellationToken);

        PlanejamentoCompra compra;

        try
        {
            compra = PlanejamentoCompra.Criar(
                request.Titulo,
                request.Descricao,
                request.ValorEstimado,
                request.DataDesejada,
                ParsePrioridade(request.Prioridade),
                request.Parcelavel,
                request.QuantidadeParcelasDesejada,
                request.ContaGerencialId,
                request.PagadorId,
                request.Link,
                request.Observacao);
        }
        catch (Exception exception) when (exception is ArgumentException or ArgumentOutOfRangeException)
        {
            throw ConverterParaValidacao(exception);
        }

        AplicarStatus(compra, ParseStatus(request.Status));
        dbContext.ComprasPlanejadas.Add(compra);
        await dbContext.SaveChangesAsync(cancellationToken);

        return await ObterPorIdAsync(compra.Id, cancellationToken)
            ?? throw new InvalidOperationException("Compra planejada criada não foi encontrada.");
    }

    public async Task<CompraPlanejadaDetalheResponse?> AtualizarAsync(
        Guid id,
        AtualizarCompraPlanejadaRequest request,
        CancellationToken cancellationToken)
    {
        var compra = await dbContext.ComprasPlanejadas.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (compra is null)
        {
            return null;
        }

        if (compra.Status == StatusPlanejamentoCompra.Comprada || compra.ContaPagarGeradaId.HasValue)
        {
            throw ValidationExceptionFactory.Create("Status", "Compra planejada já realizada não pode ser editada.");
        }

        await ValidarReferenciasAsync(request.ContaGerencialId, request.PagadorId, cancellationToken);

        try
        {
            compra.Atualizar(
                request.Titulo,
                request.Descricao,
                request.ValorEstimado,
                request.DataDesejada,
                ParsePrioridade(request.Prioridade),
                request.Parcelavel,
                request.QuantidadeParcelasDesejada,
                request.ContaGerencialId,
                request.PagadorId,
                request.Link,
                request.Observacao);
        }
        catch (Exception exception) when (exception is ArgumentException or ArgumentOutOfRangeException)
        {
            throw ConverterParaValidacao(exception);
        }

        AplicarStatus(compra, ParseStatus(request.Status));
        await dbContext.SaveChangesAsync(cancellationToken);
        return await ObterPorIdAsync(id, cancellationToken);
    }

    /// <summary>
    /// Muda só o status (comprar, cancelar, reverter) pela transição do agregado — o mesmo caminho
    /// usado pela edição da tela, sem exigir os demais campos (usado pelo agente; ARQ-01).
    /// </summary>
    public async Task<CompraPlanejadaDetalheResponse?> AlterarStatusAsync(
        Guid id,
        string status,
        CancellationToken cancellationToken)
    {
        var compra = await dbContext.ComprasPlanejadas.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (compra is null)
        {
            return null;
        }

        AplicarStatus(compra, ParseStatus(status));
        await dbContext.SaveChangesAsync(cancellationToken);
        return await ObterPorIdAsync(id, cancellationToken);
    }

    public async Task<CompraPlanejadaDetalheResponse?> RealizarAsync(
        Guid id,
        RealizarCompraPlanejadaRequest request,
        CancellationToken cancellationToken)
    {
        var compra = await dbContext.ComprasPlanejadas.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (compra is null)
        {
            return null;
        }

        if (compra.Status != StatusPlanejamentoCompra.Planejada || compra.ContaPagarGeradaId.HasValue)
        {
            throw ValidationExceptionFactory.Create("Status", "Compra planejada já foi realizada ou cancelada.");
        }

        if (request.QuantidadeParcelas < 1)
        {
            throw ValidationExceptionFactory.Create("QuantidadeParcelas", "Quantidade de parcelas deve ser maior que zero.");
        }

        if (request.QuantidadeParcelas > 1 && !compra.Parcelavel)
        {
            throw ValidationExceptionFactory.Create("QuantidadeParcelas", "Esta compra planejada não está marcada como parcelável.");
        }

        if (request.ValorCompra is <= 0)
        {
            throw ValidationExceptionFactory.Create("ValorCompra", "O valor da compra deve ser maior que zero.");
        }

        var valorCompra = request.ValorCompra ?? compra.ValorEstimado;

        var formaPagamento = await dbContext.FormasPagamento
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == request.FormaPagamentoId, cancellationToken);

        if (formaPagamento is null)
        {
            throw ValidationExceptionFactory.Create("FormaPagamentoId", "Forma de pagamento não encontrada.");
        }

        if (!formaPagamento.EhCartao && !request.DataVencimento.HasValue && !formaPagamento.BaixarAutomaticamente)
        {
            throw ValidationExceptionFactory.Create("DataVencimento", "Informe a data de vencimento para formas sem baixa automática.");
        }

        await contaPagarCommands.CriarAsync(
            new CriarContaPagarRequest(
                compra.Id,
                request.NumeroDocumento,
                request.DataCompra,
                compra.PagadorId,
                request.RecebedorId,
                request.DataVencimento ?? request.DataCompra,
                request.FormaPagamentoId,
                request.CartaoId,
                request.ContaBancariaId,
                formaPagamento.BaixarAutomaticamente && !formaPagamento.EhCartao ? request.DataCompra : null,
                valorCompra,
                0m,
                0m,
                0m,
                request.QuantidadeParcelas,
                string.IsNullOrWhiteSpace(request.Descricao) ? compra.Titulo : request.Descricao.Trim(),
                string.IsNullOrWhiteSpace(request.Observacao) ? compra.Observacao : request.Observacao.Trim(),
                [new RateioRequest(compra.ContaGerencialId, valorCompra)],
                null),
            cancellationToken);

        return await ObterPorIdAsync(id, cancellationToken);
    }

    private async Task ValidarReferenciasAsync(Guid contaGerencialId, Guid pagadorId, CancellationToken cancellationToken)
    {
        await ContaGerencialLancamentoValidator.ValidarContaLancavelPorTipoAsync(
            dbContext,
            contaGerencialId,
            TipoContaGerencial.Despesa,
            "ContaGerencialId",
            "Conta gerencial não encontrada.",
            "Somente contas gerenciais filhas podem ser usadas no planejador de compras.",
            "Compras planejadas aceitam apenas contas gerenciais de despesa.",
            cancellationToken);

        var pagador = await dbContext.Pessoas.AsNoTracking()
            .Where(x => x.Id == pagadorId)
            .Select(x => new { x.Nome, x.Ativo })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw ValidationExceptionFactory.Create("PagadorId", "Pagador não encontrado.");

        if (!pagador.Ativo)
        {
            throw ValidationExceptionFactory.Create("PagadorId",
                $"A pessoa '{pagador.Nome}' está inativa e não pode ser usada em lançamentos. Reative-a no cadastro ou escolha outra pessoa.");
        }
    }

    private static PrioridadePlanejamentoCompra ParsePrioridade(string prioridade)
    {
        if (Enum.TryParse<PrioridadePlanejamentoCompra>(prioridade, true, out var result) && Enum.IsDefined(result))
        {
            return result;
        }

        throw ValidationExceptionFactory.Create("Prioridade", "Prioridade inválida.");
    }

    /// <summary>
    /// O status pedido pela tela vira a transição correspondente do agregado (ARQ-05): o domínio
    /// decide se ela é permitida, em vez de gravar qualquer valor recebido.
    /// </summary>
    private static void AplicarStatus(PlanejamentoCompra compra, StatusPlanejamentoCompra desejado)
    {
        if (compra.Status == desejado)
        {
            return;
        }

        try
        {
            switch (desejado)
            {
                case StatusPlanejamentoCompra.Cancelada:
                    compra.CancelarPlanejamento();
                    break;
                case StatusPlanejamentoCompra.Comprada:
                    compra.MarcarComoComprada();
                    break;
                default:
                    compra.ReverterParaPlanejada();
                    break;
            }
        }
        catch (InvalidOperationException exception)
        {
            throw ValidationExceptionFactory.Create("Status", exception.Message);
        }
    }

    private static StatusPlanejamentoCompra ParseStatus(string status)
    {
        if (Enum.TryParse<StatusPlanejamentoCompra>(status, true, out var result) && Enum.IsDefined(result))
        {
            return result;
        }

        throw ValidationExceptionFactory.Create("Status", "Status inválido.");
    }

    private static Exception ConverterParaValidacao(Exception exception)
    {
        var campo = exception switch
        {
            ArgumentException { ParamName: "titulo" } => "Titulo",
            ArgumentException { ParamName: "contaGerencialId" } => "ContaGerencialId",
            ArgumentException { ParamName: "pagadorId" } => "PagadorId",
            ArgumentException { ParamName: "link" } => "Link",
            ArgumentOutOfRangeException { ParamName: "valorEstimado" } => "ValorEstimado",
            ArgumentOutOfRangeException { ParamName: "quantidadeParcelasDesejada" } => "QuantidadeParcelasDesejada",
            _ => "Request"
        };

        return ValidationExceptionFactory.Create(campo, exception.Message);
    }
}
