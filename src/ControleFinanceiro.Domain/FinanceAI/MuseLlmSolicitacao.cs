using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.FinanceAI;

public enum StatusMuseSolicitacao
{
    Pendente = 1,
    Respondida = 2,
    Expirada = 3
}

/// <summary>
/// Pedido de completion enfileirado para o worker Muse (provedor "Muse").
/// O Muse não expõe API pública, então o backend grava a requisição
/// serializada e aguarda a resposta por polling; o worker busca as
/// pendentes em GET /api/v1/agente/muse/pendentes e responde em
/// POST /api/v1/agente/muse/responder.
/// </summary>
public sealed class MuseLlmSolicitacao : TenantEntity
{
    private MuseLlmSolicitacao() { }

    /// <summary>LlmRequest serializado (system prompt, mensagens, tools, tier).</summary>
    public string RequestJson { get; private set; } = string.Empty;

    /// <summary>LlmCompletion serializado, gravado pelo worker ao responder.</summary>
    public string? ResponseJson { get; private set; }

    public StatusMuseSolicitacao Status { get; private set; } = StatusMuseSolicitacao.Pendente;

    public DateTime CriadaEm { get; private set; }

    public DateTime? RespondidaEm { get; private set; }

    public DateTime ExpiraEm { get; private set; }

    public static MuseLlmSolicitacao Criar(Guid familiaId, string requestJson, DateTime criadaEm, DateTime expiraEm)
    {
        var solicitacao = new MuseLlmSolicitacao();
        solicitacao.AtribuirFamilia(familiaId);
        solicitacao.RequestJson = requestJson;
        solicitacao.CriadaEm = criadaEm;
        solicitacao.ExpiraEm = expiraEm;
        return solicitacao;
    }

    public bool EstaExpirada(DateTime utcNow) =>
        Status == StatusMuseSolicitacao.Pendente && utcNow >= ExpiraEm;

    public void MarcarRespondida(string responseJson, DateTime respondidaEm)
    {
        if (Status != StatusMuseSolicitacao.Pendente)
            throw new InvalidOperationException("A solicitação já foi respondida ou expirou.");

        ResponseJson = responseJson;
        RespondidaEm = respondidaEm;
        Status = StatusMuseSolicitacao.Respondida;
    }

    public void MarcarExpirada()
    {
        if (Status == StatusMuseSolicitacao.Pendente)
            Status = StatusMuseSolicitacao.Expirada;
    }
}
