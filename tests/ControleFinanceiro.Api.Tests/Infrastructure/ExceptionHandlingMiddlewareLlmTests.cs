using ControleFinanceiro.Api.Middleware;
using ControleFinanceiro.Application.Common.Exceptions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControleFinanceiro.Api.Tests.Infrastructure;

/// <summary>
/// Testa o mapeamento de <see cref="LlmUnavailableException"/> no middleware
/// sem subir a aplicação: o provedor de LLM fora do ar deve virar 503 com
/// código LLM_UNAVAILABLE, e não 500 UNEXPECTED_ERROR.
/// </summary>
public sealed class ExceptionHandlingMiddlewareLlmTests
{
    [Fact]
    public async Task InvokeAsync_LlmUnavailableException_Retorna503ComCodigoLlmUnavailable()
    {
        RequestDelegate next = _ => throw new LlmUnavailableException(402, "insufficient balance (1008)");
        var middleware = new ExceptionHandlingMiddleware(next, NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        context.Response.Body.Seek(0, SeekOrigin.Begin);
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync();
        body.Should().Contain("LLM_UNAVAILABLE");
        body.Should().Contain("O serviço de IA está indisponível no momento.");
        body.Should().NotContain("insufficient balance");
        body.Should().NotContain("UNEXPECTED_ERROR");
    }

    [Fact]
    public async Task InvokeAsync_OutraExcecao_ContinuaRetornando500UnexpectedError()
    {
        RequestDelegate next = _ => throw new InvalidOperationException("boom");
        var middleware = new ExceptionHandlingMiddleware(next, NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        context.Response.Body.Seek(0, SeekOrigin.Begin);
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync();
        body.Should().Contain("UNEXPECTED_ERROR");
    }
}
