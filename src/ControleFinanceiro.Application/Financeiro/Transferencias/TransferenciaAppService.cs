using ControleFinanceiro.Application.Common.Extensions;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.Fechamentos;
using ControleFinanceiro.Contracts.Financeiro.Movimentacoes;
using ControleFinanceiro.Contracts.Financeiro.Transferencias;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Transferencias;

public sealed class TransferenciaAppService(IAppDbContext dbContext)
{
    public const string MensagemConciliadaCancelamento =
        "Transferência conciliada com o extrato bancário não pode ser cancelada; desfaça a conciliação antes.";

    public async Task<TransferenciaResumoResponse> CriarAsync(
        CriarTransferenciaRequest request,
        CancellationToken cancellationToken)
    {
        // R2-BE-42: conta inativa não recebe nem origina transferência nova.
        await ValidarContasAsync(request.ContaBancariaOrigemId, request.ContaBancariaDestinoId, [], cancellationToken);
        // Mês fechado não recebe lançamento novo (mesma guarda das contas e da edição de transferência).
        await CompetenciaFechadaGuarda.GarantirAbertasAsync(dbContext, [request.DataTransferencia], cancellationToken);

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

    /// <summary>
    /// Edita a transferência a que pertence a movimentação <paramref name="movimentacaoId"/> (saída ou entrada):
    /// data, valor, contas e observação, nas duas pernas e na transferência. Retorna null se a movimentação não existe.
    /// </summary>
    public async Task<Guid?> EditarPorMovimentacaoAsync(
        Guid movimentacaoId,
        EditarTransferenciaRequest request,
        CancellationToken cancellationToken)
    {
        var movimentacao = await dbContext.MovimentacoesFinanceiras.AsNoTracking()
            .Where(x => x.Id == movimentacaoId)
            .Select(x => new { x.TransferenciaId })
            .SingleOrDefaultAsync(cancellationToken);
        if (movimentacao is null)
            return null;

        if (movimentacao.TransferenciaId is null)
            throw new InvalidOperationException(EdicaoTransferenciaRegras.MensagemNaoTransferencia);

        await EditarAsync(movimentacao.TransferenciaId.Value, request, cancellationToken);
        return movimentacao.TransferenciaId;
    }

    /// <summary>Edita a transferência (as duas movimentações juntas). Mesmas validações da criação.</summary>
    public async Task<TransferenciaResumoResponse> EditarAsync(
        Guid transferenciaId,
        EditarTransferenciaRequest request,
        CancellationToken cancellationToken)
    {
        var motivo = await EdicaoTransferenciaRegras.MotivoBloqueioAsync(dbContext, transferenciaId, cancellationToken);
        if (motivo is not null)
            throw new InvalidOperationException(motivo);

        var transferencia = await dbContext.Transferencias.SingleAsync(x => x.Id == transferenciaId, cancellationToken);

        if (request.Valor <= 0)
            throw ValidationExceptionFactory.Create("Valor", "Valor da transferência deve ser maior que zero.");

        // Conta que já era da transferência pode continuar nela mesmo inativa; conta nova precisa estar ativa.
        await ValidarContasAsync(
            request.ContaBancariaOrigemId,
            request.ContaBancariaDestinoId,
            [transferencia.ContaBancariaOrigemId, transferencia.ContaBancariaDestinoId],
            cancellationToken);

        await CompetenciaFechadaGuarda.GarantirAbertasAsync(
            dbContext, [transferencia.DataTransferencia, request.Data], cancellationToken);

        var pernas = await dbContext.MovimentacoesFinanceiras
            .Where(x => x.TransferenciaId == transferenciaId)
            .ToListAsync(cancellationToken);

        transferencia.Atualizar(
            request.ContaBancariaOrigemId,
            request.ContaBancariaDestinoId,
            request.Valor,
            request.Data,
            request.Observacao);

        var observacao = string.IsNullOrWhiteSpace(request.Observacao)
            ? "Transferência entre contas"
            : request.Observacao.Trim();

        foreach (var perna in pernas)
        {
            var conta = perna.Tipo == TipoMovimentacao.Saida
                ? request.ContaBancariaOrigemId
                : request.ContaBancariaDestinoId;
            perna.AtualizarTransferencia(conta, request.Data, request.Valor, observacao);
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return await ProjetarAsync(transferenciaId, cancellationToken)
            ?? throw new InvalidOperationException("Falha ao carregar transferência editada.");
    }

    private async Task ValidarContasAsync(
        Guid origemId,
        Guid destinoId,
        IReadOnlyCollection<Guid> inativasPermitidas,
        CancellationToken cancellationToken)
    {
        var contas = await dbContext.ContasBancarias.AsNoTracking()
            .Where(x => x.Id == origemId || x.Id == destinoId)
            .Select(x => new { x.Id, x.Ativo })
            .ToListAsync(cancellationToken);

        var origem = contas.FirstOrDefault(x => x.Id == origemId)
            ?? throw ValidationExceptionFactory.Create("ContaBancariaOrigemId", "Conta bancária de origem não encontrada.");
        var destino = contas.FirstOrDefault(x => x.Id == destinoId)
            ?? throw ValidationExceptionFactory.Create("ContaBancariaDestinoId", "Conta bancária de destino não encontrada.");

        if (!origem.Ativo && !inativasPermitidas.Contains(origem.Id))
            throw ValidationExceptionFactory.Create("ContaBancariaOrigemId", "Conta bancária de origem está inativa.");
        if (!destino.Ativo && !inativasPermitidas.Contains(destino.Id))
            throw ValidationExceptionFactory.Create("ContaBancariaDestinoId", "Conta bancária de destino está inativa.");

        if (origemId == destinoId)
            throw ValidationExceptionFactory.Create("ContaBancariaDestinoId", "Conta de origem e destino não podem ser iguais.");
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

        if (query.ContaBancariaId.HasValue)
            q = q.Where(x => x.ContaBancariaOrigemId == query.ContaBancariaId.Value || x.ContaBancariaDestinoId == query.ContaBancariaId.Value);

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var termo = PadraoLike.Contem(query.Search);
            q = q.Where(x => x.Descricao != null && EF.Functions.Like(x.Descricao.ToLower(), termo, PadraoLike.Escape));
        }

        var total = await q.CountAsync(cancellationToken);
        var totalTransferido = await q.Where(x => !x.Cancelada).SumAsync(x => (decimal?)x.Valor, cancellationToken) ?? 0m;
        var pageSize = Math.Clamp(query.PageSize, 1, PageRequest.MaxPageSize);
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

        return new TransferenciaListResponse(items, page, pageSize, total, totalPages, decimal.Round(totalTransferido, 2, MidpointRounding.AwayFromZero));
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

        // Mesmas guardas da edição: transferência conciliada com o extrato e mês fechado não são canceladas.
        var pernaIds = await dbContext.MovimentacoesFinanceiras.AsNoTracking()
            .Where(x => x.TransferenciaId == id).Select(x => x.Id).ToListAsync(cancellationToken);
        var conciliada = await dbContext.ItensConciliacao.AsNoTracking()
            .AnyAsync(x => x.MovimentacaoVinculadaId.HasValue
                && pernaIds.Contains(x.MovimentacaoVinculadaId.Value)
                && x.StatusItem == StatusItemConciliacao.Conciliado, cancellationToken);
        if (conciliada)
            throw new InvalidOperationException(MensagemConciliadaCancelamento);
        await CompetenciaFechadaGuarda.GarantirAbertasAsync(dbContext, [transferencia.DataTransferencia], cancellationToken);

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
