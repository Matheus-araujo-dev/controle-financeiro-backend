using ControleFinanceiro.Api.Filters;
using ControleFinanceiro.Contracts.Errors;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ControleFinanceiro.Api.Tests.Security;

/// <summary>TST-06: o filtro que exige workspace no token bloqueia a ação antes de ela rodar.</summary>
public sealed class RequireFamiliaIdFilterTests
{
    private sealed record UsuarioFake(Guid? WorkspaceId) : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public string? UserId => "usuario";
        public string? UserEmail => null;
        public Guid? FamiliaId => WorkspaceId;
        public string? Papel => "Administrador";
    }

    private static (IActionFilter Filtro, ActionExecutingContext Contexto) Montar(Guid? workspaceId)
    {
        var services = new ServiceCollection().AddSingleton<ICurrentUser>(new UsuarioFake(workspaceId)).BuildServiceProvider();
        var filtro = (IActionFilter)new RequireFamiliaIdAttribute().CreateInstance(services);
        var http = new DefaultHttpContext { TraceIdentifier = "trace-1" };
        var acao = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var contexto = new ActionExecutingContext(acao, [], new Dictionary<string, object?>(), controller: new object());
        return (filtro, contexto);
    }

    [Fact]
    public void SemWorkspaceNoToken_Responde401ComCodigoEspecifico()
    {
        var (filtro, contexto) = Montar(null);

        filtro.OnActionExecuting(contexto);

        var resultado = contexto.Result.Should().BeOfType<UnauthorizedObjectResult>().Subject;
        var erro = resultado.Value.Should().BeOfType<ApiErrorResponse>().Subject;
        erro.Code.Should().Be("WORKSPACE_ID_REQUIRED");
        erro.TraceId.Should().Be("trace-1");
    }

    [Fact]
    public void ComWorkspace_DeixaAAcaoSeguir()
    {
        var (filtro, contexto) = Montar(Guid.NewGuid());

        filtro.OnActionExecuting(contexto);

        contexto.Result.Should().BeNull();
    }

    [Fact]
    public void Fabrica_NaoReaproveitaInstancia()
    {
        new RequireFamiliaIdAttribute().IsReusable.Should().BeFalse("o filtro depende do usuário da requisição");
    }
}
