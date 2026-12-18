using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Extensions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Common;

/// <summary>
/// Aviso de possível conta duplicada, a mesma regra que a tela usava no cliente: conta em aberto
/// (pendente, vencida, futura ou parcial) com descrição contendo a informada, mesmo vencimento, mesmo
/// valor líquido (±R$ 0,01) e mesma pessoa (recebedor na conta a pagar, pagador na conta a receber).
/// Só a criação manual (tela/API) e o MCP consultam: parcelas e ocorrências geradas pelo próprio
/// sistema são contas iguais legítimas e nunca passam por aqui.
/// </summary>
public sealed class DuplicidadeContaService(IAppDbContext dbContext)
{
    public const int MaximoItens = 5;
    private const decimal Tolerancia = 0.01m;

    private static readonly Guid[] StatusEmAberto =
        [StatusConta.PendenteId, StatusConta.VencidaId, StatusConta.FuturoId, StatusConta.ParcialId];

    public async Task<IReadOnlyList<ContaDuplicadaResponse>> BuscarPagarAsync(
        string? descricao, DateOnly dataVencimento, Guid? recebedorId, decimal valorLiquido, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(descricao)) return [];
        var termo = PadraoLike.Contem(descricao);
        var minimo = valorLiquido - Tolerancia;
        var maximo = valorLiquido + Tolerancia;
        var consulta =
            from c in dbContext.ContasPagar.AsNoTracking()
            join p in dbContext.Pessoas.AsNoTracking() on c.RecebedorId equals p.Id
            join s in dbContext.StatusContas.AsNoTracking() on c.StatusContaId equals s.Id
            where StatusEmAberto.Contains(c.StatusContaId)
                  && c.DataVencimento == dataVencimento
                  && c.ValorLiquido >= minimo && c.ValorLiquido <= maximo
                  && EF.Functions.Like(c.Descricao.ToLower(), termo, PadraoLike.Escape)
                  && (recebedorId == null || recebedorId == Guid.Empty || c.RecebedorId == recebedorId)
            orderby c.DataVencimento, c.Descricao
            select new ContaDuplicadaResponse(c.Id, c.Descricao, p.Nome, c.ValorLiquido, c.DataVencimento, s.Nome, s.Codigo);
        return await consulta.Take(MaximoItens).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ContaDuplicadaResponse>> BuscarReceberAsync(
        string? descricao, DateOnly dataVencimento, Guid? pagadorId, decimal valorLiquido, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(descricao)) return [];
        var termo = PadraoLike.Contem(descricao);
        var minimo = valorLiquido - Tolerancia;
        var maximo = valorLiquido + Tolerancia;
        var consulta =
            from c in dbContext.ContasReceber.AsNoTracking()
            join p in dbContext.Pessoas.AsNoTracking() on c.PagadorId equals p.Id
            join s in dbContext.StatusContas.AsNoTracking() on c.StatusContaId equals s.Id
            where StatusEmAberto.Contains(c.StatusContaId)
                  && c.DataVencimento == dataVencimento
                  && c.ValorLiquido >= minimo && c.ValorLiquido <= maximo
                  && EF.Functions.Like(c.Descricao.ToLower(), termo, PadraoLike.Escape)
                  && (pagadorId == null || pagadorId == Guid.Empty || c.PagadorId == pagadorId)
            orderby c.DataVencimento, c.Descricao
            select new ContaDuplicadaResponse(c.Id, c.Descricao, p.Nome, c.ValorLiquido, c.DataVencimento, s.Nome, s.Codigo);
        return await consulta.Take(MaximoItens).ToListAsync(cancellationToken);
    }

    /// <summary>Sem <paramref name="criarMesmoAssim"/>, lança o aviso (409 na API, confirmação no MCP).</summary>
    public static void Garantir(IReadOnlyList<ContaDuplicadaResponse> duplicadas, bool criarMesmoAssim)
    {
        if (!criarMesmoAssim && duplicadas.Count > 0)
            throw new ContaDuplicadaException(duplicadas);
    }
}
