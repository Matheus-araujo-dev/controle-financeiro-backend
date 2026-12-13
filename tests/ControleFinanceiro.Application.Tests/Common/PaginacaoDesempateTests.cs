using ControleFinanceiro.Application.Common.Pagination;
using ControleFinanceiro.Contracts.Common;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Common;

public sealed class PaginacaoDesempateTests
{
    private sealed record Linha(int Id, string Nome);

    private static readonly Linha[] Linhas = [new(3, "a"), new(1, "a"), new(2, "a"), new(4, "b")];

    [Fact]
    public void ApplyPagination_ComOrdenacaoDoService_DeveDesempatarPorId()
    {
        // PRD-06: mesmo valor na coluna ordenada não pode repetir/pular itens entre páginas.
        var pagina1 = Linhas.AsQueryable().OrderBy(x => x.Nome).ApplyPagination(new PageRequest { PageSize = 2, Page = 1 }).ToList();
        var pagina2 = Linhas.AsQueryable().OrderBy(x => x.Nome).ApplyPagination(new PageRequest { PageSize = 2, Page = 2 }).ToList();

        pagina1.Select(x => x.Id).Should().Equal(1, 2);
        pagina2.Select(x => x.Id).Should().Equal(3, 4);
    }

    [Fact]
    public void DesempatarPor_DeveAcrescentarCriterioAOrdenacaoExistente()
    {
        var ordenados = Linhas.AsQueryable().OrderBy(x => x.Nome).DesempatarPor(x => x.Id).ToList();

        ordenados.Select(x => x.Id).Should().Equal(1, 2, 3, 4);
    }
}
