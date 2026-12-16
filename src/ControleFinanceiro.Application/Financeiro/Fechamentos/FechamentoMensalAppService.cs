using ControleFinanceiro.Application.Dashboard;
using System.Globalization;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Faturas;
using ControleFinanceiro.Contracts.Financeiro.Fechamentos;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Fechamentos;

public sealed class FechamentoMensalAppService(IAppDbContext db, ICurrentUser currentUser, IClock clock)
{
    public async Task<FechamentoMensalResponse> ObterAsync(string competencia, CancellationToken cancellationToken)
    {
        var periodo = ObterPeriodo(competencia);
        return await MontarRespostaAsync(competencia, periodo.Inicio, periodo.Fim, cancellationToken);
    }

    public Task<FechamentoMensalResponse> FecharAsync(string competencia, CancellationToken cancellationToken) =>
        FecharAsync(competencia, ObterUsuarioId(), cancellationToken);

    /// <summary>
    /// Fecha o mês em nome de um usuário já identificado — usado pelo agente, que roda também no
    /// WhatsApp, onde não há <see cref="ICurrentUser"/> de requisição HTTP (ARQ-01).
    /// </summary>
    public async Task<FechamentoMensalResponse> FecharAsync(string competencia, Guid usuarioId, CancellationToken cancellationToken)
    {
        var periodo = ObterPeriodo(competencia);
        var diagnostico = await MontarRespostaAsync(competencia, periodo.Inicio, periodo.Fim, cancellationToken);
        if (!diagnostico.ProntoParaFechar)
            throw new InvalidOperationException($"O mês possui {diagnostico.QuantidadeBloqueios} bloqueio(s) e não pode ser fechado.");

        var fechamento = await db.FechamentosMensais.SingleOrDefaultAsync(x => x.Competencia == competencia, cancellationToken);
        var agora = new DateTimeOffset(DateTime.SpecifyKind(clock.UtcNow, DateTimeKind.Utc));
        if (fechamento is null)
        {
            fechamento = FechamentoMensal.Fechar(competencia, usuarioId, agora,
                diagnostico.TotalReceitas, diagnostico.TotalDespesas, diagnostico.TotalPendente,
                diagnostico.TotalVencido, diagnostico.QuantidadeLancamentos, diagnostico.QuantidadeBloqueios);
            db.FechamentosMensais.Add(fechamento);
        }
        else if (fechamento.Status == StatusFechamentoMensal.Reaberto)
        {
            fechamento.FecharNovamente(usuarioId, agora,
                diagnostico.TotalReceitas, diagnostico.TotalDespesas, diagnostico.TotalPendente,
                diagnostico.TotalVencido, diagnostico.QuantidadeLancamentos, diagnostico.QuantidadeBloqueios);
        }
        else
        {
            throw new InvalidOperationException("O mês já está fechado.");
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ConflitoDeGravacaoConcorrente.Eh(ex) || ex is DbUpdateConcurrencyException)
        {
            // R2-BE-11: outra requisição fechou o mesmo mês entre a leitura e a gravação (índice
            // único da competência ou token de concorrência). Mesma resposta de "já fechado".
            db.LimparChangeTracker();
            throw new InvalidOperationException("O mês já está fechado.");
        }

        // R2-BE-11: o diagnóstico acabou de ser calculado; só o estado do fechamento mudou.
        return diagnostico with
        {
            Status = fechamento.Status.ToString(),
            FechadoPorUsuarioId = fechamento.FechadoPorUsuarioId,
            FechadoEmUtc = fechamento.FechadoEmUtc,
            ReabertoPorUsuarioId = fechamento.ReabertoPorUsuarioId,
            ReabertoEmUtc = fechamento.ReabertoEmUtc,
            JustificativaReabertura = fechamento.JustificativaReabertura
        };
    }

    public Task<FechamentoMensalResponse> ReabrirAsync(string competencia, string justificativa, CancellationToken cancellationToken) =>
        ReabrirAsync(competencia, justificativa, ObterUsuarioId(), cancellationToken);

    /// <summary>Reabre o mês em nome de um usuário já identificado (agente/WhatsApp; ARQ-01).</summary>
    public async Task<FechamentoMensalResponse> ReabrirAsync(string competencia, string justificativa, Guid usuarioId, CancellationToken cancellationToken)
    {
        var fechamento = await db.FechamentosMensais.SingleOrDefaultAsync(x => x.Competencia == competencia, cancellationToken)
            ?? throw new KeyNotFoundException("Fechamento mensal não encontrado.");
        fechamento.Reabrir(usuarioId, new DateTimeOffset(DateTime.SpecifyKind(clock.UtcNow, DateTimeKind.Utc)), justificativa);
        await db.SaveChangesAsync(cancellationToken);
        var periodo = ObterPeriodo(competencia);
        return await MontarRespostaAsync(competencia, periodo.Inicio, periodo.Fim, cancellationToken);
    }

    private async Task<FechamentoMensalResponse> MontarRespostaAsync(string competencia, DateOnly inicio, DateOnly fim, CancellationToken ct)
    {
        var contasPagar = db.ContasPagar.AsNoTracking().Where(x => x.DataVencimento >= inicio && x.DataVencimento <= fim && x.StatusContaId != StatusConta.CanceladaId && x.StatusContaId != StatusConta.FuturoId);
        var contasReceber = db.ContasReceber.AsNoTracking().Where(x => x.DataVencimento >= inicio && x.DataVencimento <= fim && x.StatusContaId != StatusConta.CanceladaId && x.StatusContaId != StatusConta.FuturoId);
        // INT-29: a despesa de cartão é a compra; a conta consolidada da fatura é só o pagamento e não
        // entra nos totais (senão o mês conta o cartão em dobro). Compra em fatura ainda não paga é pendência.
        var despesas = contasPagar.SemContaConsolidadaDeFatura();
        var pendentesPagar = despesas.Where(x => x.StatusContaId == StatusConta.PendenteId || x.StatusContaId == StatusConta.ParcialId || x.StatusContaId == StatusConta.EmFaturaId);
        var pendentesReceber = contasReceber.Where(x => x.StatusContaId == StatusConta.PendenteId || x.StatusContaId == StatusConta.ParcialId);

        // Resultado do mês pela regra única (inclui Futuro do mês, igual widget/relatório/MCP).
        var totais = await ResultadoMes.TotaisAsync(db, inicio, fim, ct);
        var totalDespesas = totais.Despesas;
        var totalReceitas = totais.Receitas;
        var totalPendente = (await pendentesPagar.SumAsync(x => (decimal?)x.ValorLiquido, ct) ?? 0m)
            + (await pendentesReceber.SumAsync(x => (decimal?)x.ValorLiquido, ct) ?? 0m);
        // R2-BE-11: mesma base dos pendentes (sem a conta consolidada da fatura): a fatura vencida já
        // aparece pelas compras em aberto; contar também a conta dela bloquearia o mês duas vezes.
        var totalVencido = (await despesas.Where(x => x.StatusContaId == StatusConta.VencidaId).SumAsync(x => (decimal?)x.ValorLiquido, ct) ?? 0m)
            + (await contasReceber.Where(x => x.StatusContaId == StatusConta.VencidaId).SumAsync(x => (decimal?)x.ValorLiquido, ct) ?? 0m);
        var qtdPendentes = await pendentesPagar.CountAsync(ct) + await pendentesReceber.CountAsync(ct);
        var qtdVencidos = await despesas.CountAsync(x => x.StatusContaId == StatusConta.VencidaId, ct) + await contasReceber.CountAsync(x => x.StatusContaId == StatusConta.VencidaId, ct);
        var qtdSemCategoria = await despesas.CountAsync(x => !db.RateiosContaGerencial.Any(r => r.ContaPagarId == x.Id), ct)
            + await contasReceber.CountAsync(x => !db.RateiosContaGerencial.Any(r => r.ContaReceberId == x.Id), ct);
        var qtdSemResponsavel = await despesas.CountAsync(x => x.PagadorId == null, ct) + await contasReceber.CountAsync(x => x.RecebedorId == null, ct);
        var qtdConciliacoesPendentes = await db.Conciliacoes.AsNoTracking().CountAsync(x => x.DataInicio <= fim && x.DataFim >= inicio && x.Status != StatusConciliacao.Concluida, ct);
        var qtdLancamentos = await despesas.CountAsync(ct) + await contasReceber.CountAsync(ct);

        var itens = new List<FechamentoMensalItemResponse>
        {
            Item("vencidos", "Lançamentos vencidos", qtdVencidos, totalVencido, "/agenda?status=VENCIDA", true),
            Item("pendentes", "Lançamentos pendentes", qtdPendentes, totalPendente, "/agenda?status=PENDENTE", true),
            Item("categorias", "Lançamentos sem conta gerencial", qtdSemCategoria, null, "/movimentacoes", true),
            Item("responsaveis", "Lançamentos sem responsável", qtdSemResponsavel, null, "/movimentacoes", true),
            Item("conciliacoes", "Conciliações em revisão", qtdConciliacoesPendentes, null, "/faturas", true),
        };
        var bloqueios = itens.Where(x => x.Bloqueante).Sum(x => x.Quantidade);
        var fechamento = await db.FechamentosMensais.AsNoTracking().SingleOrDefaultAsync(x => x.Competencia == competencia, ct);

        return new FechamentoMensalResponse(competencia, fechamento?.Status.ToString() ?? "Aberto", bloqueios == 0,
            bloqueios, totalReceitas, totalDespesas, totalReceitas - totalDespesas, totalPendente, totalVencido,
            qtdLancamentos, qtdSemCategoria, qtdSemResponsavel, qtdConciliacoesPendentes,
            fechamento?.FechadoPorUsuarioId, fechamento?.FechadoEmUtc, fechamento?.ReabertoPorUsuarioId,
            fechamento?.ReabertoEmUtc, fechamento?.JustificativaReabertura, itens);
    }

    private static FechamentoMensalItemResponse Item(string id, string titulo, int quantidade, decimal? valor, string rota, bool bloqueante) =>
        new(id, titulo, quantidade == 0 ? "Nenhuma pendência encontrada." : $"{quantidade} registro(s) exigem revisão.", quantidade == 0 ? "Ok" : "Pendente", bloqueante && quantidade > 0, quantidade, valor, rota);

    private Guid ObterUsuarioId() => Guid.TryParse(currentUser.UserId, out var id) && id != Guid.Empty
        ? id : throw new UnauthorizedAccessException("Usuário não autenticado.");

    private static (DateOnly Inicio, DateOnly Fim) ObterPeriodo(string competencia)
    {
        if (!DateOnly.TryParseExact($"{competencia}-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var inicio))
            throw new ArgumentException("Competência deve seguir o formato yyyy-MM.", nameof(competencia));
        return (inicio, inicio.AddMonths(1).AddDays(-1));
    }
}
