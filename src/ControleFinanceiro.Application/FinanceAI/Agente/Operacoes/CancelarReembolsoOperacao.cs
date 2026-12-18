using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Application.Financeiro.Reembolsos;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Cancela um reembolso pelo mesmo serviço da tela
/// (<see cref="IReembolsoAppService.CancelarReembolsoAsync"/>), nos dois sentidos:
/// cancela as contas geradas ainda abertas e libera a conta de origem para um novo
/// reembolso. Bloqueio do serviço: gerada já liquidada/parcial exige estorno antes.
/// O planejamento só monta o resumo e antecipa o bloqueio; quem grava é o serviço.
/// </summary>
public sealed class CancelarReembolsoOperacao(
    IReembolsoAppService reembolsos,
    IAppDbContext db) : IOperacaoAgente
{
    public string Nome => "cancelar_reembolso";

    public string Titulo => "Cancelar reembolso";

    public string Descricao =>
        "Cancela um reembolso existente pelas mesmas regras da tela: as contas geradas pelo reembolso que ainda estão " +
        "abertas são canceladas e a conta de origem é liberada (pode gerar um novo reembolso depois). Se alguma conta " +
        "gerada já foi liquidada ou paga parcialmente, o cancelamento é recusado até estornar a liquidação — exceto no " +
        "reembolso recorrente, em que as liquidadas ficam e só as em aberto são canceladas. " +
        "Informe o grupoReembolsoId ou o lancamentoId de qualquer conta do grupo (origem ou gerada). Membro e administrador podem cancelar, como na tela.";

    public IReadOnlyList<CampoOperacao> Campos { get; } =
    [
        new("grupoReembolsoId", TipoCampo.Texto, "ID do grupo de reembolso (vem no detalhe do lançamento)."),
        new("lancamentoId", TipoCampo.Texto, "ID de qualquer lançamento do grupo (origem ou gerado), se não souber o grupo.")
    ];

    public async Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken)
    {
        var plano = new PlanoOperacao();
        var grupoId = await ResolverGrupoAsync(plano, dados, cancellationToken);
        if (grupoId is null)
            return plano;

        // Geradas apontam para a parcela de origem (ContaVinculadaId); a origem só
        // carrega o grupo. Vale nos dois sentidos (pagar→receber e receber→pagar).
        var pagar = await db.ContasPagar.AsNoTracking()
            .Where(x => x.GrupoReembolsoId == grupoId)
            .Select(x => new ContaDoGrupo(x.Descricao, x.ValorLiquido, x.StatusContaId, x.ContaVinculadaId.HasValue))
            .ToListAsync(cancellationToken);
        var receber = await db.ContasReceber.AsNoTracking()
            .Where(x => x.GrupoReembolsoId == grupoId)
            .Select(x => new ContaDoGrupo(x.Descricao, x.ValorLiquido, x.StatusContaId, x.ContaVinculadaId.HasValue))
            .ToListAsync(cancellationToken);
        var todas = pagar.Concat(receber).ToList();
        if (todas.Count == 0)
        {
            plano.Pendente("grupoReembolsoId", "Não encontrei reembolso com esse grupo. Confira o ID no detalhe do lançamento.");
            return plano;
        }

        var geradas = todas.Where(c => c.Gerada).ToList();
        var origens = todas.Where(c => !c.Gerada).ToList();
        plano.Definir("grupoReembolsoId", "Reembolso",
            $"{origens.FirstOrDefault()?.Descricao ?? geradas.FirstOrDefault()?.Descricao ?? "grupo"} — " +
            $"{geradas.Count} conta(s) gerada(s), total {Formato.Moeda(geradas.Sum(c => c.Valor))}",
            grupoId.Value, OrigemValor.Informado);

        var liquidadas = geradas.Count(c =>
            c.StatusContaId == StatusConta.LiquidadaId || c.StatusContaId == StatusConta.ParcialId);
        var recorrente = await db.RegrasRecorrencia.AsNoTracking()
            .AnyAsync(x => x.GrupoReembolsoRecorrenteId == grupoId, cancellationToken);
        if (recorrente)
            plano.Avisar($"Reembolso recorrente: as contas em aberto são canceladas, {liquidadas} já liquidada(s) fica(m), " +
                         "e as próximas ocorrências da despesa deixam de ganhar reembolso.");
        if (liquidadas > 0 && !recorrente)
        {
            plano.Pendente("grupoReembolsoId",
                $"O reembolso já tem liquidação registrada em {liquidadas} conta(s) gerada(s). Estorne as liquidações antes de cancelá-lo.");
            return plano;
        }

        var abertas = geradas.Count(c => c.StatusContaId != StatusConta.CanceladaId &&
            c.StatusContaId != StatusConta.LiquidadaId && c.StatusContaId != StatusConta.ParcialId);
        plano.Definir("contasGeradasACancelar", "Contas geradas a cancelar", abertas.ToString(), abertas, OrigemValor.Padrao);
        if (abertas == 0)
            plano.Avisar("Todas as contas geradas já estão canceladas; o cancelamento só libera a conta de origem.");
        plano.Avisar("A conta de origem é liberada e poderá gerar um novo reembolso.");

        plano.Comando = grupoId.Value;
        plano.AdicionarPendencias(dados.ErrosFormato);
        return plano;
    }

    public async Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken)
    {
        var grupoId = (Guid)plano.Comando!;
        var resultado = await reembolsos.CancelarReembolsoAsync(grupoId, cancellationToken)
            ?? throw new InvalidOperationException("Reembolso não encontrado.");
        // Serializa a resposta inteira do serviço: os campos dos dois sentidos
        // (contas a receber e a pagar canceladas/liberadas) vão como o serviço devolver.
        return resultado;
    }

    private async Task<Guid?> ResolverGrupoAsync(PlanoOperacao plano, DadosOperacao dados, CancellationToken cancellationToken)
    {
        if (dados.Texto("grupoReembolsoId") is { } grupoTexto)
        {
            if (Guid.TryParse(grupoTexto, out var grupoId))
                return grupoId;
            plano.Pendente("grupoReembolsoId", $"'{grupoTexto}' não é um ID válido.");
            return null;
        }

        if (dados.Texto("lancamentoId") is { } lancamentoTexto)
        {
            if (!Guid.TryParse(lancamentoTexto, out var lancamentoId))
            {
                plano.Pendente("lancamentoId", $"'{lancamentoTexto}' não é um ID válido.");
                return null;
            }

            var grupo = await db.ContasPagar.AsNoTracking()
                    .Where(x => x.Id == lancamentoId)
                    .Select(x => x.GrupoReembolsoId)
                    .FirstOrDefaultAsync(cancellationToken)
                ?? await db.ContasReceber.AsNoTracking()
                    .Where(x => x.Id == lancamentoId)
                    .Select(x => x.GrupoReembolsoId)
                    .FirstOrDefaultAsync(cancellationToken);
            if (grupo is null)
            {
                plano.Pendente("lancamentoId", "Esse lançamento não faz parte de um reembolso.");
                return null;
            }

            return grupo;
        }

        plano.Pendente("grupoReembolsoId",
            "Informe o grupoReembolsoId ou o lancamentoId de qualquer conta do reembolso (origem ou gerada).");
        return null;
    }

    private sealed record ContaDoGrupo(string Descricao, decimal Valor, Guid StatusContaId, bool Gerada);
}
