using ControleFinanceiro.Contracts.Common;
using System.Linq.Expressions;
using System.Reflection;

namespace ControleFinanceiro.Application.Common.Pagination;

public static class QueryableExtensions
{
    public static IQueryable<T> ApplyPagination<T>(this IQueryable<T> query, PageRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.SortBy))
        {
            var propertyInfo = typeof(T).GetProperty(request.SortBy, BindingFlags.IgnoreCase | BindingFlags.Public | BindingFlags.Instance);
            if (propertyInfo != null)
            {
                var parameter = Expression.Parameter(typeof(T), "x");
                var property = Expression.Property(parameter, propertyInfo);
                var method = request.SortDirection == SortDirection.Desc ? "OrderByDescending" : "OrderBy";
                var types = new[] { typeof(T), propertyInfo.PropertyType };
                var lambda = Expression.Lambda(property, parameter);

                var resultExpression = Expression.Call(
                    typeof(Queryable), method, types,
                    query.Expression, Expression.Quote(lambda));

                query = query.Provider.CreateQuery<T>(resultExpression);

                // Desempate estável (PRD-06): com valores iguais na coluna ordenada, o Id fixa a ordem entre páginas.
                var idInfo = typeof(T).GetProperty("Id", BindingFlags.Public | BindingFlags.Instance);
                if (idInfo is not null && !string.Equals(propertyInfo.Name, "Id", StringComparison.Ordinal))
                {
                    var idLambda = Expression.Lambda(Expression.Property(parameter, idInfo), parameter);
                    query = query.Provider.CreateQuery<T>(Expression.Call(
                        typeof(Queryable), "ThenBy", [typeof(T), idInfo.PropertyType],
                        query.Expression, Expression.Quote(idLambda)));
                }
            }
        }

        var skip = (request.NormalizedPage - 1) * request.NormalizedPageSize;
        return query.Skip(skip).Take(request.NormalizedPageSize);
    }

    /// <summary>
    /// Acrescenta um critério de desempate a uma consulta já ordenada (PRD-06). Sem ordenação prévia, ordena por ele.
    /// </summary>
    public static IQueryable<T> DesempatarPor<T, TKey>(this IQueryable<T> query, Expression<Func<T, TKey>> chave) =>
        query is IOrderedQueryable<T> ordenada && query.Expression.Type.IsGenericType &&
        query.Expression.Type.GetGenericTypeDefinition() == typeof(IOrderedQueryable<>)
            ? ordenada.ThenBy(chave)
            : query.OrderBy(chave);
}
