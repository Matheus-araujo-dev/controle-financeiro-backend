using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Notificacoes;

/// <summary>Um alerta vigente (um item: conta, fatura, meta), em qualquer canal.</summary>
public sealed record AlertaCalculado(
    string Tipo,
    string Chave,
    string Titulo,
    string Mensagem,
    DateOnly? Data,
    decimal? Valor,
    string Severidade,
    string? Link);

/// <summary>
/// Calcula os alertas vigentes de uma família para uma data, segundo as preferências de um
/// usuário (tipo ativo e antecedências). Usado pelo job de envio (push/e-mail), pela tela
/// inicial e pelo MCP — a mesma regra em todos os canais.
/// </summary>
public sealed class AlertasCalculador(IAppDbContext db)
{
    public const string SeveridadeInfo = "info";
    public const string SeveridadeAtencao = "atencao";
    public const string SeveridadeCritica = "critica";

    private static readonly Guid[] StatusEmAberto = [StatusConta.PendenteId, StatusConta.VencidaId, StatusConta.ParcialId];

    public async Task<IReadOnlyList<AlertaCalculado>> CalcularAsync(
        Guid familiaId, DateOnly hoje, IEnumerable<PreferenciaAlertaValor> preferencias, CancellationToken ct)
    {
        var ativas = preferencias.Where(p => p.Ativo).ToDictionary(p => p.Tipo, StringComparer.Ordinal);
        var resultado = new List<AlertaCalculado>();
        var recorrenciaAtiva = ativas.ContainsKey(TipoAlerta.RecorrenciaImportante);

        foreach (var (tipo, pref) in ativas)
        {
            var datas = pref.AntecedenciasDias.Select(d => hoje.AddDays(d)).ToList();
            resultado.AddRange(tipo switch
            {
                TipoAlerta.ContaPagarVencendo => await ContasPagarAsync(familiaId, hoje, datas, recorrenciaAtiva, ct),
                TipoAlerta.ContaReceberVencendo => await ContasReceberAsync(familiaId, hoje, datas, recorrenciaAtiva, ct),
                TipoAlerta.FaturaFechando => await FaturasFechandoAsync(familiaId, hoje, datas, ct),
                TipoAlerta.FaturaVencendo => await FaturasVencendoAsync(familiaId, hoje, datas, ct),
                TipoAlerta.RecorrenciaImportante => await RecorrenciasAsync(familiaId, hoje, datas, ct),
                TipoAlerta.ContasVencidas => await VencidasAsync(familiaId, hoje, ct),
                TipoAlerta.LimiteCategoria => await LimitesAsync(familiaId, hoje, ct),
                _ => []
            });
        }

        return resultado
            .OrderBy(a => a.Severidade == SeveridadeCritica ? 0 : a.Severidade == SeveridadeAtencao ? 1 : 2)
            .ThenBy(a => a.Data)
            .ThenBy(a => a.Titulo, StringComparer.Ordinal)
            .ToList();
    }

    public static string Quando(DateOnly hoje, DateOnly data)
    {
        var dias = data.DayNumber - hoje.DayNumber;
        return dias switch
        {
            0 => "hoje",
            1 => "amanhã",
            < 0 => $"há {-dias} dia(s)",
            _ => $"em {dias} dias ({data:dd/MM})"
        };
    }

    private static string Severidade(DateOnly hoje, DateOnly data) =>
        data <= hoje ? SeveridadeCritica : data.DayNumber - hoje.DayNumber <= 1 ? SeveridadeAtencao : SeveridadeInfo;

    private async Task<HashSet<Guid>> RegrasComAvisoAsync(Guid familiaId, CancellationToken ct) =>
        (await db.RegrasRecorrencia.AsNoTracking()
            .Where(r => r.FamiliaId == familiaId && r.Avisar)
            .Select(r => r.Id)
            .ToListAsync(ct)).ToHashSet();

    private async Task<List<AlertaCalculado>> ContasPagarAsync(
        Guid familiaId, DateOnly hoje, List<DateOnly> datas, bool excluirRecorrenciasComAviso, CancellationToken ct)
    {
        if (datas.Count == 0) return [];
        var contas = await db.ContasPagar.AsNoTracking()
            .Where(c => c.FamiliaId == familiaId && datas.Contains(c.DataVencimento) && StatusEmAberto.Contains(c.StatusContaId))
            .Select(c => new { c.Id, c.Descricao, c.ValorLiquido, c.DataVencimento, c.RegraRecorrenciaId })
            .ToListAsync(ct);
        var comAviso = excluirRecorrenciasComAviso ? await RegrasComAvisoAsync(familiaId, ct) : [];
        return contas
            .Where(c => c.RegraRecorrenciaId is null || !comAviso.Contains(c.RegraRecorrenciaId.Value))
            .Select(c => new AlertaCalculado(
                TipoAlerta.ContaPagarVencendo,
                $"cp:{c.Id:N}:{c.DataVencimento:yyyyMMdd}",
                $"Conta a pagar vence {Quando(hoje, c.DataVencimento)}",
                $"{c.Descricao} — R$ {c.ValorLiquido:N2}",
                c.DataVencimento, c.ValorLiquido, Severidade(hoje, c.DataVencimento), $"/contas-pagar/{c.Id}"))
            .ToList();
    }

    private async Task<List<AlertaCalculado>> ContasReceberAsync(
        Guid familiaId, DateOnly hoje, List<DateOnly> datas, bool excluirRecorrenciasComAviso, CancellationToken ct)
    {
        if (datas.Count == 0) return [];
        var contas = await db.ContasReceber.AsNoTracking()
            .Where(c => c.FamiliaId == familiaId && datas.Contains(c.DataVencimento) && StatusEmAberto.Contains(c.StatusContaId))
            .Select(c => new { c.Id, c.Descricao, c.ValorLiquido, c.DataVencimento, c.RegraRecorrenciaId })
            .ToListAsync(ct);
        var comAviso = excluirRecorrenciasComAviso ? await RegrasComAvisoAsync(familiaId, ct) : [];
        return contas
            .Where(c => c.RegraRecorrenciaId is null || !comAviso.Contains(c.RegraRecorrenciaId.Value))
            .Select(c => new AlertaCalculado(
                TipoAlerta.ContaReceberVencendo,
                $"cr:{c.Id:N}:{c.DataVencimento:yyyyMMdd}",
                $"Conta a receber vence {Quando(hoje, c.DataVencimento)}",
                $"{c.Descricao} — R$ {c.ValorLiquido:N2}",
                c.DataVencimento, c.ValorLiquido, SeveridadeInfo, $"/contas-receber/{c.Id}"))
            .ToList();
    }

    private async Task<List<AlertaCalculado>> FaturasFechandoAsync(
        Guid familiaId, DateOnly hoje, List<DateOnly> datas, CancellationToken ct)
    {
        if (datas.Count == 0) return [];
        var faturas = await (
            from f in db.FaturasCartao.AsNoTracking()
            join c in db.Cartoes.AsNoTracking() on f.CartaoId equals c.Id
            where f.FamiliaId == familiaId && f.Status == StatusFaturaCartao.Aberta && datas.Contains(f.DataFechamento)
            select new { f.Id, f.DataFechamento, f.ValorTotal, Cartao = c.Nome })
            .ToListAsync(ct);
        return faturas.Select(f => new AlertaCalculado(
                TipoAlerta.FaturaFechando,
                $"ff:{f.Id:N}:{f.DataFechamento:yyyyMMdd}",
                $"Fatura do {f.Cartao} fecha {Quando(hoje, f.DataFechamento)}",
                $"Total até agora: R$ {f.ValorTotal:N2}",
                f.DataFechamento, f.ValorTotal, SeveridadeInfo, $"/faturas/{f.Id}"))
            .ToList();
    }

    private async Task<List<AlertaCalculado>> FaturasVencendoAsync(
        Guid familiaId, DateOnly hoje, List<DateOnly> datas, CancellationToken ct)
    {
        if (datas.Count == 0) return [];
        var faturas = await (
            from f in db.FaturasCartao.AsNoTracking()
            join c in db.Cartoes.AsNoTracking() on f.CartaoId equals c.Id
            where f.FamiliaId == familiaId && f.Status != StatusFaturaCartao.Paga && datas.Contains(f.DataVencimento)
            select new { f.Id, f.DataVencimento, f.ValorTotal, Cartao = c.Nome })
            .ToListAsync(ct);
        return faturas.Select(f => new AlertaCalculado(
                TipoAlerta.FaturaVencendo,
                $"fv:{f.Id:N}:{f.DataVencimento:yyyyMMdd}",
                $"Fatura do {f.Cartao} vence {Quando(hoje, f.DataVencimento)}",
                $"Valor: R$ {f.ValorTotal:N2}",
                f.DataVencimento, f.ValorTotal, Severidade(hoje, f.DataVencimento), $"/faturas/{f.Id}"))
            .ToList();
    }

    private async Task<List<AlertaCalculado>> RecorrenciasAsync(
        Guid familiaId, DateOnly hoje, List<DateOnly> datas, CancellationToken ct)
    {
        if (datas.Count == 0) return [];
        var regras = await RegrasComAvisoAsync(familiaId, ct);
        if (regras.Count == 0) return [];

        var pagar = await db.ContasPagar.AsNoTracking()
            .Where(c => c.FamiliaId == familiaId && c.RegraRecorrenciaId != null && regras.Contains(c.RegraRecorrenciaId.Value)
                && datas.Contains(c.DataVencimento) && StatusEmAberto.Contains(c.StatusContaId))
            .Select(c => new { c.Id, c.Descricao, c.ValorLiquido, c.DataVencimento })
            .ToListAsync(ct);
        var receber = await db.ContasReceber.AsNoTracking()
            .Where(c => c.FamiliaId == familiaId && c.RegraRecorrenciaId != null && regras.Contains(c.RegraRecorrenciaId.Value)
                && datas.Contains(c.DataVencimento) && StatusEmAberto.Contains(c.StatusContaId))
            .Select(c => new { c.Id, c.Descricao, c.ValorLiquido, c.DataVencimento })
            .ToListAsync(ct);

        return pagar.Select(c => new AlertaCalculado(
                TipoAlerta.RecorrenciaImportante,
                $"rec:cp:{c.Id:N}:{c.DataVencimento:yyyyMMdd}",
                $"{c.Descricao} vence {Quando(hoje, c.DataVencimento)}",
                $"Recorrência importante — R$ {c.ValorLiquido:N2}",
                c.DataVencimento, c.ValorLiquido, Severidade(hoje, c.DataVencimento), $"/contas-pagar/{c.Id}"))
            .Concat(receber.Select(c => new AlertaCalculado(
                TipoAlerta.RecorrenciaImportante,
                $"rec:cr:{c.Id:N}:{c.DataVencimento:yyyyMMdd}",
                $"{c.Descricao} vence {Quando(hoje, c.DataVencimento)}",
                $"Recorrência importante (a receber) — R$ {c.ValorLiquido:N2}",
                c.DataVencimento, c.ValorLiquido, SeveridadeInfo, $"/contas-receber/{c.Id}")))
            .ToList();
    }

    private async Task<List<AlertaCalculado>> VencidasAsync(Guid familiaId, DateOnly hoje, CancellationToken ct)
    {
        var contas = await db.ContasPagar.AsNoTracking()
            .Where(c => c.FamiliaId == familiaId && c.DataVencimento < hoje && StatusEmAberto.Contains(c.StatusContaId))
            .OrderBy(c => c.DataVencimento)
            .Take(50)
            .Select(c => new { c.Id, c.Descricao, c.ValorLiquido, c.DataVencimento })
            .ToListAsync(ct);
        return contas.Select(c => new AlertaCalculado(
                TipoAlerta.ContasVencidas,
                $"vencida:{c.Id:N}:{c.DataVencimento:yyyyMMdd}",
                $"Conta vencida {Quando(hoje, c.DataVencimento)}",
                $"{c.Descricao} — R$ {c.ValorLiquido:N2} (venceu em {c.DataVencimento:dd/MM/yyyy})",
                c.DataVencimento, c.ValorLiquido, SeveridadeCritica, $"/contas-pagar/{c.Id}"))
            .ToList();
    }

    private async Task<List<AlertaCalculado>> LimitesAsync(Guid familiaId, DateOnly hoje, CancellationToken ct)
    {
        var competencia = hoje.ToString("yyyy-MM");
        var metas = await MetasOrcamentoEmAlerta.ConsultarAsync(db, familiaId, hoje, ct);
        return metas.Select(m => new AlertaCalculado(
                TipoAlerta.LimiteCategoria,
                m.ChaveAviso(competencia),
                m.Estourada ? $"Orçamento estourado — {m.CategoriaNome}" : $"Orçamento perto do limite — {m.CategoriaNome}",
                $"Realizado: R$ {m.Realizado:N2} de R$ {m.ValorMeta:N2} ({m.Percentual * 100m:N0}%)",
                null, m.Realizado, m.Estourada ? SeveridadeCritica : SeveridadeAtencao, "/orcamento"))
            .ToList();
    }

    /// <summary>Descrição da recorrência a partir do modelo (JSON) das ocorrências.</summary>
    public static string? DescricaoRecorrencia(string templateJson)
    {
        try
        {
            return JsonNode.Parse(templateJson)?["Descricao"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}
