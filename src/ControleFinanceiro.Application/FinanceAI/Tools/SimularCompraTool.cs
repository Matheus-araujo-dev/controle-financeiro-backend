using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Simulador de compra (tela Simulador): compara à vista × parcelado com juros. A tela
/// calcula no cliente e não grava nada; aqui a mesma conta (parcela pela tabela Price)
/// roda sem gravar, para o agente responder igual.
/// </summary>
public sealed class SimularCompraTool(IClock clock) : IFinanceTool
{
    public string Name => "simular_compra";
    public string Description => "Simula uma compra à vista × parcelado com juros, como a tela do Simulador: valor da parcela, total parcelado, custo dos juros e economia à vista. Não grava nada. Opcional: rendaMensal para o comprometimento da renda.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "valor": { "type": "number", "description": "Valor da compra à vista em reais" },
            "parcelas": { "type": "integer", "description": "Número de parcelas (1-60)" },
            "jurosMensalPercent": { "type": "number", "description": "Juros ao mês em % (padrão 0 = sem juros)" },
            "rendaMensal": { "type": "number", "description": "Renda mensal opcional, para o comprometimento da parcela" }
          },
          "required": ["valor", "parcelas"]
        }
        """;

    public Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        var valor = args.Decimal("valor") ?? throw ValidationExceptionFactory.Create("valor", "valor é obrigatório.");
        var parcelas = args.Inteiro("parcelas", 1, 60) ?? throw ValidationExceptionFactory.Create("parcelas", "parcelas é obrigatório.");
        var jurosPercent = args.Decimal("jurosMensalPercent", 0) ?? 0m;
        var renda = args.Decimal("rendaMensal", 0);
        if (valor <= 0)
            throw ValidationExceptionFactory.Create("valor", "valor deve ser positivo.");

        var taxa = (double)jurosPercent / 100d;
        var parcela = taxa == 0
            ? valor / parcelas
            : (decimal)((double)valor * taxa / (1 - Math.Pow(1 + taxa, -parcelas)));
        parcela = decimal.Round(parcela, 2, MidpointRounding.AwayFromZero);
        var totalParcelado = parcela * parcelas;
        var custoJuros = totalParcelado - valor;

        return Task.FromResult(AgenteJson.Serializar(new
        {
            valorAVista = valor,
            parcelas,
            jurosMensalPercent = jurosPercent,
            valorParcela = parcela,
            totalParcelado,
            custoJuros,
            economiaAVista = custoJuros,
            comprometimentoRendaPercent = renda is > 0
                ? decimal.Round(parcela / renda.Value * 100, 1, MidpointRounding.AwayFromZero)
                : (decimal?)null,
            recomendado = custoJuros <= 0 ? "parcelado_sem_juros" : "a_vista",
            observacao = custoJuros <= 0
                ? "Sem juros, parcelar não custa mais que à vista."
                : $"Parcelar custa {custoJuros:0.00} a mais em juros; à vista economiza esse valor."
        }));
    }
}
