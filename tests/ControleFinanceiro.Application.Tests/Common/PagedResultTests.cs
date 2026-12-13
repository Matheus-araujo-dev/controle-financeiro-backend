using ControleFinanceiro.Contracts.Common;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Common;

public sealed class PagedResultTests
{
    [Fact]
    public void Create_ShouldCalculateTotalPagesUsingCeiling()
    {
        var result = PagedResult<int>.Create([1, 2], page: 1, pageSize: 2, totalItems: 5);

        result.TotalPages.Should().Be(3);
        result.TotalItems.Should().Be(5);
        result.Items.Should().ContainInOrder(1, 2);
    }

    [Fact]
    public void Create_ShouldNormalizeInvalidPagingArguments()
    {
        var result = PagedResult<int>.Create([], page: 0, pageSize: 0, totalItems: -1);

        result.Page.Should().Be(1);
        result.PageSize.Should().Be(20);
        result.TotalItems.Should().Be(0);
        result.TotalPages.Should().Be(0);
    }
}

public sealed class PageRequestLimiteTests
{
    [Theory]
    [InlineData(1_000_000, PageRequest.MaxPageSize)]
    [InlineData(PageRequest.MaxPageSize + 1, PageRequest.MaxPageSize)]
    [InlineData(0, 20)]
    [InlineData(50, 50)]
    public void NormalizedPageSize_DeveLimitarAoMaximo(int pedido, int esperado)
    {
        new PageRequest { PageSize = pedido }.NormalizedPageSize.Should().Be(esperado);
    }

    [Fact]
    public void PagedResultCreate_DeveLimitarPageSizeAoMaximo()
    {
        var result = PagedResult<int>.Create([], page: 1, pageSize: 1_000_000, totalItems: 5000);

        result.PageSize.Should().Be(PageRequest.MaxPageSize);
        result.TotalPages.Should().Be((int)Math.Ceiling(5000d / PageRequest.MaxPageSize));
    }

    [Theory]
    [InlineData(0, 0, 1, 20)]
    [InlineData(-3, 5000, 1, PageRequest.MaxPageSize)]
    [InlineData(2, 30, 2, 30)]
    public void Normalizar_DeveCorrigirPaginaETamanho(int page, int pageSize, int paginaEsperada, int tamanhoEsperado)
    {
        var (pagina, tamanho) = PageRequest.Normalizar(page, pageSize);

        pagina.Should().Be(paginaEsperada);
        tamanho.Should().Be(tamanhoEsperado);
    }
}
