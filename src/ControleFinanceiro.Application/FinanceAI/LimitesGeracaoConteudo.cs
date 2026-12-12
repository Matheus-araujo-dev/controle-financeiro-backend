namespace ControleFinanceiro.Application.FinanceAI;

/// <summary>
/// Tetos dos arquivos gerados pelo agente (SEG-16). Os argumentos vêm do modelo (ou de um
/// cliente MCP): um gráfico 20000x20000 ou uma planilha com milhões de linhas alocaria
/// memória suficiente para derrubar o container.
/// </summary>
public static class LimitesGeracaoConteudo
{
    public const int DimensaoMinimaGraficoPx = 100;
    public const int DimensaoMaximaGraficoPx = 4000;
    public const int MaximoPontosGrafico = 1000;
    public const int MaximoLinhasPlanilha = 50_000;
    public const int MaximoColunasPlanilha = 100;
    public const int MaximoAbasPlanilha = 20;
    public const int MaximoSlides = 50;
    public const int MaximoCaracteresPdf = 200_000;

    /// <summary>Por quanto tempo um arquivo gerado fica disponível para download.</summary>
    public static readonly TimeSpan Retencao = TimeSpan.FromDays(7);

    public static int DimensaoGrafico(int? solicitada, int padrao) =>
        Math.Clamp(solicitada ?? padrao, DimensaoMinimaGraficoPx, DimensaoMaximaGraficoPx);
}
