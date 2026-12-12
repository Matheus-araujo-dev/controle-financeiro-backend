namespace ControleFinanceiro.Contracts.Agente;

public sealed record WhatsappPerfilResponse(
    string? Telefone,
    bool Ativo,
    DateTimeOffset? VerificadoEm,
    // true enquanto o código enviado ao número ainda não voltou pelo WhatsApp.
    bool VerificacaoPendente = false);

public sealed record WhatsappRegistrarRequest(string Telefone);
