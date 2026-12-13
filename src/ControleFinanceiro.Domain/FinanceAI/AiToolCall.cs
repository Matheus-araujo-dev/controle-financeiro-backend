using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.FinanceAI;

public sealed class AiToolCall : AuditableEntity
{
    private AiToolCall() { }

    public Guid ConversaId { get; private set; }
    public string NomeFerramenta { get; private set; } = string.Empty;
    public string InputJson { get; private set; } = string.Empty;
    public string OutputJson { get; private set; } = string.Empty;
    public string Status { get; private set; } = string.Empty;
    public int TokensEntrada { get; private set; }
    public int TokensSaida { get; private set; }

    /// <summary>Mensagem do assistente que encerrou o turno desta chamada (LOG-28). Nulo em registros antigos.</summary>
    public Guid? MensagemId { get; private set; }

    public static AiToolCall Criar(
        Guid conversaId,
        string nomeFerramenta,
        string inputJson,
        string outputJson,
        string status,
        int tokensEntrada,
        int tokensSaida,
        Guid? id = null,
        Guid? mensagemId = null)
    {
        return new AiToolCall
        {
            // Ids ordenáveis (v7) permitem reconstruir a ordem das chamadas de um
            // mesmo turno, que compartilham o mesmo CreatedAtUtc.
            Id = id ?? Guid.CreateVersion7(),
            ConversaId = conversaId,
            NomeFerramenta = nomeFerramenta,
            InputJson = inputJson,
            OutputJson = outputJson,
            Status = status,
            TokensEntrada = tokensEntrada,
            TokensSaida = tokensSaida,
            MensagemId = mensagemId
        };
    }
}
