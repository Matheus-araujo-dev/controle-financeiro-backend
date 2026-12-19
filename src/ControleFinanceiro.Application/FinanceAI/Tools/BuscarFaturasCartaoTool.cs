using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.Financeiro.Faturas;
using ControleFinanceiro.Contracts.Financeiro.Faturas;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class BuscarFaturasCartaoTool(IAppDbContext db, IClock clock, FaturaCartaoAppService faturasApp) : IFinanceTool
{
    private const int LimiteLancamentos = 50;

    public string Name => "buscar_faturas_cartao";
    public string Description => "Lista faturas de cartão de crédito com detalhes (cartão, competência, vencimento, valor, status). Use para 'minhas faturas', 'fatura do cartão X', 'quanto devo no cartão'. Pode filtrar por mês/ano e cartão. Com incluirLancamentos, cada compra traz id, gerouReembolso e reembolsoContaReceberIds (como a coluna 'Gerou reembolso' da tela de itens da fatura) e ehRecorrente. Cada fatura traz codigoPagamento (linha digitável/código de barras ou Pix copia e cola), tipoCodigoPagamento e contaPagarFaturaId (conta a pagar consolidada gerada no fechamento, quando o cartão tem recebedor e forma de pagamento padrão da fatura; null se não houver). Os lançamentos aceitam os mesmos filtros da tela de itens da fatura: descricao, recebedorIds, pagadorIds, dataInicial/dataFinal (data da compra), valorMinimo/valorMaximo, gerouReembolso, parcelado e recorrente.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "mes":  { "type": "integer", "description": "Mês (1-12) da competência; padrão: mês atual" },
            "ano":  { "type": "integer", "description": "Ano (ex: 2026); padrão: ano atual" },
            "cartaoId": { "type": "string", "description": "ID do cartão para filtrar (opcional)" },
            "incluirLancamentos": { "type": "boolean", "description": "Se true, inclui os lançamentos da fatura (padrão false), com gerouReembolso/reembolsoContaReceberIds/ehRecorrente por compra" },
            "descricao": { "type": "string", "description": "Filtro dos lançamentos: contém na descrição (sem diferenciar maiúsculas/acentos)" },
            "recebedorIds": { "type": "array", "items": { "type": "string" }, "description": "Filtro dos lançamentos: IDs dos recebedores" },
            "pagadorIds": { "type": "array", "items": { "type": "string" }, "description": "Filtro dos lançamentos: IDs dos pagadores (responsáveis)" },
            "dataInicial": { "type": "string", "description": "Filtro dos lançamentos: data da compra a partir de (yyyy-MM-dd)" },
            "dataFinal": { "type": "string", "description": "Filtro dos lançamentos: data da compra até (yyyy-MM-dd)" },
            "valorMinimo": { "type": "number", "description": "Filtro dos lançamentos: valor líquido mínimo" },
            "valorMaximo": { "type": "number", "description": "Filtro dos lançamentos: valor líquido máximo" },
            "gerouReembolso": { "type": "boolean", "description": "Filtro dos lançamentos: true só os que geraram reembolso; false só os que não geraram" },
            "parcelado": { "type": "boolean", "description": "Filtro dos lançamentos: true só parcelas de compras parceladas; false só à vista" },
            "recorrente": { "type": "boolean", "description": "Filtro dos lançamentos: true só compras recorrentes; false só não recorrentes" }
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        var (mes, ano) = args.MesAno(DataReferencia.Hoje(clock));
        var incluirLancamentos = args.Booleano("incluirLancamentos") ?? false;

        Guid? cartaoId = args.Id("cartaoId");
        var filtroItens = new FaturaItensQueryRequest
        {
            Page = 1,
            Descricao = args.Texto("descricao"),
            RecebedorIds = ListaIds(args, "recebedorIds"),
            PagadorIds = ListaIds(args, "pagadorIds"),
            DataInicial = args.Data("dataInicial"),
            DataFinal = args.Data("dataFinal"),
            ValorMinimo = args.Decimal("valorMinimo"),
            ValorMaximo = args.Decimal("valorMaximo"),
            GerouReembolso = args.Booleano("gerouReembolso"),
            Parcelado = args.Booleano("parcelado"),
            EhRecorrente = args.Booleano("recorrente")
        };

        var competencia = $"{ano}-{mes:D2}";

        var query =
            from f in db.FaturasCartao.AsNoTracking()
            join c in db.Cartoes.AsNoTracking() on f.CartaoId equals c.Id
            where f.Competencia == competencia
            select new { f, CartaoNome = c.Nome };

        if (cartaoId.HasValue)
            query = query.Where(x => x.f.CartaoId == cartaoId.Value);

        var brutas = await query
            .OrderBy(x => x.f.DataVencimento)
            .Select(x => new
            {
                id = x.f.Id,
                cartao = x.CartaoNome,
                competencia = x.f.Competencia,
                fechamento = x.f.DataFechamento.ToString("dd/MM/yyyy"),
                vencimento = x.f.DataVencimento.ToString("dd/MM/yyyy"),
                valor = x.f.ValorTotal,
                status = x.f.Status == StatusFaturaCartao.Aberta ? "Aberta"
                       : x.f.Status == StatusFaturaCartao.Paga ? "Paga"
                       : "Fechada",
                dataPagamento = x.f.DataPagamento.HasValue
                    ? x.f.DataPagamento.Value.ToString("dd/MM/yyyy")
                    : null,
                codigoPagamento = x.f.CodigoPagamento,
                x.f.TipoCodigoPagamento
            })
            .ToListAsync(cancellationToken);

        // Mesma regra do detalhe da fatura na tela para achar a conta a pagar da fatura.
        var contasDaFatura = await faturasApp.CarregarContasDaFaturaAsync(brutas.Select(x => x.id).ToArray(), cancellationToken);
        var faturas = brutas.Select(x => new
            {
                x.id, x.cartao, x.competencia, x.fechamento, x.vencimento, x.valor, x.status, x.dataPagamento,
                x.codigoPagamento,
                tipoCodigoPagamento = FaturaCartaoAppService.TipoCodigoContrato(x.TipoCodigoPagamento),
                tipoCodigoPagamentoDescricao = FaturaCartaoAppService.TipoCodigoDescricao(x.TipoCodigoPagamento),
                contaPagarFaturaId = contasDaFatura.TryGetValue(x.id, out var contaId) ? contaId : null
            })
            .ToList();

        object? lancamentos = null;
        if (incluirLancamentos && faturas.Count > 0)
        {
            // Mesma fonte da tela de itens da fatura (inclui compras ainda não vinculadas,
            // o par compra + estorno das canceladas e a coluna "Gerou reembolso").
            var lista = new List<object>();
            foreach (var fatura in faturas)
            {
                var restante = LimiteLancamentos - lista.Count;
                if (restante <= 0) break;
                var itens = await faturasApp.ListarItensPaginadoAsync(
                    fatura.id, filtroItens with { PageSize = restante }, cancellationToken);
                if (itens is null) continue;
                lista.AddRange(itens.Items.Select(i => new
                {
                    id = i.ContaPagarId,
                    faturaId = fatura.id,
                    descricao = i.Descricao,
                    valor = i.ValorLiquido,
                    dataCompra = i.DataCompra.ToString("dd/MM/yyyy"),
                    parcela = i.QuantidadeParcelas > 1 ? $"{i.NumeroParcela}/{i.QuantidadeParcelas}" : null,
                    recebedor = i.RecebedorNome,
                    pagador = i.PagadorNome,
                    estorno = i.EhEstorno ? true : (bool?)null,
                    gerouReembolso = i.GerouReembolso,
                    reembolsoContaReceberIds = i.ReembolsoContaReceberIds ?? [],
                    ehRecorrente = i.EhRecorrente
                }));
            }
            lancamentos = lista;
        }

        return JsonSerializer.Serialize(new
        {
            competencia,
            totalFaturas = faturas.Count,
            valorTotal = faturas.Sum(f => f.valor),
            faturas,
            lancamentos
        });
    }

    private static IReadOnlyCollection<Guid>? ListaIds(ArgumentosFerramenta args, string campo)
    {
        var lista = args.Lista(campo);
        if (lista is null) return null;
        var ids = lista
            .Select(n => Guid.TryParse(n?.ToString(), out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .ToArray();
        return ids.Length > 0 ? ids : null;
    }
}
