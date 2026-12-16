using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Financeiro.Reembolsos;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Reembolsos;

/// <summary>
/// Reembolso recorrente como item de receita do mapa de recorrências (tela e MCP listar_recorrencias):
/// modelo da regra da despesa + despesa de origem + período e contas a receber geradas. Só lê; as ações
/// (editar com escopo, cancelar os futuros) continuam nos endpoints/ferramentas de reembolso.
/// </summary>
public static class ReembolsoRecorrenteVisao
{
    public const string ContaOrigemTipo = "ReembolsoRecorrente";

    public sealed record Item(
        Guid GrupoReembolsoId,
        Guid RegraId,
        bool Ativa,
        bool Encerrada,
        ReembolsoRecorrenteInfo Modelo,
        string DespesaDescricao,
        decimal DespesaValor,
        DateOnly? DataInicio,
        DateOnly? DataFim,
        Guid? ProximaContaEmAbertoId,
        IReadOnlyList<OcorrenciaReembolsoRecorrenteResponse> Ocorrencias);

    private static readonly Guid[] StatusEmAberto =
        [StatusConta.PendenteId, StatusConta.VencidaId, StatusConta.FuturoId, StatusConta.ParcialId];

    /// <summary>Reembolsos recorrentes da família (um por regra de despesa com modelo), opcionalmente de um grupo só.</summary>
    public static async Task<IReadOnlyList<Item>> ListarAsync(
        IAppDbContext db, CancellationToken cancellationToken, Guid? grupoReembolsoId = null)
    {
        var regras = await db.RegrasRecorrencia.AsNoTracking()
            .Where(x => x.GrupoReembolsoRecorrenteId != null)
            .Where(x => grupoReembolsoId == null || x.GrupoReembolsoRecorrenteId == grupoReembolsoId)
            .Select(x => new { x.Id, Grupo = x.GrupoReembolsoRecorrenteId!.Value, x.Ativa, x.Encerrada })
            .ToListAsync(cancellationToken);
        if (regras.Count == 0) return [];

        var regraIds = regras.Select(x => x.Id).ToArray();
        var grupos = regras.Select(x => x.Grupo).ToArray();

        var despesas = (await db.ContasPagar.AsNoTracking()
                .Where(x => x.RegraRecorrenciaId != null && regraIds.Contains(x.RegraRecorrenciaId.Value)
                            && x.Origem != OrigemLancamento.Recorrencia)
                .Select(x => new { RegraId = x.RegraRecorrenciaId!.Value, x.Descricao, x.ValorLiquido, x.CreatedAtUtc })
                .ToListAsync(cancellationToken))
            .GroupBy(x => x.RegraId)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.CreatedAtUtc).First());

        var contas = await (
            from conta in db.ContasReceber.AsNoTracking()
            where conta.GrupoReembolsoId != null && grupos.Contains(conta.GrupoReembolsoId.Value)
                  && conta.ContaVinculadaId != null
            join status in db.StatusContas.AsNoTracking() on conta.StatusContaId equals status.Id
            join pagador in db.Pessoas.AsNoTracking() on conta.PagadorId equals pagador.Id
            join recebedor in db.Pessoas.AsNoTracking() on conta.RecebedorId equals recebedor.Id into recebedores
            from recebedor in recebedores.DefaultIfEmpty()
            orderby conta.DataVencimento
            select new
            {
                Grupo = conta.GrupoReembolsoId!.Value, conta.Id, conta.DataVencimento, conta.ValorLiquido,
                conta.StatusContaId, status.Codigo, status.Nome, PagadorNome = pagador.Nome,
                RecebedorNome = recebedor != null ? recebedor.Nome : null
            }).ToListAsync(cancellationToken);

        var itens = new List<Item>();
        foreach (var regra in regras)
        {
            var modelo = await ReembolsoAppService.ObterInfoRecorrenteAsync(db, regra.Grupo, cancellationToken);
            if (modelo is null) continue;
            var ocorrencias = contas.Where(x => x.Grupo == regra.Grupo)
                .Select(x => new OcorrenciaReembolsoRecorrenteResponse(
                    x.Id, x.DataVencimento, x.ValorLiquido, x.Codigo, x.Nome, x.PagadorNome, x.RecebedorNome,
                    StatusEmAberto.Contains(x.StatusContaId)))
                .ToList();
            var vigentes = ocorrencias.Where(x => x.StatusCodigo != "CANCELADA").ToList();
            despesas.TryGetValue(regra.Id, out var despesa);
            itens.Add(new Item(
                regra.Grupo, regra.Id, regra.Ativa, regra.Encerrada, modelo,
                despesa?.Descricao ?? string.Empty, despesa?.ValorLiquido ?? 0m,
                vigentes.Count > 0 ? vigentes[0].DataVencimento : null,
                vigentes.Count > 0 ? vigentes[^1].DataVencimento : null,
                ocorrencias.FirstOrDefault(x => x.EmAberto)?.ContaReceberId,
                ocorrencias));
        }
        return itens;
    }

    public static ReembolsoRecorrenteDetalheResponse ParaDetalhe(Item item) => new(
        item.Modelo, item.RegraId, item.DespesaDescricao, item.DespesaValor, item.Ativa, item.Encerrada,
        item.DataInicio, item.DataFim, item.ProximaContaEmAbertoId, item.Ocorrencias);
}
