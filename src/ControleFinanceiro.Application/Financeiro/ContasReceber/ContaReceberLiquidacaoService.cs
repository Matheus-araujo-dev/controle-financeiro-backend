using ControleFinanceiro.Application.Financeiro.Common;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.ContasReceber;

public interface IContaReceberLiquidacaoService
{
    Task<ContaReceberDetalheResponse?> LiquidarAsync(Guid id, LiquidarContaReceberRequest request, CancellationToken cancellationToken);
    Task<ContaReceberDetalheResponse?> EstornarAsync(Guid id, CancellationToken cancellationToken);
    Task<ContaReceberDetalheResponse?> CancelarAsync(Guid id, CancelarContaReceberRequest? request, CancellationToken cancellationToken);
}

public sealed class ContaReceberLiquidacaoService(
    IAppDbContext dbContext,
    IContaReceberQueryService queryService,
    ContaReceberSharedHelper helper,
    IContaReceberRecorrenciaService recorrenciaService,
    IClock clock) : IContaReceberLiquidacaoService
{
    public async Task<ContaReceberDetalheResponse?> LiquidarAsync(
        Guid id, LiquidarContaReceberRequest request, CancellationToken cancellationToken)
    {
        ControleFinanceiro.Application.Financeiro.Common.RegrasLancamentoConta.GarantirDataLiquidacao(request.DataLiquidacao, DataReferencia.Hoje(clock), receber: true);
        var conta = await dbContext.ContasReceber.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;

        if (conta.StatusContaId == StatusConta.LiquidadaId)
            throw ValidationExceptionFactory.Create("Status", "Conta já está liquidada.");

        if (!await dbContext.ContasBancarias.AnyAsync(x => x.Id == request.ContaBancariaId, cancellationToken))
            throw ValidationExceptionFactory.Create("ContaBancariaId", "Conta bancária não encontrada.");

        if (request.FormaPagamentoId.HasValue &&
            await helper.LookupCache.GetFormaPagamentoByIdAsync(request.FormaPagamentoId.Value, cancellationToken) is null)
            throw ValidationExceptionFactory.Create("FormaPagamentoId", "Forma de pagamento não encontrada.");

        await LiquidacaoMeiosPagamento.ValidarReferenciasAsync(
            dbContext,
            request.MeiosPagamento,
            async (formaPagamentoId, ct) => await helper.LookupCache.GetFormaPagamentoByIdAsync(formaPagamentoId, ct) is not null,
            ValidationExceptionFactory.Create,
            cancellationToken);

        var saldoJaLiquidado = await helper.CalcularSaldoLiquidadoAsync(conta.Id, cancellationToken);
        var statusFinal = StatusConta.LiquidadaId;
        var valorMovimentacao = conta.ValorLiquido;
        var valorDaContaAlterado = false;

        // INT-32: com pagamento parcial já registrado, a nova liquidação não pode passar do saldo restante.
        if (saldoJaLiquidado > 0 && request.ValorLiquidacao > conta.ValorLiquido - saldoJaLiquidado)
            throw ValidationExceptionFactory.Create(
                "ValorLiquidacao",
                $"Valor acima do saldo restante da conta ({conta.ValorLiquido - saldoJaLiquidado:N2}).");

        var deveAtualizarValor = request.ValorLiquidacao > conta.ValorLiquido || request.AtualizarValorConta;
        var valorReferenciaConta = conta.ValorLiquido;

        if (deveAtualizarValor)
        {
            if (saldoJaLiquidado > 0)
                throw ValidationExceptionFactory.Create(
                    "ValorLiquidacao",
                    "Conta com liquidações parciais já registradas não pode ter o valor atualizado.");

            var novosRateios = await helper.RecalcularRateiosAsync(conta.Id, request.ValorLiquidacao, cancellationToken);
            conta.AtualizarValorLiquido(request.ValorLiquidacao, novosRateios);
            valorDaContaAlterado = true;
            valorReferenciaConta = request.ValorLiquidacao;

            if (conta.RegraRecorrenciaId.HasValue && request.AtualizarRecorrencia)
                await AtualizarRecorrenciaAsync(conta, request.ValorLiquidacao, novosRateios, cancellationToken);
        }

        var saldoFinal = saldoJaLiquidado + request.ValorLiquidacao;

        if (request.CancelarValorRestante && saldoFinal < valorReferenciaConta)
        {
            var novosRateiosCancelamento = await helper.RecalcularRateiosAsync(conta.Id, saldoFinal, cancellationToken);
            conta.AtualizarValorLiquido(saldoFinal, novosRateiosCancelamento);
            valorDaContaAlterado = true;
            if (conta.RegraRecorrenciaId.HasValue && request.AtualizarRecorrencia)
                await AtualizarRecorrenciaAsync(conta, saldoFinal, novosRateiosCancelamento, cancellationToken);
            statusFinal = StatusConta.LiquidadaId;
        }
        else
        {
            statusFinal = saldoFinal < valorReferenciaConta ? StatusConta.ParcialId : StatusConta.LiquidadaId;

            // R2-BE-05: só a quitação integral em um único recebimento representa o valor da conta.
            if (!deveAtualizarValor && statusFinal == StatusConta.LiquidadaId && saldoJaLiquidado == 0 &&
                conta.RegraRecorrenciaId.HasValue && request.AtualizarRecorrencia)
            {
                var novosRateiosRecorrencia = await helper.RecalcularRateiosAsync(conta.Id, request.ValorLiquidacao, cancellationToken);
                await AtualizarRecorrenciaAsync(conta, request.ValorLiquidacao, novosRateiosRecorrencia, cancellationToken);
            }
        }

        valorMovimentacao = request.ValorLiquidacao;

        // INT-11: Rateios não é mapeado pelo EF; a troca feita por AtualizarValorLiquido só chega
        // ao banco pela sincronização explícita.
        if (valorDaContaAlterado)
            await helper.SincronizarRateiosContaAsync(conta, cancellationToken);

        var partes = LiquidacaoMeiosPagamento.Dividir(
            request.MeiosPagamento, request.ContaBancariaId, valorMovimentacao, ValidationExceptionFactory.Create);

        if (statusFinal == StatusConta.ParcialId)
            conta.RegistrarPagamentoParcial(request.DataLiquidacao, request.ContaBancariaId);
        else
            conta.Liquidar(request.DataLiquidacao, request.ContaBancariaId);
        foreach (var parte in partes)
        {
            dbContext.MovimentacoesFinanceiras.Add(
                MovimentacaoFinanceira.CriarLiquidacaoContaReceber(
                    conta.Id, parte.ContaBancariaId, request.DataLiquidacao,
                    parte.Valor, StatusMovimentacao.EfetivadaId, conta.Descricao));
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }

    /// <summary>
    /// "Atualizar recorrência" na liquidação: novo valor no modelo da regra e nas ocorrências
    /// abertas seguintes, como em contas a pagar (ARQ-06).
    /// </summary>
    private async Task AtualizarRecorrenciaAsync(
        ContaReceber conta, decimal novoValor, IReadOnlyCollection<RateioPlano> novosRateios, CancellationToken cancellationToken)
    {
        var regraId = conta.RegraRecorrenciaId!.Value;
        await helper.AtualizarTemplateRecorrenciaAsync(regraId, novoValor, novosRateios, cancellationToken);
        await helper.AtualizarValorFuturasAsync(regraId, conta.DataVencimento.AddDays(1), novoValor, cancellationToken);
    }

    public async Task<ContaReceberDetalheResponse?> EstornarAsync(Guid id, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasReceber.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;

        try
        {
            conta.Estornar();
        }
        catch (InvalidOperationException exception)
        {
            throw ContaReceberSharedHelper.ConverterParaValidacao(exception);
        }

        var movimentos = await dbContext.MovimentacoesFinanceiras
            .Where(x =>
                x.ContaReceberId == conta.Id &&
                x.Natureza == NaturezaMovimentacao.Realizada &&
                x.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
            .ToListAsync(cancellationToken);

        foreach (var movimento in movimentos)
            movimento.Cancelar(StatusMovimentacao.CanceladaId);

        await dbContext.SaveChangesAsync(cancellationToken);
        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }

    public async Task<ContaReceberDetalheResponse?> CancelarAsync(
        Guid id, CancelarContaReceberRequest? request, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasReceber.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null) return null;

        if (conta.StatusContaId == StatusConta.ParcialId)
        {
            var saldoPago = await helper.CalcularSaldoLiquidadoAsync(conta.Id, cancellationToken);
            var novosRateios = await helper.RecalcularRateiosAsync(conta.Id, saldoPago, cancellationToken);
            conta.AtualizarValorLiquido(saldoPago, novosRateios);
            await helper.SincronizarRateiosContaAsync(conta, cancellationToken);
            conta.Liquidar(conta.DataLiquidacao!.Value, conta.ContaBancariaId!.Value);
            await dbContext.SaveChangesAsync(cancellationToken);
            return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
        }

        if (EscolhasCancelamento.Cancelavel(conta.StatusContaId))
            EscolhasCancelamento.Exigir(false, null, conta.EhRecorrente, request?.PausarRecorrenciaRelacionada);

        try
        {
            conta.Cancelar();
        }
        catch (InvalidOperationException exception)
        {
            throw ContaReceberSharedHelper.ConverterParaValidacao(exception);
        }

        if (conta.RegraRecorrenciaId.HasValue && request?.PausarRecorrenciaRelacionada == true)
        {
            var regra = await dbContext.RegrasRecorrencia
                .SingleOrDefaultAsync(x => x.Id == conta.RegraRecorrenciaId.Value, cancellationToken);
            if (regra is not null && regra.Ativa)
            {
                regra.Pausar();
                await recorrenciaService.CancelarFuturasNaoPagasAsync(regra.Id, DataReferencia.Hoje(clock), cancellationToken);
            }
        }

        // Cancelamento em cascata de parcelas do mesmo grupo.
        // Escolha explícita do usuário prevalece; sem escolha, só a parcela 1 cascateia (compatibilidade).
        if (conta.GrupoParcelamentoId.HasValue)
        {
            var cancelarFuturas = request?.CancelarParcelasFuturas ?? conta.NumeroParcela == 1;
            if (cancelarFuturas)
            {
                var parcelas = await dbContext.ContasReceber
                    .Where(x => x.GrupoParcelamentoId == conta.GrupoParcelamentoId.Value
                             && x.Id != conta.Id
                             && x.DataVencimento >= conta.DataVencimento
                             && x.StatusContaId != StatusConta.CanceladaId
                             && x.StatusContaId != StatusConta.LiquidadaId)
                    .ToListAsync(cancellationToken);

                foreach (var parcela in parcelas)
                {
                    try { parcela.Cancelar(); }
                    catch (InvalidOperationException) { /* ignorar parcelas que não podem ser canceladas */ }
                }
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return await queryService.ObterPorIdAsync(conta.Id, cancellationToken);
    }
}
