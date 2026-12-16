using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Financeiro.Reembolsos;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Reembolsos;

/// <summary>Rateio do modelo do reembolso recorrente (valor relativo a <see cref="ModeloReembolsoRecorrente.ValorTotal"/>).</summary>
public sealed record RateioModeloReembolso(Guid ContaGerencialId, decimal Valor);

/// <summary>
/// Modelo do reembolso recorrente guardado na regra da despesa. Cada ocorrência da despesa ganha um
/// reembolso com estes dados.
/// <para>
/// Regra do vencimento: dia fixo <see cref="DiaVencimento"/> (o dia do primeiro reembolso), limitado ao
/// último dia nos meses curtos; o mês é o da competência da ocorrência (mês do vencimento dela)
/// deslocado por <see cref="DeslocamentoMeses"/> — a diferença entre o mês do primeiro reembolso e o da
/// ocorrência de origem (0 quando o reembolso vence no mesmo mês da despesa).
/// </para>
/// </summary>
public sealed record ModeloReembolsoRecorrente(
    Guid GrupoReembolsoId,
    IReadOnlyList<Guid> PagadoresIds,
    Guid? RecebedorId,
    Guid FormaPagamentoId,
    decimal ValorTotal,
    int DiaVencimento,
    int DeslocamentoMeses,
    DateOnly CompetenciaInicial,
    string Descricao,
    string? Observacao,
    IReadOnlyList<RateioModeloReembolso> Rateios)
{
    public static ModeloReembolsoRecorrente? Ler(string? json) =>
        string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<ModeloReembolsoRecorrente>(json);

    public string Serializar() => JsonSerializer.Serialize(this);

    public static DateOnly Competencia(DateOnly data) => new(data.Year, data.Month, 1);

    public static DateOnly CompetenciaDaOcorrencia(ContaPagar ocorrencia) =>
        ocorrencia.CompetenciaRecorrencia ?? Competencia(ocorrencia.DataVencimento);

    public static DateOnly VencimentoPara(int dia, DateOnly mes) =>
        new(mes.Year, mes.Month, Math.Min(dia, DateTime.DaysInMonth(mes.Year, mes.Month)));

    public DateOnly VencimentoDaOcorrencia(DateOnly competenciaOcorrencia) =>
        VencimentoPara(DiaVencimento, competenciaOcorrencia.AddMonths(DeslocamentoMeses));

    public static int MesesEntre(DateOnly de, DateOnly ate) => (ate.Year - de.Year) * 12 + ate.Month - de.Month;
}

public interface IReembolsoRecorrenteService
{
    /// <summary>
    /// Gera o reembolso de cada ocorrência (não cancelada, da competência inicial em diante) que ainda
    /// não tem reembolso ativo. Idempotente. Devolve as contas criadas.
    /// </summary>
    Task<IReadOnlyList<ContaReceber>> GerarAsync(RegraRecorrencia regra, CancellationToken cancellationToken);

    /// <summary>Cancela os reembolsos em aberto das ocorrências informadas (encerramento/pausa da despesa).</summary>
    Task<int> CancelarDasOcorrenciasAsync(IReadOnlyCollection<Guid> ocorrenciasIds, bool porPausa, CancellationToken cancellationToken);
}

public sealed class ReembolsoRecorrenteService(IAppDbContext dbContext, IClock clock) : IReembolsoRecorrenteService
{
    internal static readonly Guid[] StatusQueNaoMudam = [StatusConta.LiquidadaId, StatusConta.ParcialId, StatusConta.CanceladaId];

    public async Task<IReadOnlyList<ContaReceber>> GerarAsync(RegraRecorrencia regra, CancellationToken cancellationToken)
    {
        var modelo = ModeloReembolsoRecorrente.Ler(regra.ReembolsoRecorrenteJson);
        if (modelo is null || regra.TipoLancamento != TipoLancamentoRecorrencia.ContaPagar) return [];

        var ocorrencias = (await dbContext.ContasPagar
                .Where(x => x.RegraRecorrenciaId == regra.Id && x.StatusContaId != StatusConta.CanceladaId)
                .ToListAsync(cancellationToken))
            .Where(x => ModeloReembolsoRecorrente.CompetenciaDaOcorrencia(x) >= modelo.CompetenciaInicial)
            .ToList();
        if (ocorrencias.Count == 0) return [];

        var ids = ocorrencias.Select(x => x.Id).ToArray();
        var comReembolso = (await dbContext.ContasReceber.AsNoTracking()
                .Where(x => x.ContaVinculadaId != null && ids.Contains(x.ContaVinculadaId.Value) &&
                            x.TipoContaVinculada == TipoContaVinculada.Pagar &&
                            x.StatusContaId != StatusConta.CanceladaId)
                .Select(x => x.ContaVinculadaId!.Value)
                .ToListAsync(cancellationToken))
            .ToHashSet();
        // Contas ainda não gravadas (mesma unidade de trabalho) também contam.
        foreach (var local in dbContext.ContasReceber.Local.Where(x => x.ContaVinculadaId.HasValue && x.StatusContaId != StatusConta.CanceladaId))
            comReembolso.Add(local.ContaVinculadaId!.Value);

        var hoje = DataReferencia.Hoje(clock);
        var criadas = new List<ContaReceber>();
        foreach (var ocorrencia in ocorrencias.Where(x => !comReembolso.Contains(x.Id))
                     .OrderBy(x => x.DataVencimento))
        {
            var vencimento = modelo.VencimentoDaOcorrencia(ModeloReembolsoRecorrente.CompetenciaDaOcorrencia(ocorrencia));
            criadas.AddRange(CriarContas(modelo, ocorrencia.Id, vencimento, hoje));
            ocorrencia.DefinirGrupoReembolso(modelo.GrupoReembolsoId);
        }

        if (criadas.Count == 0) return [];
        dbContext.ContasReceber.AddRange(criadas);
        dbContext.RateiosContaGerencial.AddRange(criadas.SelectMany(x => x.Rateios));
        await dbContext.SaveChangesAsync(cancellationToken);
        return criadas;
    }

    /// <summary>Mês posterior ao atual nasce Futuro e vira Pendente quando o mês chega (TransicaoStatusFuturoService).</summary>
    internal static Guid StatusInicial(DateOnly vencimento, DateOnly hoje) =>
        vencimento.Year > hoje.Year || (vencimento.Year == hoje.Year && vencimento.Month > hoje.Month)
            ? StatusConta.FuturoId
            : StatusConta.PendenteId;

    internal static IReadOnlyList<RateioPlano> RateiosPara(IReadOnlyList<RateioModeloReembolso> rateios, decimal valor, decimal valorTotal) =>
        ParcelamentoHelper.DistribuirRateios(
            rateios.Select(r => RateioPlano.Create(r.ContaGerencialId, r.Valor)).ToArray(), valor, valorTotal).ToArray();

    internal static List<ContaReceber> CriarContas(ModeloReembolsoRecorrente modelo, Guid ocorrenciaId, DateOnly vencimento, DateOnly hoje)
    {
        var valores = ParcelamentoHelper.Distribuir(modelo.ValorTotal, modelo.PagadoresIds.Count).ToArray();
        var contas = new List<ContaReceber>();
        for (var i = 0; i < modelo.PagadoresIds.Count; i++)
        {
            var conta = ContaReceber.Criar(
                null, hoje, modelo.RecebedorId, modelo.PagadoresIds[i], vencimento, modelo.FormaPagamentoId,
                null, null, valores[i], 0m, 0m, 0m, 1, 1, null, modelo.Descricao, modelo.Observacao,
                StatusInicial(vencimento, hoje), false, null, OrigemLancamento.Manual,
                RateiosPara(modelo.Rateios, valores[i], modelo.ValorTotal));
            conta.DefinirGrupoReembolso(modelo.GrupoReembolsoId);
            conta.DefinirGrupoRecebedores(Guid.NewGuid());
            conta.VincularContaContraria(ocorrenciaId, TipoContaVinculada.Pagar);
            contas.Add(conta);
        }
        return contas;
    }

    public async Task<int> CancelarDasOcorrenciasAsync(
        IReadOnlyCollection<Guid> ocorrenciasIds, bool porPausa, CancellationToken cancellationToken)
    {
        if (ocorrenciasIds.Count == 0) return 0;
        var ids = ocorrenciasIds.ToArray();
        var contas = await dbContext.ContasReceber
            .Where(x => x.ContaVinculadaId != null && ids.Contains(x.ContaVinculadaId.Value) &&
                        x.TipoContaVinculada == TipoContaVinculada.Pagar &&
                        !StatusQueNaoMudam.Contains(x.StatusContaId))
            .ToListAsync(cancellationToken);
        var canceladas = 0;
        foreach (var conta in contas)
        {
            if (porPausa)
            {
                conta.CancelarPorPausaRecorrencia();
                if (conta.StatusContaId == StatusConta.CanceladaId) canceladas++;
            }
            else
            {
                conta.Cancelar();
                canceladas++;
            }
        }
        return canceladas;
    }

    internal static async Task ValidarPessoasAsync(IAppDbContext db, IEnumerable<Guid> ids, string campo, CancellationToken ct)
    {
        var lista = ids.Distinct().ToArray();
        var pessoas = await db.Pessoas.Where(x => lista.Contains(x.Id)).Select(x => new { x.Nome, x.Ativo }).ToArrayAsync(ct);
        if (pessoas.Length != lista.Length)
            throw ValidationExceptionFactory.Create(campo, "Um ou mais responsáveis não foram encontrados.");
        var inativa = pessoas.FirstOrDefault(x => !x.Ativo);
        if (inativa is not null)
            throw ValidationExceptionFactory.Create(campo,
                $"A pessoa '{inativa.Nome}' está inativa e não pode ser usada em lançamentos. Reative-a no cadastro ou escolha outra pessoa.");
    }
}
