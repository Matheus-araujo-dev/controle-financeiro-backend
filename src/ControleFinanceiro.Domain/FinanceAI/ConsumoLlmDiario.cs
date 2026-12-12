using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.FinanceAI;

/// <summary>
/// Tokens de LLM consumidos pelo agente por família e dia (data de negócio).
/// Base do orçamento diário: acima do teto configurado o agente para de chamar
/// o provedor até o dia seguinte. Uma linha por família e dia.
/// </summary>
public sealed class ConsumoLlmDiario : TenantEntity
{
    private ConsumoLlmDiario() { }

    public DateOnly Data { get; private set; }

    public long TokensEntrada { get; private set; }

    public long TokensSaida { get; private set; }

    public int Chamadas { get; private set; }

    public long TotalTokens => TokensEntrada + TokensSaida;

    public static ConsumoLlmDiario Criar(Guid familiaId, DateOnly data, int tokensEntrada, int tokensSaida)
    {
        var consumo = new ConsumoLlmDiario
        {
            Id = Guid.NewGuid(),
            Data = data,
            TokensEntrada = Math.Max(0, tokensEntrada),
            TokensSaida = Math.Max(0, tokensSaida),
            Chamadas = 1
        };
        consumo.AtribuirFamilia(familiaId);
        return consumo;
    }
}
