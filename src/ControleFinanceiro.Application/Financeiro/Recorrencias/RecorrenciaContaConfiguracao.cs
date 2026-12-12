using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Domain.Financeiro;
using TipoDiaRecorrenciaContract = ControleFinanceiro.Contracts.Financeiro.Common.TipoDiaRecorrencia;
using TipoDiaRecorrenciaDomain = ControleFinanceiro.Domain.Financeiro.TipoDiaRecorrencia;
using TipoPeriodicidadeRecorrenciaContract = ControleFinanceiro.Contracts.Financeiro.Common.TipoPeriodicidadeRecorrencia;
using TipoPeriodicidadeRecorrenciaDomain = ControleFinanceiro.Domain.Financeiro.TipoPeriodicidadeRecorrencia;

namespace ControleFinanceiro.Application.Financeiro.Recorrencias;

/// <summary>
/// Configuração de recorrência vinda das telas de contas a pagar e a receber (ARQ-06): validação,
/// datas de início/fim, mapeamento contrato ↔ domínio e criação da regra — antes copiados nos dois
/// helpers.
/// </summary>
internal static class RecorrenciaContaConfiguracao
{
    public static void Validar(DateOnly dataEmissao, RecorrenciaConfigRequest? recorrencia, int quantidadeParcelas)
    {
        if (recorrencia is not null && quantidadeParcelas != 1)
            throw ValidationExceptionFactory.Create("QuantidadeParcelas", "Recorrência inicial não pode ser combinada com parcelamento.");

        if (recorrencia is null) return;

        var dataInicio = DataInicio(dataEmissao, recorrencia);
        var dataFim = DataFim(recorrencia);

        if (dataFim.HasValue && dataFim.Value < dataInicio)
            throw ValidationExceptionFactory.Create("Recorrencia.DataFim", "Data fim deve ser maior ou igual à primeira ocorrência da série.");
    }

    public static DateOnly DataInicio(DateOnly dataEmissao, RecorrenciaConfigRequest recorrencia)
    {
        var tipoDia = TipoDiaDominio(recorrencia.TipoDia);
        return recorrencia.DataInicio.HasValue
            ? RecorrenciaDateHelper.CalculateDateForReferenceMonth(recorrencia.DataInicio.Value, tipoDia, recorrencia.DiaOrdemMensal)
            : RecorrenciaDateHelper.CalculateAutomaticStartDate(dataEmissao, tipoDia, recorrencia.DiaOrdemMensal);
    }

    public static DateOnly? DataFim(RecorrenciaConfigRequest recorrencia) =>
        recorrencia.DataFim.HasValue
            ? RecorrenciaDateHelper.CalculateDateForReferenceMonth(recorrencia.DataFim.Value, TipoDiaDominio(recorrencia.TipoDia), recorrencia.DiaOrdemMensal)
            : null;

    public static RegraRecorrencia CriarRegra(
        TipoLancamentoRecorrencia tipoLancamento, DateOnly dataEmissao, RecorrenciaConfigRequest recorrencia, string templateJson) =>
        RegraRecorrencia.Criar(
            tipoLancamento,
            TipoPeriodicidadeDominio(recorrencia.TipoPeriodicidade),
            TipoDiaDominio(recorrencia.TipoDia),
            recorrencia.DiaOrdemMensal,
            DataInicio(dataEmissao, recorrencia),
            DataFim(recorrencia),
            recorrencia.PermiteEdicaoOcorrenciaIndividual,
            recorrencia.Observacao,
            templateJson);

    public static TipoPeriodicidadeRecorrenciaDomain TipoPeriodicidadeDominio(TipoPeriodicidadeRecorrenciaContract tipo) =>
        tipo switch
        {
            TipoPeriodicidadeRecorrenciaContract.Mensal => TipoPeriodicidadeRecorrenciaDomain.Mensal,
            _ => throw ValidationExceptionFactory.Create("Recorrencia.TipoPeriodicidade", "Tipo de periodicidade de recorrência inválido.")
        };

    public static TipoPeriodicidadeRecorrenciaContract TipoPeriodicidadeContrato(TipoPeriodicidadeRecorrenciaDomain tipo) =>
        tipo switch
        {
            TipoPeriodicidadeRecorrenciaDomain.Mensal => TipoPeriodicidadeRecorrenciaContract.Mensal,
            _ => throw new ArgumentOutOfRangeException(nameof(tipo))
        };

    public static TipoDiaRecorrenciaDomain TipoDiaDominio(TipoDiaRecorrenciaContract tipo) =>
        tipo switch
        {
            TipoDiaRecorrenciaContract.DiaFixo => TipoDiaRecorrenciaDomain.DiaFixo,
            TipoDiaRecorrenciaContract.DiaUtil => TipoDiaRecorrenciaDomain.DiaUtil,
            _ => throw ValidationExceptionFactory.Create("Recorrencia.TipoDia", "Tipo de dia de recorrência inválido.")
        };

    public static TipoDiaRecorrenciaContract TipoDiaContrato(TipoDiaRecorrenciaDomain tipo) =>
        tipo switch
        {
            TipoDiaRecorrenciaDomain.DiaFixo => TipoDiaRecorrenciaContract.DiaFixo,
            TipoDiaRecorrenciaDomain.DiaUtil => TipoDiaRecorrenciaContract.DiaUtil,
            _ => throw new ArgumentOutOfRangeException(nameof(tipo))
        };
}
