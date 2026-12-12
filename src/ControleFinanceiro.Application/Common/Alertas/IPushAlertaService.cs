using ControleFinanceiro.Domain.FinanceAI;

namespace ControleFinanceiro.Application.Common.Alertas;

public interface IPushAlertaService
{
    string GetVapidPublicKey();
    Task<ResultadoEnvioPush> EnviarAsync(PushSubscription subscription, string titulo, string corpo, CancellationToken cancellationToken);
}

public enum ResultadoEnvioPush
{
    /// <summary>O serviço de push aceitou a mensagem.</summary>
    Enviado,

    /// <summary>Não enviado (desativado, endpoint recusado ou erro do serviço); tentar de novo depois.</summary>
    Falhou,

    /// <summary>O serviço respondeu 404/410: a inscrição não existe mais e deve ser desativada.</summary>
    InscricaoExpirada
}
