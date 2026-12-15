using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Agente;

/// <summary>
/// Uma chamada que devolve o "mapa" da família: contas, cartões, formas,
/// categorias lançáveis, membros e fornecedores frequentes. Evita que a LLM
/// gaste várias rodadas listando cadastros antes de agir.
/// </summary>
public sealed class CarregarContextoTool(
    IReferenciaResolver referencias,
    IAppDbContext db,
    IClock clock) : IFinanceTool
{
    internal const int MaximoCategorias = 150;
    internal const int MaximoFrequentes = 15;
    private const int JanelaFrequentesDias = 120;

    public string Name => "carregar_contexto";

    public string Description =>
        "Carrega de uma vez o cadastro essencial da família: data de hoje, contas bancárias, cartões (fechamento/vencimento), " +
        "formas de pagamento, categorias de despesa e de receita que aceitam lançamento, membros da família e fornecedores/pagadores frequentes. " +
        "Use quando precisar conhecer os nomes disponíveis antes de responder ou lançar algo.";

    public string InputSchema => """{"type":"object","properties":{}}""";

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var hoje = DataReferencia.Hoje(clock);
        var contas = await referencias.ListarAsync(TipoReferencia.ContaBancaria, cancellationToken);
        var formas = await db.FormasPagamento.AsNoTracking().Where(f => f.Ativo).OrderBy(f => f.Nome)
            .Select(f => new { id = f.Id, nome = f.Nome, ehCartao = f.EhCartao, baixaAutomatica = f.BaixarAutomaticamente })
            .ToListAsync(cancellationToken);
        var cartoes = await db.Cartoes.AsNoTracking().Where(c => c.Ativo).OrderBy(c => c.Nome)
            .Select(c => new { id = c.Id, nome = c.Nome, final = c.NumeroFinal, diaFechamento = c.DiaFechamentoFatura, diaVencimento = c.DiaVencimentoFatura })
            .ToListAsync(cancellationToken);
        var despesas = await referencias.ListarAsync(TipoReferencia.CategoriaDespesa, cancellationToken);
        var receitas = await referencias.ListarAsync(TipoReferencia.CategoriaReceita, cancellationToken);
        var membros = await db.Pessoas.AsNoTracking().Where(p => p.Ativo && p.EhPagador && p.EhRecebedor && p.Status != ControleFinanceiro.Domain.Cadastros.Pessoas.StatusPessoa.Avulsa).OrderBy(p => p.Nome)
            .Select(p => new { id = p.Id, nome = p.Nome })
            .ToListAsync(cancellationToken);

        var desde = hoje.AddDays(-JanelaFrequentesDias);
        var fornecedores = await (
            from c in db.ContasPagar.AsNoTracking()
            where c.DataEmissao >= desde && c.StatusContaId != StatusConta.CanceladaId
            group c by c.RecebedorId into g
            orderby g.Count() descending
            select new { Id = g.Key, Quantidade = g.Count() })
            .Take(MaximoFrequentes)
            .Join(db.Pessoas.AsNoTracking(), f => f.Id, p => p.Id, (f, p) => new { id = p.Id, nome = p.Nome, lancamentos = f.Quantidade })
            .ToListAsync(cancellationToken);
        var pagadores = await (
            from c in db.ContasReceber.AsNoTracking()
            where c.DataEmissao >= desde && c.StatusContaId != StatusConta.CanceladaId
            group c by c.PagadorId into g
            orderby g.Count() descending
            select new { Id = g.Key, Quantidade = g.Count() })
            .Take(MaximoFrequentes)
            .Join(db.Pessoas.AsNoTracking(), f => f.Id, p => p.Id, (f, p) => new { id = p.Id, nome = p.Nome, lancamentos = f.Quantidade })
            .ToListAsync(cancellationToken);

        return AgenteJson.Serializar(new
        {
            hoje,
            familia = context.NomeFamilia,
            papel = context.Papel.ToString(),
            contasBancarias = contas.Select(c => new { id = c.Id, nome = c.Nome, detalhe = c.Detalhe }),
            cartoes,
            formasPagamento = formas,
            categoriasDespesa = Categorias(despesas),
            categoriasReceita = Categorias(receitas),
            categoriasTruncadas = despesas.Count > MaximoCategorias || receitas.Count > MaximoCategorias ? true : (bool?)null,
            membros,
            fornecedoresFrequentes = fornecedores.OrderByDescending(f => f.lancamentos),
            pagadoresFrequentes = pagadores.OrderByDescending(f => f.lancamentos),
            observacao = "Nas ferramentas de lançamento informe os NOMES; IDs são opcionais."
        });
    }

    private static IEnumerable<object> Categorias(IReadOnlyList<ItemReferencia> itens) =>
        itens.Take(MaximoCategorias).Select(c => new { id = c.Id, nome = c.Nome, detalhe = c.Detalhe });
}
