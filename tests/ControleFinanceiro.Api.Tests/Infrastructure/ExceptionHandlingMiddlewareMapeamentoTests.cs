using System.Text.Json;
using ControleFinanceiro.Api.Middleware;
using ControleFinanceiro.Application.Privacidade;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace ControleFinanceiro.Api.Tests.Infrastructure;

/// <summary>
/// LOG-05: exceções de negócio, de acesso e de conflito de unicidade não podem virar 500.
/// </summary>
public sealed class ExceptionHandlingMiddlewareMapeamentoTests
{
    private static async Task<(int Status, JsonElement Corpo)> ExecutarAsync(RequestDelegate next)
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var middleware = new ExceptionHandlingMiddleware(next, NullLogger<ExceptionHandlingMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        context.Response.Body.Position = 0;
        var corpo = await JsonSerializer.DeserializeAsync<JsonElement>(context.Response.Body);
        return (context.Response.StatusCode, corpo);
    }

    [Fact]
    public async Task UnauthorizedAccessDaAplicacao_DeveRetornar401()
    {
        var servico = new PrivacidadeAppService(null!, new UsuarioAnonimo(), null!);

        var (status, corpo) = await ExecutarAsync(_ => servico.SolicitarEsquecimentoAsync(CancellationToken.None));

        status.Should().Be(StatusCodes.Status401Unauthorized);
        corpo.GetProperty("code").GetString().Should().Be("UNAUTHORIZED");
    }

    [Fact]
    public async Task ViolacaoDeUnicidadeNoBanco_DeveRetornar409()
    {
        var violacao = new PostgresException("duplicate key", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation);

        var (status, corpo) = await ExecutarAsync(_ => throw new DbUpdateException("falha", violacao));

        status.Should().Be(StatusCodes.Status409Conflict);
        corpo.GetProperty("code").GetString().Should().Be("CONFLICT");
    }

    [Fact]
    public async Task ForbiddenException_DeveRetornar403()
    {
        var (status, corpo) = await ExecutarAsync(_ =>
            throw new ControleFinanceiro.Application.Common.Exceptions.ForbiddenException("Apenas administradores."));

        status.Should().Be(StatusCodes.Status403Forbidden);
        corpo.GetProperty("code").GetString().Should().Be("FORBIDDEN");
    }

    [Fact]
    public async Task DbUpdateExceptionSemUnicidade_ContinuaSendo500()
    {
        var (status, _) = await ExecutarAsync(_ => throw new DbUpdateException("falha"));

        status.Should().Be(StatusCodes.Status500InternalServerError);
    }

    private sealed class UsuarioAnonimo : ICurrentUser
    {
        public bool IsAuthenticated => false;
        public string? UserId => null;
        public string? UserEmail => null;
        public Guid? WorkspaceId => null;
        public Guid? FamiliaId => null;
        public string? Papel => null;
    }
}
