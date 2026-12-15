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

/// <summary>Preferência de um tipo de alerta (ativo, canais e antecedências).</summary>
public sealed record PreferenciaTipoAlertaResponse(
    string Tipo,
    string Nome,
    string Descricao,
    bool UsaAntecedencia,
    bool Ativo,
    bool Push,
    bool Email,
    bool Tela,
    IReadOnlyList<int> AntecedenciasDias);

/// <summary>Configuração de alertas do usuário: horários globais de envio, fuso e preferências por tipo.</summary>
public sealed record PreferenciasAlertaResponse(
    string? EmailDestinatario,
    IReadOnlyList<string> HorariosEnvio,
    string FusoHorario,
    bool Personalizado,
    IReadOnlyList<PreferenciaTipoAlertaResponse> Tipos);

public sealed record SalvarPreferenciaTipoAlertaRequest(
    [Required, StringLength(50)] string Tipo,
    bool Ativo,
    bool Push,
    bool Email,
    bool Tela,
    IReadOnlyList<int>? AntecedenciasDias);

public sealed record SalvarPreferenciasAlertaRequest(
    [StringLength(200)] string? EmailDestinatario,
    [Required] IReadOnlyList<string> HorariosEnvio,
    [StringLength(64)] string? FusoHorario,
    [Required] IReadOnlyList<SalvarPreferenciaTipoAlertaRequest> Tipos);

/// <summary>Alerta vigente para a tela inicial.</summary>
public sealed record AlertaAtivoResponse(
    string Tipo,
    string Chave,
    string Titulo,
    string Mensagem,
    DateOnly? Data,
    decimal? Valor,
    string Severidade,
    string? Link);

public sealed record DispensarAlertaRequest(
    [Required, StringLength(50)] string Tipo,
    [Required, StringLength(150)] string Chave);

public sealed record RecorrenciaAvisoResponse(
    Guid Id,
    string Descricao,
    string TipoLancamento,
    bool Ativa,
    bool Avisar);

public sealed record DefinirAvisoRecorrenciaRequest(bool Avisar);
