using ControleFinanceiro.Application.Financeiro.Participantes;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.ContasReceber;

public interface IContaReceberCriacaoService
{
    Task<ContaReceberDetalheResponse> CriarAsync(CriarContaReceberRequest request, CancellationToken cancellationToken);

    Task<ContaReceberDetalheResponse> CriarAsync(CriarContaReceberRequest request, OrigemLancamento origem, CancellationToken cancellationToken);

    /// <summary>Criação manual com chave de idempotência (cabeçalho <c>Idempotency-Key</c>).</summary>
    Task<ContaReceberDetalheResponse> CriarAsync(CriarContaReceberRequest request, string? chaveIdempotencia, CancellationToken cancellationToken);
}

public sealed class ContaReceberCriacaoService(
    IAppDbContext dbContext,
    IContaReceberQueryService queryService,
    ContaReceberSharedHelper helper,
    IContaReceberRecorrenciaService recorrenciaService,
    IAtomicOperation atomico,
    ExecucaoIdempotente idempotente,
    IClock clock,
    ParticipantesContaHelper participantes,
    ControleFinanceiro.Application.Financeiro.Common.DuplicidadeContaService duplicidade) : IContaReceberCriacaoService
{
    private Task<DateOnly> HorizonteDaFamiliaAsync(CancellationToken cancellationToken) =>
        HorizonteRecorrencia.LimiteDaFamiliaAsync(dbContext, DataReferencia.Hoje(clock), cancellationToken);

    public Task<ContaReceberDetalheResponse> CriarAsync(
        CriarContaReceberRequest request, CancellationToken cancellationToken) =>
        CriarAsync(request, OrigemLancamento.Manual, cancellationToken);

    /// <summary>
    /// Conta, regra de recorrência, ocorrências geradas e vínculo de origem são gravados numa
    /// única transação: qualquer erro desfaz tudo e o reenvio não duplica a conta nem a regra.
    /// </summary>
    public Task<ContaReceberDetalheResponse> CriarAsync(
        CriarContaReceberRequest request, OrigemLancamento origem, CancellationToken cancellationToken) =>
        atomico.ExecutarAsync(() => CriarNaTransacaoAsync(request, origem, cancellationToken), cancellationToken);

    /// <summary>
    /// Repetir a mesma chave (duplo clique, reenvio por timeout) devolve a conta criada da primeira
    /// vez em vez de criar outra (INT-08).
    /// </summary>
    public Task<ContaReceberDetalheResponse> CriarAsync(
        CriarContaReceberRequest request, string? chaveIdempotencia, CancellationToken cancellationToken) =>
        idempotente.ExecutarAsync(
            "contas-receber:criar",
            chaveIdempotencia,
            async () =>
            {
                var criada = await CriarNaTransacaoAsync(request, OrigemLancamento.Manual, cancellationToken, verificarDuplicidade: true);
                return (criada.Id, criada);
            },
            async id => await queryService.ObterPorIdAsync(id, cancellationToken)
                ?? throw new InvalidOperationException("Conta criada com a chave de idempotência não encontrada."),
            cancellationToken,
            request);

    private async Task<ContaReceberDetalheResponse> CriarNaTransacaoAsync(
        CriarContaReceberRequest request, OrigemLancamento origem, CancellationToken cancellationToken, bool verificarDuplicidade = false)
    {
        ControleFinanceiro.Application.Financeiro.Common.RegrasLancamentoConta.Garantir(
            request.NumeroDocumento, request.Descricao, request.Observacao,
            request.ValorDesconto, request.ValorJuros, request.ValorMulta, request.QuantidadeParcelas,
            request.DataLiquidacao, DataReferencia.Hoje(clock), receber: true);
        // Aviso de duplicata só na criação pela tela/API e pelo MCP; os demais fluxos internos
        // (parcelas, recorrência, importação, conciliação) criam contas iguais legítimas.
        if (origem == OrigemLancamento.AgenteIA || verificarDuplicidade)
        {
            var valorLiquido = CalculoFinanceiro.ValorLiquido(request.ValorOriginal, request.ValorDesconto, request.ValorJuros, request.ValorMulta);
            var duplicadas = await duplicidade.BuscarReceberAsync(request.Descricao, request.DataVencimento, request.PagadorId, valorLiquido, cancellationToken);
            ControleFinanceiro.Application.Financeiro.Common.DuplicidadeContaService.Garantir(duplicadas, request.CriarMesmoAssim);
        }

        var pagadoresIds = ParticipantesContaHelper.Normalizar(request.PagadoresAdicionaisIds);
        if (ParticipantesContaHelper.EhContaUnica(request.ModoDivisao, pagadoresIds.Length))
            return await CriarContaUnicaAsync(request, pagadoresIds, origem, cancellationToken);
        if (pagadoresIds is { Length: >= 2 })
            return await CriarComMultiplosPagadoresAsync(request, pagadoresIds, origem, cancellationToken);

        return await CriarSimplexAsync(request, request.PagadorId, origem, cancellationToken);
    }

    /// <summary>
    /// Conta única dividida: uma conta (com as parcelas) no pagador principal e as cotas de cada
    /// pagador gravadas em cada parcela. O principal é o PagadorId (a lista é de pagadores, como na
    /// divisão por pessoa).
    /// </summary>
    private async Task<ContaReceberDetalheResponse> CriarContaUnicaAsync(
        CriarContaReceberRequest request, Guid[] pagadoresIds, OrigemLancamento origem, CancellationToken cancellationToken)
    {
        var (principalId, pessoas, valores) = ParticipantesContaHelper.OrdenarComPrincipal(
            pagadoresIds, request.ValoresPorPagador, request.PagadorId, "PagadorId");
        var valorLiquido = CalculoFinanceiro.ValorLiquido(request.ValorOriginal, request.ValorDesconto, request.ValorJuros, request.ValorMulta);
        var cotas = ParticipantesContaHelper.DefinirCotas(pessoas, valores, request.ValorOriginal, valorLiquido);
        await participantes.ValidarPessoasAsync(pessoas, ParticipantesContaHelper.CampoPessoas, cancellationToken);
        return await CriarSimplexAsync(request, principalId, origem, cancellationToken, cotas);
    }

    private async Task<ContaReceberDetalheResponse> CriarSimplexAsync(
        CriarContaReceberRequest request, Guid pagadorId, OrigemLancamento origem, CancellationToken cancellationToken,
        IReadOnlyList<CotaParticipante>? cotas = null)
    {
        ContaReceberSharedHelper.ValidarRecorrencia(request.DataEmissao, request.Recorrencia, request.QuantidadeParcelas);

        var liquidarNaCriacao = await helper.ValidarCriacaoOuAtualizacaoAsync(
            pagadorId, request.RecebedorId, request.FormaPagamentoId,
            request.CartaoId, request.ContaBancariaId, request.DataLiquidacao,
            request.QuantidadeParcelas, request.Rateios, cancellationToken);
        var contaPagarOrigem = await ObterContaPagarOrigemAsync(request.ContaVinculadaOrigemId, cancellationToken);

        RegraRecorrencia? regra = null;
        if (request.Recorrencia is not null)
        {
            regra = ContaReceberSharedHelper.CriarRegraRecorrencia(request, request.Recorrencia);
            dbContext.RegrasRecorrencia.Add(regra);
            // Recorrência precisa de cadastro fixo: a avulsa usada vira cadastrada (aviso na tela/MCP).
            await Cadastros.Pessoas.PessoaAvulsaAppService.PromoverParaRecorrenciaAsync(
                dbContext, [pagadorId, request.RecebedorId], cancellationToken);
        }

        var contas = ContaReceber.CriarParcelas(
            request.NumeroDocumento, request.DataEmissao, request.RecebedorId,
            pagadorId, request.DataVencimento, request.FormaPagamentoId,
            request.CartaoId, request.ContaBancariaId, request.ValorOriginal,
            request.ValorDesconto, request.ValorJuros, request.ValorMulta,
            request.QuantidadeParcelas, request.Descricao, request.Observacao,
            StatusConta.PendenteId, regra is not null, regra?.Id,
            origem,
            ContaReceberSharedHelper.ConverterRateios(request.Rateios),
            DataReferencia.Hoje(clock));

        dbContext.ContasReceber.AddRange(contas);
        dbContext.RateiosContaGerencial.AddRange(contas.SelectMany(x => x.Rateios));
        if (cotas is not null)
            participantes.AdicionarContasReceber(contas, cotas);

        if (liquidarNaCriacao)
            dbContext.MovimentacoesFinanceiras.AddRange(
                ContaReceberSharedHelper.AplicarLiquidacaoAutomatica(contas, request.DataLiquidacao, request.ContaBancariaId!.Value));

        await dbContext.SaveChangesAsync(cancellationToken);

        if (regra is not null)
            await recorrenciaService.GerarPorRegraAsync(regra, await HorizonteDaFamiliaAsync(cancellationToken), cancellationToken);

        var primeiraConta = contas.First();

        if (contaPagarOrigem is not null)
            await VincularContaPagarOrigemAsync(primeiraConta, contaPagarOrigem, cancellationToken);

        return await queryService.ObterPorIdAsync(primeiraConta.Id, cancellationToken)
            ?? throw new InvalidOperationException("Falha ao mapear conta criada.");
    }

    private async Task<ContaReceberDetalheResponse> CriarComMultiplosPagadoresAsync(
        CriarContaReceberRequest request, Guid[] pagadoresIds, OrigemLancamento origem, CancellationToken cancellationToken)
    {
        ContaReceberSharedHelper.ValidarRecorrencia(request.DataEmissao, request.Recorrencia, request.QuantidadeParcelas);
        // INT-30: a regra de recorrência nunca era criada nesse modo; recusar é melhor que ignorar.
        if (request.Recorrencia is not null)
            throw ValidationExceptionFactory.Create(
                "Recorrencia", "Recorrência não é suportada em lançamento dividido entre vários pagadores.");

        var liquidarNaCriacao = await helper.ValidarCriacaoOuAtualizacaoAsync(
            pagadoresIds[0], request.RecebedorId, request.FormaPagamentoId,
            request.CartaoId, request.ContaBancariaId, request.DataLiquidacao,
            request.QuantidadeParcelas, request.Rateios, cancellationToken);
        var contaPagarOrigem = await ObterContaPagarOrigemAsync(request.ContaVinculadaOrigemId, cancellationToken);

        // Validate remaining pagadores
        for (var i = 1; i < pagadoresIds.Length; i++)
        {
            var pagadorAdicional = await dbContext.Pessoas.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == pagadoresIds[i], cancellationToken)
                ?? throw ValidationExceptionFactory.Create("PagadoresAdicionaisIds", $"Pagador {i + 1} não encontrado.");
            if (!pagadorAdicional.Ativo)
                throw ValidationExceptionFactory.Create("PagadoresAdicionaisIds",
                    $"A pessoa '{pagadorAdicional.Nome}' está inativa e não pode ser usada em lançamentos. Reative-a no cadastro ou escolha outra pessoa.");
        }

        // INT-30: componentes distribuídos em centavos por pagador e rateio proporcional ao líquido
        // da parte de cada um (desconto/juros/multa divididos sem arredondar quebravam os rateios).
        var grupoRecebedoresId = Guid.NewGuid();
        var valoresPorPagador = ContasPagar.ContaPagarCriacaoService.ValoresPorPagador(
            request.ValoresPorPagador, request.ValorOriginal, pagadoresIds.Length);
        var descontos = ParcelamentoHelper.Distribuir(request.ValorDesconto, pagadoresIds.Length).ToArray();
        var juros = ParcelamentoHelper.Distribuir(request.ValorJuros, pagadoresIds.Length).ToArray();
        var multas = ParcelamentoHelper.Distribuir(request.ValorMulta, pagadoresIds.Length).ToArray();
        var baseRateios = ContaReceberSharedHelper.ConverterRateios(request.Rateios);
        var valorLiquidoBase = CalculoFinanceiro.ValorLiquido(request.ValorOriginal, request.ValorDesconto, request.ValorJuros, request.ValorMulta);
        var todasContas = new List<ContaReceber>();

        try
        {
            for (var i = 0; i < pagadoresIds.Length; i++)
            {
                var pagadorId = pagadoresIds[i];
                var liquidoPagador = CalculoFinanceiro.ValorLiquido(valoresPorPagador[i], descontos[i], juros[i], multas[i]);
                var rateiosPagador = ParcelamentoHelper.DistribuirRateios(baseRateios, liquidoPagador, valorLiquidoBase);

                var contas = ContaReceber.CriarParcelas(
                    request.NumeroDocumento, request.DataEmissao, request.RecebedorId,
                    pagadorId, request.DataVencimento, request.FormaPagamentoId,
                    request.CartaoId, request.ContaBancariaId, valoresPorPagador[i],
                    descontos[i], juros[i], multas[i],
                    request.QuantidadeParcelas, request.Descricao, request.Observacao,
                    StatusConta.PendenteId, false, null,
                    origem, rateiosPagador,
                    DataReferencia.Hoje(clock));

                foreach (var conta in contas)
                    conta.DefinirGrupoRecebedores(grupoRecebedoresId);

                todasContas.AddRange(contas);
            }
        }
        catch (ArgumentException ex)
        {
            throw ValidationExceptionFactory.Create("ValoresPorPagador", ex.Message);
        }

        dbContext.ContasReceber.AddRange(todasContas);
        dbContext.RateiosContaGerencial.AddRange(todasContas.SelectMany(x => x.Rateios));

        if (liquidarNaCriacao)
            dbContext.MovimentacoesFinanceiras.AddRange(
                ContaReceberSharedHelper.AplicarLiquidacaoAutomatica(todasContas, request.DataLiquidacao, request.ContaBancariaId!.Value));

        await dbContext.SaveChangesAsync(cancellationToken);

        var primeiraConta = todasContas.First();

        if (contaPagarOrigem is not null)
            await VincularContaPagarOrigemAsync(primeiraConta, contaPagarOrigem, cancellationToken);

        return await queryService.ObterPorIdAsync(primeiraConta.Id, cancellationToken)
            ?? throw new InvalidOperationException("Falha ao mapear conta criada.");
    }

    /// <summary>Valida o vínculo de origem antes de gravar qualquer coisa.</summary>
    private async Task<ContaPagar?> ObterContaPagarOrigemAsync(Guid? contaPagarOrigemId, CancellationToken cancellationToken)
    {
        if (!contaPagarOrigemId.HasValue)
            return null;

        return await dbContext.ContasPagar
            .SingleOrDefaultAsync(x => x.Id == contaPagarOrigemId.Value, cancellationToken)
            ?? throw ValidationExceptionFactory.Create(
                "ContaVinculadaOrigemId",
                "Conta a pagar de origem não encontrada.");
    }

    private async Task VincularContaPagarOrigemAsync(
        ContaReceber novaConta,
        ContaPagar contaPagar,
        CancellationToken cancellationToken)
    {
        novaConta.VincularContaContraria(contaPagar.Id, TipoContaVinculada.Pagar);
        contaPagar.VincularContaContraria(novaConta.Id, TipoContaVinculada.Receber);
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
