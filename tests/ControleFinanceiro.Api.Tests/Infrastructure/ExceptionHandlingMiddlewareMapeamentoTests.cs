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
        var servico = new PrivacidadeAppService(null!, new UsuarioAnonimo(), null!, null!, null!, null!, null!, null!, null!);

        var (status, corpo) = await ExecutarAsync(async _ => await servico.SolicitarEsquecimentoAsync(
            new ControleFinanceiro.Contracts.Auth.ExcluirContaRequest("x@example.com"), false, CancellationToken.None));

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

    // LOG-20: timeout de HttpClient com o cliente ainda conectado não é "cliente desconectou".
    [Fact]
    public async Task TimeoutComClienteConectado_DeveRetornar504()
    {
        var (status, corpo) = await ExecutarAsync(_ => throw new TaskCanceledException("timeout"));

        status.Should().Be(StatusCodes.Status504GatewayTimeout);
        corpo.GetProperty("code").GetString().Should().Be("TIMEOUT");
    }

    [Fact]
    public async Task ClienteDesconectado_DeveRetornar499SemCorpo()
    {
        using var cts = new CancellationTokenSource();
        var context = new DefaultHttpContext { RequestAborted = cts.Token };
        context.Response.Body = new MemoryStream();
        cts.Cancel();
        var middleware = new ExceptionHandlingMiddleware(_ => throw new OperationCanceledException(cts.Token), NullLogger<ExceptionHandlingMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(499);
        context.Response.Body.Length.Should().Be(0);
    }

    // LOG-34 (a): corpo acima do limite devolve o status da exceção (413), não 500.
    [Fact]
    public async Task BadHttpRequest_DeveRetornarOStatusDaExcecao()
    {
        var (status, corpo) = await ExecutarAsync(_ =>
            throw new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge));

        status.Should().Be(StatusCodes.Status413PayloadTooLarge);
        corpo.GetProperty("code").GetString().Should().Be("BAD_REQUEST");
    }

    // LOG-34 (b): com a resposta já iniciada, só registra; não tenta escrever outro corpo.
    [Fact]
    public async Task RespostaJaIniciada_NaoEscreveOutroErro()
    {
        var context = new DefaultHttpContext();
        var corpo = new MemoryStream();
        context.Response.Body = corpo;
        var respostaIniciada = new RespostaIniciadaFeature();
        context.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpResponseFeature>(respostaIniciada);
        var middleware = new ExceptionHandlingMiddleware(_ => throw new InvalidOperationException("falha no meio do stream"),
            NullLogger<ExceptionHandlingMiddleware>.Instance);

        var acao = () => middleware.InvokeAsync(context);

        await acao.Should().NotThrowAsync();
        respostaIniciada.StatusCode.Should().Be(200);
        corpo.Length.Should().Be(0);
    }

    private sealed class RespostaIniciadaFeature : Microsoft.AspNetCore.Http.Features.IHttpResponseFeature
    {
        public int StatusCode { get; set; } = 200;
        public string? ReasonPhrase { get; set; }
        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
        public Stream Body { get; set; } = Stream.Null;
        public bool HasStarted => true;
        public void OnStarting(Func<object, Task> callback, object state) { }
        public void OnCompleted(Func<object, Task> callback, object state) { }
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
