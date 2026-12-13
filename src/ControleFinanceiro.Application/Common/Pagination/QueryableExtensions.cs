using ControleFinanceiro.Contracts.Common;
using System.Linq.Expressions;
using System.Reflection;

namespace ControleFinanceiro.Application.Common.Pagination;

public static class QueryableExtensions
{
    private static readonly HashSet<string> MetodosDeOrdenacao =
        ["OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending"];

    /// <summary>
    /// Só pagina (Skip/Take). A ordenação é responsabilidade de quem monta a consulta, com a lista de
    /// campos permitidos de cada tela: <see cref="PageRequest.SortBy"/> não é mais aplicado por reflexão,
    /// o que descartava o desempate e o tratamento de nulos montados pelo service e aceitava qualquer
    /// propriedade pública (LOG-19). Quando o tipo tem <c>Id</c>, ele é o último critério, para que
    /// itens empatados não se repitam nem sumam entre páginas.
    /// </summary>
    public static IQueryable<T> ApplyPagination<T>(this IQueryable<T> query, PageRequest request)
    {
        query = DesempatarPorId(query);
        var skip = (request.NormalizedPage - 1) * request.NormalizedPageSize;
        return query.Skip(skip).Take(request.NormalizedPageSize);
    }

    private static IQueryable<T> DesempatarPorId<T>(IQueryable<T> query)
    {
        var id = typeof(T).GetProperty("Id", BindingFlags.Public | BindingFlags.Instance);
        if (id is null)
            return query;

        var parametro = Expression.Parameter(typeof(T), "x");
        var seletor = Expression.Lambda(Expression.Property(parametro, id), parametro);
        var ordenada = query.Expression is MethodCallExpression chamada && MetodosDeOrdenacao.Contains(chamada.Method.Name);
        if (ordenada && OrdenaPor(((MethodCallExpression)query.Expression).Arguments[1], id))
            return query;

        var expressao = Expression.Call(
            typeof(Queryable), ordenada ? "ThenBy" : "OrderBy", [typeof(T), id.PropertyType],
            query.Expression, Expression.Quote(seletor));
        return query.Provider.CreateQuery<T>(expressao);
    }

    private static bool OrdenaPor(Expression chave, PropertyInfo propriedade) =>
        chave is UnaryExpression { Operand: LambdaExpression { Body: MemberExpression membro } } && membro.Member.Name == propriedade.Name;
}
