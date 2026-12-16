using System.Text.Json;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class BuscarContasAReceberTool(IContaReceberQueryService contas, IClock clock) : IFinanceTool
{
    public string Name => "buscar_contas_a_receber";
    public string Description => "Lista contas a receber individuais com detalhes (mesma consulta, filtros, status e totais da tela Contas a Receber) (descrição, valor, vencimento, status, pagador, responsável, forma, categoria). Use para 'detalhe o que tenho a receber', 'quais recebimentos tenho esse mês', 'liste minhas contas a receber'. Filtros ricos como na tela (busca, pessoa, responsável, forma, categoria, cartão, documento, datas de vencimento/emissão, faixa de valor, recorrente, status) e paginação (pagina/limite até 1000) para enumerar o período inteiro.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "mes":  { "type": "integer", "description": "Mês (1-12) de vencimento; sem mes/ano/vencimentoDe, lista todos os vencimentos (padrão da tela)" },
            "ano":  { "type": "integer", "description": "Ano (ex: 2026); com mes" },
            "status": { "type": "string", "description": "Status: pendente, vencida, parcial, liquidada, em_fatura, futuro, cancelada. Padrão (como a tela): pendente + vencida" },
            "pessoaId": { "type": "string", "description": "ID do pagador para filtrar (opcional; nome também é aceito)" },
        """ + LeituraLancamentosAgente.SchemaFiltros + """
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var hoje = DataReferencia.Hoje(clock);
        var args = ArgumentosFerramenta.De(inputJson, hoje);
        var f = LeituraLancamentosAgente.Ler(args, inputJson, hoje, ehPagar: false);

        // Mesma consulta da tela/API (ContaReceberQueryService): filtros, status efetivo, ordenação e totais.
        var r = await contas.ListarAsync(f.ParaContasReceber(), cancellationToken);
        var itens = r.Items.Select(x => new
        {
            id = x.Id,
            descricao = x.Descricao,
            valor = x.ValorLiquido,
            valorPago = x.ValorPago,
            vencimento = x.DataVencimento.ToString("dd/MM/yyyy"),
            emissao = x.DataEmissao.ToString("dd/MM/yyyy"),
            status = x.StatusNome,
            statusCodigo = x.StatusCodigo,
            pagador = x.PagadorNome,
            recebedor = x.RecebedorNome,
            formaPagamento = x.FormaPagamentoNome,
            numeroDocumento = x.NumeroDocumento,
            parcela = x.QuantidadeParcelas > 1 ? $"{x.NumeroParcela}/{x.QuantidadeParcelas}" : null,
            saldo = x.StatusCodigo == "PARCIAL" ? x.ValorLiquido - (x.ValorPago ?? 0m) : (decimal?)null,
            contaVinculadaId = x.ContaVinculadaId,
            participantes = x.Participantes.Count > 0 ? x.Participantes : null,
            ehRecorrente = x.EhRecorrente
        }).ToList();

        return JsonSerializer.Serialize(new
        {
            periodo = f.PeriodoDescricao,
            totalRegistros = r.TotalItems,
            exibindo = itens.Count,
            pagina = r.Page,
            limite = r.PageSize,
            totalPaginas = r.TotalPages,
            temProximaPagina = r.Page < r.TotalPages,
            totalValor = r.Summary.ValorTotal,
            resumo = r.Summary,
            contas = itens
        });
    }
}
