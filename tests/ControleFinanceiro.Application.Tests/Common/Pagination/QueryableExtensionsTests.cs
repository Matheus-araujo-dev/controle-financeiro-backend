using System.Linq.Expressions;
using ControleFinanceiro.Application.Common.Pagination;
using ControleFinanceiro.Contracts.Common;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Common.Pagination;

/// <summary>LOG-19: a paginação não reordena o que o service já ordenou e desempata por Id.</summary>
public sealed class QueryableExtensionsTests
{
    private sealed record Item(Guid Id, string Nome, bool Ativo);

    [Fact]
    public void ApplyPagination_PreservaOrdenacaoDoServiceEDesempataPorId()
    {
        var consulta = new[] { new Item(Guid.NewGuid(), "B", true), new Item(Guid.NewGuid(), "A", true) }
            .AsQueryable()
            .OrderBy(x => x.Ativo)
            .ThenBy(x => x.Nome);

        var paginada = consulta.ApplyPagination(new PageRequest { SortBy = "ativo", SortDirection = SortDirection.Desc, PageSize = 10 });

        Metodos(paginada.Expression).Should().Equal("Take", "Skip", "ThenBy", "ThenBy", "OrderBy");
        paginada.Select(x => x.Nome).Should().Equal("A", "B");
    }

    [Fact]
    public void ApplyPagination_PropriedadeQualquer_NaoViraOrdenacao()
    {
        var consulta = new[] { new Item(Guid.NewGuid(), "B", true) }.AsQueryable().OrderBy(x => x.Nome);

        var paginada = consulta.ApplyPagination(new PageRequest { SortBy = "id" });

        Metodos(paginada.Expression).Count(m => m == "OrderBy").Should().Be(1);
    }

    [Fact]
    public void ApplyPagination_DepoisDeProjecaoOrdenada_NaoOrdenaODto()
    {
        // A ordenação veio antes do Select; ordenar o DTO por Id não é traduzível pelo EF.
        var consulta = new[] { new Item(Guid.NewGuid(), "B", true) }.AsQueryable()
            .OrderBy(x => x.Nome)
            .Select(x => new Item(x.Id, x.Nome, x.Ativo));

        var paginada = consulta.ApplyPagination(new PageRequest());

        Metodos(paginada.Expression).Should().Equal("Take", "Skip", "Select", "OrderBy");
    }

    private static List<string> Metodos(Expression expressao)
    {
        var nomes = new List<string>();
        while (expressao is MethodCallExpression chamada)
        {
            nomes.Add(chamada.Method.Name);
            expressao = chamada.Arguments[0];
        }
        return nomes;
    }
}
