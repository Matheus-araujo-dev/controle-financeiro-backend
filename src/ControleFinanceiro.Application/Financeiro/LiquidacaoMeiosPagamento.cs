using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Financeiro.Common;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro;

/// <summary>
/// Divide o valor de uma liquidação entre os meios de pagamento informados. Sem meios, a liquidação
/// continua sendo uma única movimentação na conta bancária do request.
/// </summary>
internal static class LiquidacaoMeiosPagamento
{
    private const string Campo = "MeiosPagamento";

    internal sealed record Parte(Guid ContaBancariaId, decimal Valor);

    /// <summary>Valida contas bancárias e formas de pagamento dos meios informados.</summary>
    internal static async Task ValidarReferenciasAsync(
        IAppDbContext dbContext,
        IReadOnlyCollection<MeioPagamentoLiquidacaoRequest>? meios,
        Func<Guid, CancellationToken, Task<bool>> formaPagamentoExiste,
        Func<string, string, Exception> criarErro,
        CancellationToken cancellationToken)
    {
        if (meios is null || meios.Count == 0)
        {
            return;
        }

        var contasBancarias = meios.Select(x => x.ContaBancariaId).Distinct().ToArray();
        var encontradas = await dbContext.ContasBancarias
            .CountAsync(x => contasBancarias.Contains(x.Id), cancellationToken);
        if (encontradas != contasBancarias.Length)
        {
            throw criarErro(Campo, "Conta bancária de um dos meios de pagamento não encontrada.");
        }

        foreach (var formaPagamentoId in meios.Where(x => x.FormaPagamentoId.HasValue).Select(x => x.FormaPagamentoId!.Value).Distinct())
        {
            if (!await formaPagamentoExiste(formaPagamentoId, cancellationToken))
            {
                throw criarErro(Campo, "Forma de pagamento de um dos meios de pagamento não encontrada.");
            }
        }
    }

    /// <summary>
    /// Partes a movimentar. A soma dos meios precisa fechar com <paramref name="valorMovimentacao"/>,
    /// o valor que a liquidação efetivamente movimenta.
    /// </summary>
    internal static IReadOnlyList<Parte> Dividir(
        IReadOnlyCollection<MeioPagamentoLiquidacaoRequest>? meios,
        Guid contaBancariaId,
        decimal valorMovimentacao,
        Func<string, string, Exception> criarErro)
    {
        if (meios is null || meios.Count == 0)
        {
            return [new Parte(contaBancariaId, valorMovimentacao)];
        }

        if (meios.Any(x => x.Valor <= 0))
        {
            throw criarErro(Campo, "O valor de cada meio de pagamento deve ser maior que zero.");
        }

        if (meios.Sum(x => x.Valor) != valorMovimentacao)
        {
            throw criarErro(Campo, "A soma dos meios de pagamento deve ser igual ao valor liquidado.");
        }

        return meios.Select(x => new Parte(x.ContaBancariaId, x.Valor)).ToArray();
    }
}
