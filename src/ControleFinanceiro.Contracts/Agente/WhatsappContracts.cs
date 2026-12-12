using System.ComponentModel.DataAnnotations;

namespace ControleFinanceiro.Contracts.Agente;

public sealed record WhatsappMensagemInboundRequest(
    [StringLength(30)] string Telefone,
    [StringLength(20)] string Tipo,
    [StringLength(10_000)] string? Texto,
    // Anexo de até 10 MB em base64 (SEG-24; mesmo teto de LimitesAnexoAgente).
    [StringLength(14_000_000)] string? MidiaBase64,
    [StringLength(100)] string? MimeType,
    [StringLength(200)] string MessageId,
    DateTimeOffset Timestamp);

public sealed record WhatsappRespostaDto(
    string Tipo,
    string Conteudo,
    IReadOnlyList<string>? Opcoes = null,
    string? MidiaBase64 = null,
    string? MimeType = null,
    string? NomeArquivo = null);

public sealed record WhatsappMensagemInboundResponse(IReadOnlyList<WhatsappRespostaDto> Respostas);
