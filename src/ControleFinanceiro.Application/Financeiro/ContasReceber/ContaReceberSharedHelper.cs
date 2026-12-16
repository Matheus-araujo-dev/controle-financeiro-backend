using System.Text.Json;
using ControleFinanceiro.Application.Common.Cache;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Cadastros.ContasGerenciais;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;
using TipoPeriodicidadeRecorrenciaContract = ControleFinanceiro.Contracts.Financeiro.Common.TipoPeriodicidadeRecorrencia;
using TipoPeriodicidadeRecorrenciaDomain = ControleFinanceiro.Domain.Financeiro.TipoPeriodicidadeRecorrencia;
using TipoDiaRecorrenciaContract = ControleFinanceiro.Contracts.Financeiro.Common.TipoDiaRecorrencia;
using TipoDiaRecorrenciaDomain = ControleFinanceiro.Domain.Financeiro.TipoDiaRecorrencia;

namespace ControleFinanceiro.Application.Financeiro.ContasReceber;

/// <summary>Shared validation, mapping and template helpers used across the focused ContaReceber services.</summary>
public sealed class ContaReceberSharedHelper(IAppDbContext dbContext, ILookupCacheService lookupCache)
{
    // ── Instance: needs dbContext or lookupCache ──────────────────────────────

    internal async Task<bool> ValidarCriacaoOuAtualizacaoAsync(
        Guid pagadorId,
        Guid? recebedorId,
        Guid formaPagamentoId,
        Guid? cartaoId,
        Guid? contaBancariaId,
        DateOnly? dataLiquidacao,
        int quantidadeParcelas,
        IReadOnlyCollection<RateioRequest> rateios,
        CancellationToken cancellationToken)
    {
        // ARQ-06: mesmos papéis exigidos em contas a pagar — quem paga precisa estar marcado como
        // pagador e quem recebe, como recebedor.
        var pagador = await dbContext.Pessoas.AsNoTracking()
            .Where(x => x.Id == pagadorId)
            .Select(x => new { x.Nome, x.Ativo, x.EhPagador })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw ValidationExceptionFactory.Create("PagadorId", "Pagador não encontrado.");

        if (!pagador.Ativo)
            throw ValidationExceptionFactory.Create("PagadorId",
                $"A pessoa '{pagador.Nome}' está inativa e não pode ser usada em lançamentos. Reative-a no cadastro ou escolha outra pessoa.");

        if (!pagador.EhPagador)
            throw ValidationExceptionFactory.Create("PagadorId", "A pessoa selecionada não está marcada como pagador.");

        if (recebedorId.HasValue)
        {
            var recebedor = await dbContext.Pessoas.AsNoTracking()
                .Where(x => x.Id == recebedorId.Value)
                .Select(x => new { x.Nome, x.Ativo, x.EhRecebedor })
                .SingleOrDefaultAsync(cancellationToken)
                ?? throw ValidationExceptionFactory.Create("RecebedorId", "Recebedor não encontrado.");

            if (!recebedor.Ativo)
                throw ValidationExceptionFactory.Create("RecebedorId",
                    $"A pessoa '{recebedor.Nome}' está inativa e não pode ser usada em lançamentos. Reative-a no cadastro ou escolha outra pessoa.");

            if (!recebedor.EhRecebedor)
                throw ValidationExceptionFactory.Create("RecebedorId", "A pessoa selecionada não está marcada como recebedor.");
        }

        var formaPagamento = await lookupCache.GetFormaPagamentoByIdAsync(formaPagamentoId, cancellationToken);
        if (formaPagamento is null)
            throw ValidationExceptionFactory.Create("FormaPagamentoId", "Forma de pagamento não encontrada.");

        if (quantidadeParcelas < 1)
            throw ValidationExceptionFactory.Create("QuantidadeParcelas", "Quantidade de parcelas deve ser maior que zero.");

        if (cartaoId.HasValue &&
            !await dbContext.Cartoes.AnyAsync(x => x.Id == cartaoId.Value, cancellationToken))
            throw ValidationExceptionFactory.Create("CartaoId", "Cartão não encontrado.");

        if (contaBancariaId.HasValue &&
            !await dbContext.ContasBancarias.AnyAsync(x => x.Id == contaBancariaId.Value, cancellationToken))
            throw ValidationExceptionFactory.Create("ContaBancariaId", "Conta bancária não encontrada.");

        await ContaGerencialLancamentoValidator.ValidarContasLancaveisPorTipoAsync(
            dbContext,
            rateios.Select(x => x.ContaGerencialId).ToArray(),
            TipoContaGerencial.Receita,
            "Rateios",
            "Uma ou mais contas gerenciais não foram encontradas.",
            "Somente contas gerenciais filhas podem ser usadas em rateios.",
            "Contas a receber aceitam apenas contas gerenciais de receita.",
            cancellationToken);

        var liquidarNaCriacao = formaPagamento.BaixarAutomaticamente || dataLiquidacao.HasValue;

        if (liquidarNaCriacao && !contaBancariaId.HasValue)
            throw ValidationExceptionFactory.Create("ContaBancariaId", "Conta bancária é obrigatória para liquidação.");

        return liquidarNaCriacao;
    }

    internal async Task<RegraRecorrencia> ObterRegraRecorrenciaObrigatoriaAsync(
        ContaReceber conta, CancellationToken cancellationToken)
    {
        if (!conta.RegraRecorrenciaId.HasValue)
            throw ValidationExceptionFactory.Create("Recorrencia", "A conta informada não possui regra de recorrência.");

        return await dbContext.RegrasRecorrencia.SingleAsync(x => x.Id == conta.RegraRecorrenciaId.Value, cancellationToken);
    }

    internal async Task SincronizarRateiosContaAsync(ContaReceber conta, CancellationToken cancellationToken)
    {
        var existentes = await dbContext.RateiosContaGerencial
            .Where(x => x.ContaReceberId == conta.Id)
            .ToListAsync(cancellationToken);
        dbContext.RateiosContaGerencial.RemoveRange(existentes);
        // Rateios incluídos por uma sincronização anterior na mesma unidade de trabalho ainda não
        // estão no banco: descarta os que não fazem mais parte da conta para não gravar em dobro.
        var pendentes = dbContext.RateiosContaGerencial.Local
            .Where(x => x.ContaReceberId == conta.Id && !conta.Rateios.Contains(x) && !existentes.Contains(x))
            .ToList();
        dbContext.RateiosContaGerencial.RemoveRange(pendentes);
        dbContext.RateiosContaGerencial.AddRange(conta.Rateios);
    }

    internal async Task<decimal> CalcularSaldoLiquidadoAsync(Guid contaId, CancellationToken cancellationToken) =>
        await dbContext.MovimentacoesFinanceiras
            .Where(x => x.ContaReceberId == contaId &&
                        x.Natureza == NaturezaMovimentacao.Realizada &&
                        x.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
            .SumAsync(x => (decimal?)x.Valor, cancellationToken) ?? 0m;

    internal async Task<IReadOnlyCollection<RateioPlano>> RecalcularRateiosAsync(
        Guid contaId, decimal novoValorLiquido, CancellationToken cancellationToken)
    {
        var rateiosOriginais = (await (
            from rateio in dbContext.RateiosContaGerencial.AsNoTracking()
            join cg in dbContext.ContasGerenciais.AsNoTracking() on rateio.ContaGerencialId equals cg.Id
            where rateio.ContaReceberId == contaId
            orderby cg.Descricao
            select new { rateio.ContaGerencialId, rateio.Valor })
            .ToArrayAsync(cancellationToken))
            .Select(r => RateioPlano.CreateSigned(r.ContaGerencialId, r.Valor))
            .ToArray();

        if (rateiosOriginais.Length == 0)
            throw ValidationExceptionFactory.Create("Rateios", "Ao menos um rateio é obrigatório.");

        if (rateiosOriginais.Length == 1)
            return [RateioPlano.Create(rateiosOriginais[0].ContaGerencialId, novoValorLiquido)];

        var totalOriginal = rateiosOriginais.Sum(x => x.Valor);
        if (totalOriginal <= 0)
            throw ValidationExceptionFactory.Create("Rateios", "Valor base de rateio inválido.");

        var planos = new List<RateioPlano>(rateiosOriginais.Length);
        decimal acumulado = 0m;

        for (var i = 0; i < rateiosOriginais.Length - 1; i++)
        {
            var rateio = rateiosOriginais[i];
            var valor = decimal.Round(novoValorLiquido * (rateio.Valor / totalOriginal), 2, MidpointRounding.AwayFromZero);
            acumulado += valor;
            planos.Add(RateioPlano.Create(rateio.ContaGerencialId, valor));
        }

        var ultimo = rateiosOriginais[^1];
        planos.Add(RateioPlano.Create(ultimo.ContaGerencialId, decimal.Round(novoValorLiquido - acumulado, 2, MidpointRounding.AwayFromZero)));
        return planos;
    }

    internal async Task AtualizarTemplateRecorrenciaAsync(
        Guid regraRecorrenciaId, decimal novoValorLiquido,
        IReadOnlyCollection<RateioPlano> novosRateios, CancellationToken cancellationToken)
    {
        var regra = await dbContext.RegrasRecorrencia.SingleAsync(x => x.Id == regraRecorrenciaId, cancellationToken);
        var template = DesserializarTemplate(regra.TemplateJson);
        var novoTemplate = template with
        {
            ValorOriginal = decimal.Round(novoValorLiquido + template.ValorDesconto - template.ValorJuros - template.ValorMulta, 2, MidpointRounding.AwayFromZero),
            Rateios = novosRateios.Select(r => new RateioRecorrenciaTemplate(r.ContaGerencialId, r.Valor)).ToArray()
        };
        regra.Atualizar(
            regra.TipoPeriodicidade, regra.TipoDia, regra.DiaOrdemMensal,
            regra.DataInicio, regra.DataFim,
            regra.PermiteEdicaoOcorrenciaIndividual, regra.Observacao,
            JsonSerializer.Serialize(novoTemplate));
    }

    /// <summary>Novo valor nas ocorrências ainda abertas da regra a partir da data (igual a contas a pagar).</summary>
    internal async Task AtualizarValorFuturasAsync(Guid regraRecorrenciaId, DateOnly aPartirDe, decimal novoValorLiquido, CancellationToken cancellationToken)
    {
        var futuras = await dbContext.ContasReceber
            .Where(x => x.RegraRecorrenciaId == regraRecorrenciaId &&
                        x.DataVencimento >= aPartirDe &&
                        x.StatusContaId != StatusConta.LiquidadaId &&
                        x.StatusContaId != StatusConta.CanceladaId)
            .ToListAsync(cancellationToken);

        foreach (var futura in futuras)
        {
            var novosRateios = await RecalcularRateiosAsync(futura.Id, novoValorLiquido, cancellationToken);
            futura.AtualizarValorLiquido(novoValorLiquido, novosRateios);
            await SincronizarRateiosContaAsync(futura, cancellationToken);
        }
    }

    internal ILookupCacheService LookupCache => lookupCache;
    internal IAppDbContext DbContext => dbContext;

    // ── Static helpers ────────────────────────────────────────────────────────

    internal static IReadOnlyCollection<RateioPlano> ConverterRateios(IReadOnlyCollection<RateioRequest> rateios)
    {
        try { return rateios.Select(x => RateioPlano.Create(x.ContaGerencialId, x.Valor)).ToArray(); }
        catch (ArgumentException ex) { throw ValidationExceptionFactory.Create("Rateios", ex.Message); }
    }

    internal static IReadOnlyCollection<MovimentacaoFinanceira> AplicarLiquidacaoAutomatica(
        IReadOnlyCollection<ContaReceber> contas, DateOnly? dataLiquidacao, Guid contaBancariaId)
    {
        var movimentos = new List<MovimentacaoFinanceira>(contas.Count);
        foreach (var conta in contas)
        {
            var data = (dataLiquidacao ?? conta.DataEmissao).AddMonths(conta.NumeroParcela - 1);
            conta.Liquidar(data, contaBancariaId);
            movimentos.Add(MovimentacaoFinanceira.CriarLiquidacaoContaReceber(
                conta.Id, contaBancariaId, data, conta.ValorLiquido,
                StatusMovimentacao.EfetivadaId, conta.Descricao));
        }
        return movimentos;
    }

    internal static ApplicationValidationException ConverterParaValidacao(Exception exception) =>
        ValidationExceptionFactory.Create("Request", exception.Message);

    internal static TipoPeriodicidadeRecorrenciaDomain MapearTipoPeriodicidadeDominio(TipoPeriodicidadeRecorrenciaContract tipo) =>
        RecorrenciaContaConfiguracao.TipoPeriodicidadeDominio(tipo);

    internal static TipoPeriodicidadeRecorrenciaContract MapearTipoPeriodicidadeContrato(TipoPeriodicidadeRecorrenciaDomain tipo) =>
        RecorrenciaContaConfiguracao.TipoPeriodicidadeContrato(tipo);

    internal static TipoDiaRecorrenciaDomain MapearTipoDiaDominio(TipoDiaRecorrenciaContract tipo) =>
        RecorrenciaContaConfiguracao.TipoDiaDominio(tipo);

    internal static TipoDiaRecorrenciaContract MapearTipoDiaContrato(TipoDiaRecorrenciaDomain tipo) =>
        RecorrenciaContaConfiguracao.TipoDiaContrato(tipo);

    internal static void ValidarRecorrencia(DateOnly dataEmissao, RecorrenciaConfigRequest? recorrencia, int quantidadeParcelas) =>
        RecorrenciaContaConfiguracao.Validar(dataEmissao, recorrencia, quantidadeParcelas);

    internal static DateOnly ResolveDataInicioRecorrencia(DateOnly dataEmissao, RecorrenciaConfigRequest recorrencia) =>
        RecorrenciaContaConfiguracao.DataInicio(dataEmissao, recorrencia);

    internal static DateOnly? ResolveDataFimRecorrencia(RecorrenciaConfigRequest recorrencia) =>
        RecorrenciaContaConfiguracao.DataFim(recorrencia);

    internal static RegraRecorrencia CriarRegraRecorrencia(CriarContaReceberRequest request, RecorrenciaConfigRequest recorrencia)
    {
        GarantirResponsavelRecorrencia(request.RecebedorId);
        return BuildRegraRecorrencia(request.DataEmissao, recorrencia, SerializarTemplate(request));
    }

    internal static RegraRecorrencia CriarRegraRecorrencia(AtualizarContaReceberRequest request, RecorrenciaConfigRequest recorrencia)
    {
        GarantirResponsavelRecorrencia(request.RecebedorId);
        return BuildRegraRecorrencia(request.DataEmissao, recorrencia, SerializarTemplate(request));
    }

    internal const string MensagemRecorrenciaSemResponsavel =
        "Recorrência precisa de um membro responsável (recebedor): sem ele as próximas ocorrências nascem sem responsável.";

    /// <summary>Recorrência a receber não nasce (nem tem o modelo regravado) sem membro responsável.</summary>
    internal static void GarantirResponsavelRecorrencia(Guid? recebedorId)
    {
        if (recebedorId is null || recebedorId == Guid.Empty)
            throw ValidationExceptionFactory.Create("RecebedorId", MensagemRecorrenciaSemResponsavel);
    }

    private static RegraRecorrencia BuildRegraRecorrencia(DateOnly dataEmissao, RecorrenciaConfigRequest recorrencia, string templateJson) =>
        RecorrenciaContaConfiguracao.CriarRegra(TipoLancamentoRecorrencia.ContaReceber, dataEmissao, recorrencia, templateJson);

    internal static string SerializarTemplate(CriarContaReceberRequest request) =>
        JsonSerializer.Serialize(new ContaReceberRecorrenciaTemplate(
            request.NumeroDocumento, request.DataEmissao, request.RecebedorId,
            request.PagadorId, request.DataVencimento, request.FormaPagamentoId,
            request.CartaoId, request.ContaBancariaId, request.ValorOriginal,
            request.ValorDesconto, request.ValorJuros, request.ValorMulta,
            request.Descricao, request.Observacao,
            request.Rateios.Select(x => new RateioRecorrenciaTemplate(x.ContaGerencialId, x.Valor)).ToArray()));

    internal static string SerializarTemplate(AtualizarContaReceberRequest request) =>
        JsonSerializer.Serialize(new ContaReceberRecorrenciaTemplate(
            request.NumeroDocumento, request.DataEmissao, request.RecebedorId,
            request.PagadorId, request.DataVencimento, request.FormaPagamentoId,
            request.CartaoId, request.ContaBancariaId, request.ValorOriginal,
            request.ValorDesconto, request.ValorJuros, request.ValorMulta,
            request.Descricao, request.Observacao,
            request.Rateios.Select(x => new RateioRecorrenciaTemplate(x.ContaGerencialId, x.Valor)).ToArray()));

    internal static ContaReceberRecorrenciaTemplate DesserializarTemplate(string templateJson) =>
        JsonSerializer.Deserialize<ContaReceberRecorrenciaTemplate>(templateJson)
        ?? throw new InvalidOperationException("Template de recorrência inválido.");

    internal static AtualizarContaReceberRequest AjustarRequestParaMes(AtualizarContaReceberRequest request, int monthOffset) =>
        request with
        {
            DataEmissao = RecorrenciaDateHelper.Shift(request.DataEmissao, monthOffset),
            DataVencimento = RecorrenciaDateHelper.Shift(request.DataVencimento, monthOffset)
        };

    internal static LancamentoOrigem MapearOrigem(OrigemLancamento origem) =>
        origem switch
        {
            OrigemLancamento.Manual => LancamentoOrigem.Manual,
            OrigemLancamento.Recorrencia => LancamentoOrigem.Recorrencia,
            OrigemLancamento.Importacao => LancamentoOrigem.Importacao,
            OrigemLancamento.AgenteIA => LancamentoOrigem.AgenteIA,
            OrigemLancamento.Plano => LancamentoOrigem.Plano,
            _ => throw new ArgumentOutOfRangeException(nameof(origem))
        };

    internal static RecorrenciaResponse? MapearRecorrencia(RegraRecorrencia? regra) =>
        regra is null
            ? null
            : new RecorrenciaResponse(
                regra.Id,
                MapearTipoPeriodicidadeContrato(regra.TipoPeriodicidade),
                MapearTipoDiaContrato(regra.TipoDia),
                regra.DiaOrdemMensal,
                regra.DataInicio,
                regra.DataFim,
                regra.Ativa,
                regra.PermiteEdicaoOcorrenciaIndividual,
                regra.Observacao,
                regra.Encerrada);

    internal static ContaReceber CriarOcorrenciaRecorrente(
        ContaReceberRecorrenciaTemplate template, Guid regraRecorrenciaId, DateOnly dataVencimento, DateOnly hoje)
    {
        var monthOffset = RecorrenciaDateHelper.CalculateMonthOffset(template.DataVencimento, dataVencimento);
        var statusInicial = dataVencimento.Year > hoje.Year || (dataVencimento.Year == hoje.Year && dataVencimento.Month > hoje.Month)
            ? StatusConta.FuturoId
            : StatusConta.PendenteId;
        return ContaReceber.Criar(
            template.NumeroDocumento,
            RecorrenciaDateHelper.Shift(template.DataEmissao, monthOffset),
            template.RecebedorId, template.PagadorId, dataVencimento,
            template.FormaPagamentoId, template.CartaoId, template.ContaBancariaId,
            template.ValorOriginal, template.ValorDesconto, template.ValorJuros, template.ValorMulta,
            1, 1, null, template.Descricao, template.Observacao,
            statusInicial, true, regraRecorrenciaId, OrigemLancamento.Recorrencia,
            template.Rateios.Select(x => RateioPlano.Create(x.ContaGerencialId, x.Valor)).ToArray());
    }

    internal static void AtualizarContaExistente(ContaReceber conta, AtualizarContaReceberRequest request)
    {
        try
        {
            conta.Atualizar(
                request.NumeroDocumento, request.DataEmissao, request.RecebedorId,
                request.PagadorId, request.DataVencimento, request.FormaPagamentoId,
                request.CartaoId, request.ContaBancariaId, request.ValorOriginal,
                request.ValorDesconto, request.ValorJuros, request.ValorMulta,
                request.Descricao, request.Observacao,
                ConverterRateios(request.Rateios));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            throw ConverterParaValidacao(ex);
        }
    }
}
