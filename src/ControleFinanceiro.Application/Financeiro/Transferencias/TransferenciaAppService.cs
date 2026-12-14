using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Financeiro.Transferencias;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Transferencias;

public sealed class TransferenciaAppService(IAppDbContext dbContext)
{
    public async Task<TransferenciaResumoResponse> CriarAsync(
        CriarTransferenciaRequest request,
        CancellationToken cancellationToken)
    {
        // R2-BE-42: conta inativa não recebe nem origina transferência nova.
        var contas = await dbContext.ContasBancarias.AsNoTracking()
            .Where(x => x.Id == request.ContaBancariaOrigemId || x.Id == request.ContaBancariaDestinoId)
            .Select(x => new { x.Id, x.Ativo })
            .ToListAsync(cancellationToken);

        var origem = contas.FirstOrDefault(x => x.Id == request.ContaBancariaOrigemId)
            ?? throw ValidationExceptionFactory.Create("ContaBancariaOrigemId", "Conta bancária de origem não encontrada.");
        var destino = contas.FirstOrDefault(x => x.Id == request.ContaBancariaDestinoId)
            ?? throw ValidationExceptionFactory.Create("ContaBancariaDestinoId", "Conta bancária de destino não encontrada.");

        if (!origem.Ativo)
            throw ValidationExceptionFactory.Create("ContaBancariaOrigemId", "Conta bancária de origem está inativa.");
        if (!destino.Ativo)
            throw ValidationExceptionFactory.Create("ContaBancariaDestinoId", "Conta bancária de destino está inativa.");

        if (request.ContaBancariaOrigemId == request.ContaBancariaDestinoId)
            throw ValidationExceptionFactory.Create("ContaBancariaDestinoId", "Conta de origem e destino não podem ser iguais.");

        var transferencia = Transferencia.Criar(
            request.ContaBancariaOrigemId,
            request.ContaBancariaDestinoId,
            request.Valor,
            request.DataTransferencia,
            request.Descricao);

        var observacao = string.IsNullOrWhiteSpace(request.Descricao)
            ? "Transferência entre contas"
            : request.Descricao.Trim();

        var saida = MovimentacaoFinanceira.CriarSaidaTransferencia(
            transferencia.Id,
            request.ContaBancariaOrigemId,
            request.DataTransferencia,
            request.Valor,
            observacao);

        var entrada = MovimentacaoFinanceira.CriarEntradaTransferencia(
            transferencia.Id,
            request.ContaBancariaDestinoId,
            request.DataTransferencia,
            request.Valor,
            observacao);

        dbContext.Transferencias.Add(transferencia);
        dbContext.MovimentacoesFinanceiras.Add(saida);
        dbContext.MovimentacoesFinanceiras.Add(entrada);

        await dbContext.SaveChangesAsync(cancellationToken);

        return await ProjetarAsync(transferencia.Id, cancellationToken)
            ?? throw new InvalidOperationException("Falha ao carregar transferência criada.");
    }

    public async Task<TransferenciaListResponse> ListarAsync(
        TransferenciaListQuery query,
        CancellationToken cancellationToken)
    {
        var q = dbContext.Transferencias.AsQueryable();

        if (query.ContaBancariaOrigemId.HasValue)
            q = q.Where(x => x.ContaBancariaOrigemId == query.ContaBancariaOrigemId.Value);

        if (query.ContaBancariaDestinoId.HasValue)
            q = q.Where(x => x.ContaBancariaDestinoId == query.ContaBancariaDestinoId.Value);

        if (query.DataInicial.HasValue)
            q = q.Where(x => x.DataTransferencia >= query.DataInicial.Value);

        if (query.DataFinal.HasValue)
            q = q.Where(x => x.DataTransferencia <= query.DataFinal.Value);

        if (query.Cancelada.HasValue)
            q = q.Where(x => x.Cancelada == query.Cancelada.Value);

        var total = await q.CountAsync(cancellationToken);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        var page = Math.Max(1, query.Page);
        var totalPages = (int)Math.Ceiling(total / (double)pageSize);

        // Uma consulta para a página inteira, com os nomes das contas por join (PERF-06).
        var items = await Projetar(q
                .OrderByDescending(x => x.DataTransferencia)
                .ThenByDescending(x => x.CreatedAtUtc)
                .ThenBy(x => x.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize))
            .ToListAsync(cancellationToken);

        return new TransferenciaListResponse(items, page, pageSize, total, totalPages);
    }

    public async Task<TransferenciaResumoResponse?> ObterPorIdAsync(
        Guid id,
        CancellationToken cancellationToken)
        => await ProjetarAsync(id, cancellationToken);

    public async Task<TransferenciaResumoResponse?> CancelarAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        var transferencia = await dbContext.Transferencias
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (transferencia is null) return null;

        if (transferencia.Cancelada)
            throw ValidationExceptionFactory.Create("Id", "Transferência já está cancelada.");

        transferencia.Cancelar();

        var movimentacoes = await dbContext.MovimentacoesFinanceiras
            .Where(x => x.TransferenciaId == id)
            .ToListAsync(cancellationToken);

        foreach (var mov in movimentacoes)
            mov.Cancelar(StatusMovimentacao.CanceladaId);

        await dbContext.SaveChangesAsync(cancellationToken);

        return await ProjetarAsync(id, cancellationToken);
    }

    private Task<TransferenciaResumoResponse?> ProjetarAsync(
        Guid id,
        CancellationToken cancellationToken)
        => Projetar(dbContext.Transferencias.Where(x => x.Id == id)).SingleOrDefaultAsync(cancellationToken);

    private IQueryable<TransferenciaResumoResponse> Projetar(IQueryable<Transferencia> transferencias)
    {
        return transferencias
            .Join(dbContext.ContasBancarias,
                t => t.ContaBancariaOrigemId,
                o => o.Id,
                (t, o) => new { t, OrigemNome = o.Nome })
            .Join(dbContext.ContasBancarias,
                x => x.t.ContaBancariaDestinoId,
                d => d.Id,
                (x, d) => new TransferenciaResumoResponse(
                    x.t.Id,
                    x.t.ContaBancariaOrigemId,
                    x.OrigemNome,
                    x.t.ContaBancariaDestinoId,
                    d.Nome,
                    x.t.Valor,
                    x.t.DataTransferencia,
                    x.t.Descricao,
                    x.t.Cancelada,
                    x.t.CreatedAtUtc));
    }
}
