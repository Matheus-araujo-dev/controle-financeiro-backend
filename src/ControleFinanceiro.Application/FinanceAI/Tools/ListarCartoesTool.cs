using ControleFinanceiro.Application.Cadastros.Cartoes;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Cadastros.Cartoes;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>Mesma listagem da tela Cartões e da aba Cartões dos relatórios (GET /cartoes): <see cref="CartaoAppService.ListarAsync"/>.</summary>
public sealed class ListarCartoesTool(CartaoAppService cartoes, IClock clock) : IFinanceTool
{
    public string Name => "listar_cartoes";
    public string Description => "Detalhes dos cartões de crédito como na tela Cartões: bandeira, final, fechamento/vencimento, limite efetivo, comprometido e disponível.";
    public string InputSchema => """{"type":"object","properties":{"apenasAtivos":{"type":"boolean","description":"Se true (padrão), retorna apenas cartões ativos."}},"required":[]}""";

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        var apenasAtivos = args.Booleano("apenasAtivos") ?? true;
        var lista = await cartoes.ListarAsync(new CartaoListQueryRequest { Ativo = apenasAtivos ? true : null, Page = 1, PageSize = 1000 }, cancellationToken);

        return AgenteJson.Serializar(new
        {
            total = lista.Items.Count,
            cartoes = lista.Items.OrderBy(c => c.Nome).Select(c => new
            {
                id = c.Id,
                nome = c.Nome,
                bandeira = c.Bandeira,
                numeroFinal = c.NumeroFinal,
                diaFechamento = c.DiaFechamentoFatura,
                diaVencimento = c.DiaVencimentoFatura,
                limiteCredito = c.LimiteCredito,
                limiteEfetivo = c.LimiteEfetivo,
                limiteComprometido = c.LimiteComprometido,
                limiteDisponivel = c.LimiteDisponivel,
                ativo = c.Ativo
            })
        });
    }
}
