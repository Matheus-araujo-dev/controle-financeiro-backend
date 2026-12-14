using System.ComponentModel.DataAnnotations;

namespace ControleFinanceiro.Contracts.Alertas;

public sealed record ConfiguracaoNotificacaoResponse(
    bool EmailAtivo,
    string? EmailDestinatario,
    bool EmailVencimento,
    int EmailDiasAntecedencia,
    bool EmailLimiteCategoria,
    bool PushAtivo,
    bool PushVencimento,
    int PushDiasAntecedencia,
    bool PushLimiteCategoria);

public sealed record SalvarConfiguracaoNotificacaoRequest(
    bool EmailAtivo,
    [StringLength(320)] string? EmailDestinatario,
    bool EmailVencimento,
    [Range(0, 60)] int EmailDiasAntecedencia,
    bool EmailLimiteCategoria,
    bool PushAtivo,
    bool PushVencimento,
    [Range(0, 60)] int PushDiasAntecedencia,
    bool PushLimiteCategoria);

public sealed record RegistrarPushSubscriptionRequest(
    [Required, StringLength(2048)] string Endpoint,
    [Required, StringLength(512)] string P256dh,
    [Required, StringLength(512)] string Auth);

/// <summary>Endpoint da inscrição de push do navegador atual (o mesmo enviado no registro).</summary>
public sealed record RemoverPushSubscriptionDoDispositivoRequest(
    [Required, StringLength(2048)] string Endpoint);

public sealed record PushSubscriptionResponse(
    Guid Id,
    string Endpoint,
    bool Ativo);

public sealed record VapidPublicKeyResponse(string PublicKey);
