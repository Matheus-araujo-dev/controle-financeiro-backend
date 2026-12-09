using System.Text.Json;
using ControleFinanceiro.Api.Middleware;
using ControleFinanceiro.Application.Common.Exceptions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControleFinanceiro.Api.Tests.Infrastructure;

/// <summary>
/// Testa o mapeamento de LlmUnavailableException para 503 LLM_UNAVAILABLE no
/// ExceptionHandlingMiddleware, sem expor o detalhe do provedor ao cliente.
/// </summary>
public sealed class ExceptionHandlingMiddlewareLlmTests
{
    private static async Task<(int StatusCode, string Body)> ExecutarAsync(Exception excecao)
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var middleware = new ExceptionHandlingMiddleware(
            _ => Task.FromException(excecao),
            NullLogger<ExceptionHandlingMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        context.Response.Body.Seek(0, SeekOrigin.Begin);
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync();
        return (context.Response.StatusCode, body);
    }

    private static (string Code, string Message) LerCodigoEMensagem(string body)
    {
        using var documento = JsonDocument.Parse(body);
        var raiz = documento.RootElement;
        return (
            raiz.GetProperty("code").GetString()!,
            raiz.GetProperty("message").GetString()!);
    }

    [Fact]
    public async Task InvokeAsync_LlmUnavailable402_DeveRetornar503SemExporDetalheDoProvedor()
    {
        var (statusCode, body) = await ExecutarAsync(
            new LlmUnavailableException(402, "insufficient balance (1008)"));

        statusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        var (code, message) = LerCodigoEMensagem(body);
        code.Should().Be("LLM_UNAVAILABLE");
        message.Should().Be("O serviço de IA está indisponível no momento. Tente novamente mais tarde.");
        body.Should().NotContain("insufficient balance");
        body.Should().NotContain("1008");
    }

    [Fact]
    public async Task InvokeAsync_LlmUnavailable500_DeveRetornar503()
    {
        var (statusCode, body) = await ExecutarAsync(
            new LlmUnavailableException(500, "Internal Server Error"));

        statusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        LerCodigoEMensagem(body).Code.Should().Be("LLM_UNAVAILABLE");
    }

    [Fact]
    public async Task InvokeAsync_OutraExcecao_DeveContinuarRetornando500Generico()
    {
        var (statusCode, body) = await ExecutarAsync(
            new InvalidOperationException("detalhe interno que não pode vazar"));

        statusCode.Should().Be(StatusCodes.Status500InternalServerError);
        var (code, message) = LerCodigoEMensagem(body);
        code.Should().Be("UNEXPECTED_ERROR");
        message.Should().Be("An unexpected error occurred.");
        body.Should().NotContain("detalhe interno");
    }
}

