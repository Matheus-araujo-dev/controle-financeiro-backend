using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Application.Financeiro.Status;

/// <summary>
/// Transiciona para "Vencida" as contas a pagar/receber que ainda estão "Pendente" mas cuja
/// data de vencimento já passou. É a rotina diária de manutenção de status. O filtro global de
/// família continua valendo: sem workspace corrente nada é atualizado, então o worker roda uma
/// vez por família (<c>WorkspaceJobRunner</c>). "Hoje" é a data de negócio (Brasília), via <see cref="IClock"/>.
/// </summary>
public sealed class AtualizacaoStatusContasService(
    IAppDbContext dbContext,
    ILogger<AtualizacaoStatusContasService> logger,
    IClock clock)
{
    /// <summary>Propriedade sombra de concorrência das contas (definida no AppDbContext).</summary>
    private const string ConcurrencyStamp = "ConcurrencyStamp";

    public async Task<int> MarcarContasVencidasAsync(CancellationToken cancellationToken)
    {
        var hoje = DataReferencia.Hoje(clock);
        var agora = clock.UtcNow;
        // R2-BE-16: o ExecuteUpdate não passa pelo SaveChanges; renova o token de concorrência à mão
        // para que uma edição feita com os dados antigos seja recusada (409) em vez de sobrescrever o status.
        var novoStamp = Guid.NewGuid();

        // Apenas PENDENTE → VENCIDA: PARCIAL preserva o histórico de baixa parcial e cartões
        // ficam em EM_FATURA (liquidados em massa no pagamento da fatura), então ambos são ignorados.
        var contasPagarAtualizadas = await dbContext.ContasPagar
            .Where(conta => conta.StatusContaId == StatusConta.PendenteId && conta.DataVencimento < hoje)
            .ExecuteUpdateAsync(
                updates => updates
                    .SetProperty(conta => conta.StatusContaId, StatusConta.VencidaId)
                    .SetProperty(conta => conta.UpdatedAtUtc, agora)
                    .SetProperty(conta => EF.Property<Guid>(conta, ConcurrencyStamp), novoStamp),
                cancellationToken);

        var contasReceberAtualizadas = await dbContext.ContasReceber
            .Where(conta => conta.StatusContaId == StatusConta.PendenteId && conta.DataVencimento < hoje)
            .ExecuteUpdateAsync(
                updates => updates
                    .SetProperty(conta => conta.StatusContaId, StatusConta.VencidaId)
                    .SetProperty(conta => conta.UpdatedAtUtc, agora)
                    .SetProperty(conta => EF.Property<Guid>(conta, ConcurrencyStamp), novoStamp),
                cancellationToken);

        var total = contasPagarAtualizadas + contasReceberAtualizadas;
        if (total > 0)
        {
            logger.LogInformation(
                "Atualização de status: {Pagar} conta(s) a pagar e {Receber} conta(s) a receber marcadas como vencidas.",
                contasPagarAtualizadas,
                contasReceberAtualizadas);
        }

        return total;
    }
}
