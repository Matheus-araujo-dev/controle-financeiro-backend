using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Fechamentos;

/// <summary>
/// INT-29: depois de fechado, o mês não aceita lançamentos novos nem alterações (editar, liquidar,
/// estornar, cancelar, excluir) em contas que vencem nele. Chamado na gravação com os vencimentos
/// (atuais e anteriores) das contas tocadas, para valer para toda escrita: tela, importação,
/// conciliação, agente ou worker. Para mudar algo, o mês precisa ser reaberto com justificativa.
/// </summary>
public static class CompetenciaFechadaGuarda
{
    public static string Competencia(DateOnly data) => data.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);

    public static async Task GarantirAbertasAsync(IAppDbContext db, IEnumerable<DateOnly> vencimentos, CancellationToken cancellationToken)
    {
        var competencias = vencimentos.Select(Competencia).Distinct().ToArray();
        if (competencias.Length == 0)
            return;

        var fechada = await db.FechamentosMensais.AsNoTracking()
            .Where(x => competencias.Contains(x.Competencia) && x.Status == StatusFechamentoMensal.Fechado)
            .OrderBy(x => x.Competencia)
            .Select(x => x.Competencia)
            .FirstOrDefaultAsync(cancellationToken);

        if (fechada is not null)
            throw new InvalidOperationException(
                $"O mês {fechada} está fechado. Reabra o fechamento para incluir ou alterar lançamentos desse mês.");
    }
}
