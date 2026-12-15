using System.Globalization;
using ControleFinanceiro.Contracts.Financeiro.Common;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Recorrência automática nas operações guiadas (criar_lancamento/criar_recebimento),
/// equivalente à opção da tela: monta o mesmo <see cref="RecorrenciaConfigRequest"/>
/// que a tela envia, para o serviço de criação gerar a regra ligada ao lançamento.
/// A primeira ocorrência é o próprio lançamento; a regra gera as seguintes.
/// </summary>
internal static class RecorrenciaOperacao
{
    public static IReadOnlyList<CampoOperacao> Campos { get; } =
    [
        new("recorrente", TipoCampo.Booleano,
            "true para lançar como recorrência automática mensal (igual à tela): cria o lançamento e a regra que gera os próximos meses."),
        new("recorrenciaDiaVencimento", TipoCampo.Inteiro,
            "Dia do vencimento de cada ocorrência mensal (1 a 31; padrão: o dia do vencimento deste lançamento)."),
        new("recorrenciaTipoDia", TipoCampo.Texto,
            "Como o dia é calculado: 'diaFixo' (padrão) ou 'diaUtil' (n-ésimo dia útil do mês).",
            Valores: ["diaFixo", "diaUtil"]),
        new("recorrenciaDataFim", TipoCampo.Data,
            "Última ocorrência da recorrência (ex.: 2027-05-01 para última cobrança em maio/2027). Omita para recorrência sem data fim.")
    ];

    /// <summary>
    /// Lê os campos de recorrência, registra pendências/resumo no plano e devolve a
    /// configuração pronta para o request de criação (null quando não é recorrente
    /// ou quando há pendência).
    /// </summary>
    public static RecorrenciaConfigRequest? Planejar(
        PlanoOperacao plano, DadosOperacao dados, DateOnly vencimento, int parcelas)
    {
        var recorrenteInformado = dados.Booleano("recorrente");
        var diaInformado = dados.Inteiro("recorrenciaDiaVencimento");
        var tipoDiaTexto = dados.Texto("recorrenciaTipoDia");
        var dataFim = dados.Data("recorrenciaDataFim");
        var algumDetalhe = diaInformado is not null || tipoDiaTexto is not null || dataFim is not null;

        if (recorrenteInformado == false)
        {
            if (algumDetalhe)
                plano.Pendente("recorrente",
                    "Foram informados detalhes de recorrência, mas 'recorrente' veio false. É recorrente ou não?");
            return null;
        }

        if (recorrenteInformado != true && !algumDetalhe)
            return null;

        if (parcelas > 1)
        {
            plano.Pendente("recorrente",
                "Recorrência automática não pode ser combinada com parcelamento. Quer recorrente mensal ou parcelado?");
            return null;
        }

        var dia = diaInformado ?? vencimento.Day;
        if (dia is < 1 or > 31)
        {
            plano.Pendente("recorrenciaDiaVencimento", "O dia de vencimento da recorrência deve ficar entre 1 e 31.");
            return null;
        }

        var tipoDia = TipoDiaRecorrencia.DiaFixo;
        if (tipoDiaTexto is not null)
        {
            switch (tipoDiaTexto.Trim().ToLowerInvariant())
            {
                case "diafixo" or "fixo":
                    tipoDia = TipoDiaRecorrencia.DiaFixo;
                    break;
                case "diautil" or "util" or "útil":
                    tipoDia = TipoDiaRecorrencia.DiaUtil;
                    break;
                default:
                    plano.Pendente("recorrenciaTipoDia", $"'{tipoDiaTexto}' não é um tipo de dia válido. Use 'diaFixo' ou 'diaUtil'.");
                    return null;
            }
        }

        if (dataFim is { } fim)
        {
            // O serviço ajusta a data fim para o dia da regra naquele mês; a última
            // ocorrência não pode cair antes deste lançamento.
            var ultimoDiaMes = DateTime.DaysInMonth(fim.Year, fim.Month);
            var ultimaOcorrencia = new DateOnly(fim.Year, fim.Month, Math.Min(dia, ultimoDiaMes));
            if (ultimaOcorrencia < vencimento)
            {
                plano.Pendente("recorrenciaDataFim",
                    $"A última ocorrência ({Formato.Data(ultimaOcorrencia)}) fica antes deste lançamento ({Formato.Data(vencimento)}). Qual é a data da última cobrança?");
                return null;
            }
        }

        var exibicao = tipoDia == TipoDiaRecorrencia.DiaUtil
            ? $"mensal, {dia}º dia útil"
            : $"mensal, todo dia {dia}";
        exibicao += dataFim is { } f
            ? $", última cobrança em {f.ToString("MM/yyyy", CultureInfo.InvariantCulture)}"
            : ", sem data fim";

        plano.Definir("recorrencia", "Recorrência", exibicao,
            $"{dia}|{tipoDia}|{dataFim?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "sem-fim"}",
            OrigemValor.Informado);

        return new RecorrenciaConfigRequest(
            TipoPeriodicidadeRecorrencia.Mensal,
            tipoDia,
            dia,
            DataInicio: null,
            DataFim: dataFim,
            PermiteEdicaoOcorrenciaIndividual: true,
            Observacao: null);
    }
}
