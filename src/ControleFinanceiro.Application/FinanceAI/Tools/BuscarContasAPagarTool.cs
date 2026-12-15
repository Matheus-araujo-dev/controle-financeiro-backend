using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class BuscarContasAPagarTool(IAppDbContext db, IClock clock, CodigoPagamentoContaHelper codigosPagamento) : IFinanceTool
{
    public string Name => "buscar_contas_a_pagar";
    public string Description => "Lista contas a pagar individuais com detalhes (descrição, valor, vencimento, status, recebedor, responsável, forma, categoria, código de pagamento Pix/boleto — o da conta ou a chave Pix padrão do recebedor). Use para 'detalhe o que tenho a pagar', 'quais contas vencem essa semana', 'liste minhas contas a pagar'. Filtros ricos como na tela (busca, pessoa, responsável, forma, categoria, cartão, documento, datas de vencimento/emissão, faixa de valor, recorrente, status) e paginação (pagina/limite até 1000) para enumerar o período inteiro.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "mes":  { "type": "integer", "description": "Mês (1-12); padrão: mês atual" },
            "ano":  { "type": "integer", "description": "Ano (ex: 2026); padrão: ano atual" },
            "status": { "type": "string", "description": "Filtrar por status: pendente, vencida, parcial, liquidada, em_fatura, futuro, cancelada (opcional)" },
            "pessoaId": { "type": "string", "description": "ID do recebedor para filtrar (opcional; nome também é aceito)" },
            "cartaoNome": { "type": "string", "description": "Filtro parcial pelo nome do cartão" },
        """ + LeituraLancamentosAgente.SchemaFiltros + """
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var hoje = DataReferencia.Hoje(clock);
        var args = ArgumentosFerramenta.De(inputJson, hoje);
        var f = LeituraLancamentosAgente.Ler(args, inputJson, hoje, ehPagar: true);

        var query =
            from cp in db.ContasPagar.AsNoTracking()
            join recebedor in db.Pessoas.AsNoTracking() on cp.RecebedorId equals recebedor.Id
            join sc in db.StatusContas.AsNoTracking() on cp.StatusContaId equals sc.Id
            join forma in db.FormasPagamento.AsNoTracking() on cp.FormaPagamentoId equals forma.Id
            where cp.DataVencimento >= f.VencimentoDe && cp.DataVencimento <= f.VencimentoAte
               && (f.IncluirCanceladas || cp.StatusContaId != StatusConta.CanceladaId)
            select new
            {
                cp,
                RecebedorNome = recebedor.Nome,
                StatusNome = sc.Nome,
                FormaNome = forma.Nome,
                PagadorNome = db.Pessoas.Where(p => p.Id == cp.PagadorId).Select(p => p.Nome).FirstOrDefault(),
                CartaoNome = db.Cartoes.Where(c => c.Id == cp.CartaoId).Select(c => c.Nome).FirstOrDefault()
            };

        if (f.StatusIds.Count > 0)
            query = query.Where(x => f.StatusIds.Contains(x.cp.StatusContaId));
        if (f.PessoaId.HasValue)
            query = query.Where(x => x.cp.RecebedorId == f.PessoaId.Value);
        if (f.PessoaNome is not null)
            query = query.Where(x => x.RecebedorNome.Contains(f.PessoaNome));
        if (f.ResponsavelNome is not null)
            query = query.Where(x => x.PagadorNome != null && x.PagadorNome.Contains(f.ResponsavelNome));
        if (f.FormaPagamentoNome is not null)
            query = query.Where(x => x.FormaNome.Contains(f.FormaPagamentoNome));
        if (f.CartaoNome is not null)
            query = query.Where(x => x.CartaoNome != null && x.CartaoNome.Contains(f.CartaoNome));
        if (f.Descricao is not null)
            query = query.Where(x => x.cp.Descricao.Contains(f.Descricao));
        if (f.NumeroDocumento is not null)
            query = query.Where(x => x.cp.NumeroDocumento != null && x.cp.NumeroDocumento.Contains(f.NumeroDocumento));
        if (f.Busca is not null)
            query = query.Where(x => x.cp.Descricao.Contains(f.Busca)
                || x.RecebedorNome.Contains(f.Busca)
                || (x.cp.NumeroDocumento != null && x.cp.NumeroDocumento.Contains(f.Busca)));
        if (f.EmissaoDe.HasValue)
            query = query.Where(x => x.cp.DataEmissao >= f.EmissaoDe.Value);
        if (f.EmissaoAte.HasValue)
            query = query.Where(x => x.cp.DataEmissao <= f.EmissaoAte.Value);
        if (f.ValorMinimo.HasValue)
            query = query.Where(x => x.cp.ValorLiquido >= f.ValorMinimo.Value);
        if (f.ValorMaximo.HasValue)
            query = query.Where(x => x.cp.ValorLiquido <= f.ValorMaximo.Value);
        if (f.Recorrente.HasValue)
            query = query.Where(x => x.cp.EhRecorrente == f.Recorrente.Value);
        if (f.CategoriaNome is not null)
            query = query.Where(x => db.RateiosContaGerencial.Any(r => r.ContaPagarId == x.cp.Id
                && db.ContasGerenciais.Any(c => c.Id == r.ContaGerencialId && c.Descricao.Contains(f.CategoriaNome))));

        var total = await query.CountAsync(cancellationToken);
        var totalValor = total == 0 ? 0m : await query.SumAsync(x => x.cp.ValorLiquido, cancellationToken);
        var contas = await query
            .OrderBy(x => x.cp.DataVencimento)
            .ThenBy(x => x.cp.Descricao)
            .Skip((f.Pagina - 1) * f.Limite)
            .Take(f.Limite)
            .Select(x => new
            {
                id = x.cp.Id,
                descricao = x.cp.Descricao,
                valor = x.cp.ValorLiquido,
                vencimento = x.cp.DataVencimento.ToString("dd/MM/yyyy"),
                emissao = x.cp.DataEmissao.ToString("dd/MM/yyyy"),
                status = x.StatusNome,
                recebedor = x.RecebedorNome,
                pagador = x.PagadorNome,
                formaPagamento = x.FormaNome,
                cartao = x.CartaoNome,
                numeroDocumento = x.cp.NumeroDocumento,
                parcela = x.cp.QuantidadeParcelas > 1
                    ? $"{x.cp.NumeroParcela}/{x.cp.QuantidadeParcelas}"
                    : null,
                ehRecorrente = x.cp.EhRecorrente
            })
            .ToListAsync(cancellationToken);
        var codigos = await codigosPagamento.CarregarAsync(contas.Select(x => x.id).ToArray(), cancellationToken);
        var contasComCodigo = contas.Select(x => new
        {
            x.id, x.descricao, x.valor, x.vencimento, x.emissao, x.status, x.recebedor, x.pagador,
            x.formaPagamento, x.cartao, x.numeroDocumento, x.parcela, x.ehRecorrente,
            codigoPagamento = CodigoPagamentoOperacao.Descrever(codigos.GetValueOrDefault(x.id))
        }).ToList();

        return JsonSerializer.Serialize(new
        {
            periodo = f.PeriodoDescricao,
            totalRegistros = total,
            exibindo = contas.Count,
            pagina = f.Pagina,
            limite = f.Limite,
            totalPaginas = f.TotalPaginas(total),
            temProximaPagina = f.Pagina < f.TotalPaginas(total),
            totalValor,
            contas = contasComCodigo
        });
    }
}
