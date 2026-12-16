using System.Text.Json;
using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.Financeiro;

public sealed class RegraRecorrencia : TenantEntityExcluivel
{
    private RegraRecorrencia()
    {
    }

    public TipoLancamentoRecorrencia TipoLancamento { get; private set; }

    public TipoPeriodicidadeRecorrencia TipoPeriodicidade { get; private set; }

    public TipoDiaRecorrencia TipoDia { get; private set; }

    public int DiaOrdemMensal { get; private set; }

    public DateOnly DataInicio { get; private set; }

    public DateOnly? DataFim { get; private set; }

    public bool Ativa { get; private set; }

    public bool Encerrada { get; private set; }

    public DateOnly? GerarAPartirDe { get; private set; }

    public bool PermiteEdicaoOcorrenciaIndividual { get; private set; }

    public string? Observacao { get; private set; }

    public string TemplateJson { get; private set; } = string.Empty;

    /// <summary>Recorrência importante: as ocorrências entram no alerta "recorrências importantes".</summary>
    public bool Avisar { get; private set; }

    public void DefinirAviso(bool avisar) => Avisar = avisar;

    /// <summary>
    /// Códigos de pagamento por competência (mês "yyyy-MM" → código normalizado), em JSON. A
    /// ocorrência gerada para a competência nasce com o código; ocorrências já geradas e em aberto
    /// são atualizadas pela aplicação ao salvar.
    /// </summary>
    public string? CodigosPagamentoJson { get; private set; }

    public IReadOnlyDictionary<string, string> CodigosPagamento =>
        string.IsNullOrWhiteSpace(CodigosPagamentoJson)
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : JsonSerializer.Deserialize<Dictionary<string, string>>(CodigosPagamentoJson)
              ?? new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// Reembolso recorrente da regra (só conta a pagar): grupo de reembolso compartilhado por todas as
    /// ocorrências e o modelo (JSON) que cada ocorrência copia — pagadores, recebedor, forma, valor,
    /// rateio e o padrão de vencimento. Nulo quando a despesa recorrente não tem reembolso recorrente.
    /// </summary>
    public Guid? GrupoReembolsoRecorrenteId { get; private set; }

    public string? ReembolsoRecorrenteJson { get; private set; }

    public void DefinirReembolsoRecorrente(Guid grupoReembolsoId, string modeloJson)
    {
        if (TipoLancamento != TipoLancamentoRecorrencia.ContaPagar)
            throw new InvalidOperationException("Reembolso recorrente só existe em recorrência de conta a pagar.");
        if (grupoReembolsoId == Guid.Empty)
            throw new ArgumentException("Grupo do reembolso é obrigatório.", nameof(grupoReembolsoId));
        if (string.IsNullOrWhiteSpace(modeloJson))
            throw new ArgumentException("Modelo do reembolso é obrigatório.", nameof(modeloJson));
        GrupoReembolsoRecorrenteId = grupoReembolsoId;
        ReembolsoRecorrenteJson = modeloJson;
    }

    public void RemoverReembolsoRecorrente()
    {
        GrupoReembolsoRecorrenteId = null;
        ReembolsoRecorrenteJson = null;
    }

    public static string ChaveCompetencia(DateOnly data) => $"{data.Year:D4}-{data.Month:D2}";

    public string? ObterCodigoPagamento(DateOnly competencia) =>
        CodigosPagamento.TryGetValue(ChaveCompetencia(competencia), out var codigo) ? codigo : null;

    /// <summary>Define (ou remove, com nulo) o código de pagamento de uma competência.</summary>
    public void DefinirCodigoPagamento(DateOnly competencia, CodigoPagamento? codigo)
    {
        var atuais = new SortedDictionary<string, string>(
            CodigosPagamento.ToDictionary(x => x.Key, x => x.Value), StringComparer.Ordinal);
        var chave = ChaveCompetencia(competencia);
        if (codigo is null) atuais.Remove(chave);
        else atuais[chave] = codigo.Valor;
        CodigosPagamentoJson = atuais.Count == 0 ? null : JsonSerializer.Serialize(atuais);
    }

    public static RegraRecorrencia Criar(
        TipoLancamentoRecorrencia tipoLancamento,
        TipoPeriodicidadeRecorrencia tipoPeriodicidade,
        TipoDiaRecorrencia tipoDia,
        int diaOrdemMensal,
        DateOnly dataInicio,
        DateOnly? dataFim,
        bool permiteEdicaoOcorrenciaIndividual,
        string? observacao,
        string templateJson)
    {
        var regra = new RegraRecorrencia();
        regra.DefinirCampos(
            tipoLancamento,
            tipoPeriodicidade,
            tipoDia,
            diaOrdemMensal,
            dataInicio,
            dataFim,
            ativa: true,
            permiteEdicaoOcorrenciaIndividual,
            observacao,
            templateJson);
        return regra;
    }

    public void Atualizar(
        TipoPeriodicidadeRecorrencia tipoPeriodicidade,
        TipoDiaRecorrencia tipoDia,
        int diaOrdemMensal,
        DateOnly dataInicio,
        DateOnly? dataFim,
        bool permiteEdicaoOcorrenciaIndividual,
        string? observacao,
        string templateJson)
    {
        DefinirCampos(
            TipoLancamento,
            tipoPeriodicidade,
            tipoDia,
            diaOrdemMensal,
            dataInicio,
            dataFim,
            Ativa,
            permiteEdicaoOcorrenciaIndividual,
            observacao,
            templateJson);
    }

    public void Pausar()
    {
        if (Encerrada) throw new InvalidOperationException("Recorrência encerrada não pode ser pausada.");
        Ativa = false;
    }

    public void Retomar(DateOnly hoje)
    {
        if (Encerrada) throw new InvalidOperationException("Recorrência encerrada não pode ser retomada.");
        if (Ativa) return;
        GerarAPartirDe = new DateOnly(hoje.Year, hoje.Month, 1);

        Ativa = true;
    }

    public void Encerrar(DateOnly dataFim)
    {
        if (dataFim < DataInicio)
        {
            throw new ArgumentException("Data fim deve ser maior ou igual à data de início.", nameof(dataFim));
        }

        DataFim = dataFim;
        Ativa = false;
        Encerrada = true;
    }

    public IReadOnlyCollection<DateOnly> CalcularDatasPendentes(
        IReadOnlyCollection<DateOnly> datasExistentes,
        DateOnly ateData)
    {
        if (!Ativa || ateData < DataInicio)
        {
            return [];
        }

        var dataLimite = DataFim.HasValue && DataFim.Value < ateData
            ? DataFim.Value
            : ateData;

        var datas = new List<DateOnly>();
        // A identidade de uma ocorrência mensal é o mês, não o dia: se o usuário mudar o
        // vencimento de uma ocorrência (ou o dia da regra), o mês continua atendido e não
        // deve ganhar uma segunda conta na próxima geração.
        // Uma conta anterior ao início da regra (a conta de origem com vencimento antes de
        // DataInicio) não é ocorrência da série e não atende o mês.
        var mesesExistentes = datasExistentes
            .Where(d => d >= DataInicio)
            .Select(d => (d.Year, d.Month))
            .ToHashSet();
        
        // Após uma retomada, não gerar cobranças retroativas do período pausado.
        var inicioGeracao = GerarAPartirDe.HasValue && GerarAPartirDe.Value > DataInicio ? GerarAPartirDe.Value : DataInicio;
        var dataReferencia = new DateOnly(inicioGeracao.Year, inicioGeracao.Month, 1);
        var dataLimiteReferencia = new DateOnly(dataLimite.Year, dataLimite.Month, 1);

        while (dataReferencia <= dataLimiteReferencia)
        {
            var dataOcorrencia = CalcularDataParaMes(dataReferencia.Year, dataReferencia.Month);
            
            if (dataOcorrencia >= DataInicio && dataOcorrencia <= dataLimite && !mesesExistentes.Contains((dataOcorrencia.Year, dataOcorrencia.Month)))
            {
                datas.Add(dataOcorrencia);
            }

            dataReferencia = dataReferencia.AddMonths(1);
        }

        return datas;
    }

    private void DefinirCampos(
        TipoLancamentoRecorrencia tipoLancamento,
        TipoPeriodicidadeRecorrencia tipoPeriodicidade,
        TipoDiaRecorrencia tipoDia,
        int diaOrdemMensal,
        DateOnly dataInicio,
        DateOnly? dataFim,
        bool ativa,
        bool permiteEdicaoOcorrenciaIndividual,
        string? observacao,
        string templateJson)
    {
        if (tipoPeriodicidade != TipoPeriodicidadeRecorrencia.Mensal)
        {
            throw new ArgumentOutOfRangeException(nameof(tipoPeriodicidade), "Periodicidade não suportada.");
        }

        if (diaOrdemMensal is < 1 or > 31)
        {
            throw new ArgumentException("Dia de ordem mensal inválido.", nameof(diaOrdemMensal));
        }

        if (dataFim.HasValue && dataFim.Value < dataInicio)
        {
            throw new ArgumentException("Data fim deve ser maior ou igual à data de início.", nameof(dataFim));
        }

        if (string.IsNullOrWhiteSpace(templateJson))
        {
            throw new ArgumentException("Template da recorrência é obrigatório.", nameof(templateJson));
        }

        TipoLancamento = tipoLancamento;
        TipoPeriodicidade = tipoPeriodicidade;
        TipoDia = tipoDia;
        DiaOrdemMensal = diaOrdemMensal;
        DataInicio = dataInicio;
        DataFim = dataFim;
        Ativa = ativa;
        PermiteEdicaoOcorrenciaIndividual = permiteEdicaoOcorrenciaIndividual;
        Observacao = string.IsNullOrWhiteSpace(observacao) ? null : observacao.Trim();
        TemplateJson = templateJson;
    }

    public DateOnly CalcularDataParaMes(int ano, int mes)
    {
        return TipoDia == TipoDiaRecorrencia.DiaUtil
            ? CalendarioBrasil.ObterDiaUtil(ano, mes, DiaOrdemMensal)
            : AjustarParaDiaFixo(ano, mes, DiaOrdemMensal);
    }

    private static DateOnly AjustarParaDiaFixo(int year, int month, int dia)
    {
        var ultimoDia = DateTime.DaysInMonth(year, month);
        return new DateOnly(year, month, Math.Min(dia, ultimoDia));
    }

}
