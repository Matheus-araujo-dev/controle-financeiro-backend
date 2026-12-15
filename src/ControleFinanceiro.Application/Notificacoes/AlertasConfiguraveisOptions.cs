namespace ControleFinanceiro.Application.Notificacoes;

/// <summary>Frequência do job de alertas e janela de tolerância de cada horário de envio.</summary>
public sealed class AlertasConfiguraveisOptions
{
    public const string SectionName = "AlertasConfiguraveis";

    /// <summary>De quantos em quantos minutos o job verifica se há horário de envio vencendo.</summary>
    public int IntervaloMinutos { get; set; } = 15;

    /// <summary>Quanto tempo depois do horário configurado o envio ainda é feito (atraso, deploy).</summary>
    public int ToleranciaMinutos { get; set; } = 60;
}
