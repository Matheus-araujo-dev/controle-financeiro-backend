using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Cadastros.ContasGerenciais;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Common;

/// <summary>
/// Corrige só a categoria (rateio por conta gerencial) de uma conta a pagar/receber. A categoria é
/// classificação: não muda valor, saldo, status, vencimento, fatura, pessoas nem descrição. Por isso
/// vale também para conta liquidada, item de fatura fechada/paga e mês fechado, sem estorno: a conta
/// em si não é alterada (só as linhas de rateio), e as guardas de competência/fatura, que olham os
/// campos da conta, não se aplicam. Qualquer outro campo continua passando pela edição comum, com as
/// mesmas travas. A troca fica na trilha de auditoria (rateios removidos/incluídos e a conta tocada).
/// </summary>
public sealed class ReclassificacaoCategoriaService(
    IAppDbContext dbContext,
    IContaPagarQueryService consultaPagar,
    IContaReceberQueryService consultaReceber)
{
    public async Task<ContaPagarDetalheResponse?> AlterarCategoriaContaPagarAsync(
        Guid id, AlterarCategoriaLancamentoRequest request, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasPagar.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;

        if (conta.EhContaDaFatura)
            throw ValidationExceptionFactory.Create("FaturaCartaoId",
                "A conta da fatura do cartão não tem categoria: as categorias estão nas compras da fatura.");

        var planos = await ValidarAsync(request, TipoContaGerencial.Despesa,
            "Contas a pagar aceitam apenas contas gerenciais de despesa.", cancellationToken);
        Aplicar(() => conta.ReclassificarRateios(planos));
        await SubstituirLinhasAsync(x => x.ContaPagarId == id, conta.Rateios, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
        return await consultaPagar.ObterPorIdAsync(id, cancellationToken);
    }

    public async Task<ContaReceberDetalheResponse?> AlterarCategoriaContaReceberAsync(
        Guid id, AlterarCategoriaLancamentoRequest request, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasReceber.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;

        var planos = await ValidarAsync(request, TipoContaGerencial.Receita,
            "Contas a receber aceitam apenas contas gerenciais de receita.", cancellationToken);
        Aplicar(() => conta.ReclassificarRateios(planos));
        await SubstituirLinhasAsync(x => x.ContaReceberId == id, conta.Rateios, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
        return await consultaReceber.ObterPorIdAsync(id, cancellationToken);
    }

    private async Task<IReadOnlyCollection<RateioPlano>> ValidarAsync(
        AlterarCategoriaLancamentoRequest request, TipoContaGerencial tipo, string mensagemTipo, CancellationToken cancellationToken)
    {
        var rateios = request.Rateios ?? [];
        if (rateios.Count == 0)
            throw ValidationExceptionFactory.Create("Rateios", "Ao menos um rateio é obrigatório.");

        await ContaGerencialLancamentoValidator.ValidarContasLancaveisPorTipoAsync(
            dbContext,
            rateios.Select(x => x.ContaGerencialId).ToArray(),
            tipo,
            "Rateios",
            "Uma ou mais contas gerenciais não foram encontradas.",
            "Somente contas gerenciais filhas podem ser usadas em rateios.",
            mensagemTipo,
            cancellationToken);

        try { return rateios.Select(x => RateioPlano.Create(x.ContaGerencialId, x.Valor)).ToArray(); }
        catch (ArgumentException ex) { throw ValidationExceptionFactory.Create("Rateios", ex.Message.Split(" (Parameter", 2)[0]); }
    }

    private static void Aplicar(Action acao)
    {
        try { acao(); }
        catch (ArgumentException ex) { throw ValidationExceptionFactory.Create("Rateios", ex.Message.Split(" (Parameter", 2)[0]); }
        catch (InvalidOperationException ex) { throw ValidationExceptionFactory.Create("Status", ex.Message); }
    }

    private async Task SubstituirLinhasAsync(
        System.Linq.Expressions.Expression<Func<RateioContaGerencial, bool>> daConta,
        IReadOnlyCollection<RateioContaGerencial> novos,
        CancellationToken cancellationToken)
    {
        var existentes = await dbContext.RateiosContaGerencial.Where(daConta).ToListAsync(cancellationToken);
        dbContext.RateiosContaGerencial.RemoveRange(existentes);
        dbContext.RateiosContaGerencial.AddRange(novos);
    }
}
