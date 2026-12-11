using ControleFinanceiro.Contracts.Errors;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ControleFinanceiro.Api.Filters;

/// <summary>
/// Libera um endpoint de escrita para o papel Visualizador: ações sobre a própria conta
/// (sessão, perfil, notificações, privacidade), leituras expostas como POST e endpoints
/// que aplicam o papel por conta própria (agente e MCP).
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class PermiteVisualizadorAttribute : Attribute;

/// <summary>Restringe o endpoint a administradores da família.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class ApenasAdministradorAttribute : Attribute;

/// <summary>
/// Aplica o papel do membro em toda a API REST. Sem este filtro o papel só era
/// respeitado pelas ferramentas do agente: um Visualizador podia gravar chamando
/// a API diretamente.
/// </summary>
public sealed class PapelEscritaFilter(ICurrentUser currentUser) : IAuthorizationFilter
{
    public const string Visualizador = "Visualizador";
    public const string Administrador = "Administrador";

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        if (!currentUser.IsAuthenticated)
        {
            return;
        }

        var metadata = context.ActionDescriptor.EndpointMetadata;
        var papel = currentUser.Papel;

        if (metadata.OfType<ApenasAdministradorAttribute>().Any()
            && !string.Equals(papel, Administrador, StringComparison.OrdinalIgnoreCase))
        {
            context.Result = Negar(context, "Apenas administradores da família podem executar esta ação.");
            return;
        }

        var metodo = context.HttpContext.Request.Method;
        var leitura = HttpMethods.IsGet(metodo) || HttpMethods.IsHead(metodo) || HttpMethods.IsOptions(metodo);

        if (!leitura
            && string.Equals(papel, Visualizador, StringComparison.OrdinalIgnoreCase)
            && !metadata.OfType<PermiteVisualizadorAttribute>().Any())
        {
            context.Result = Negar(context, "Seu acesso a esta família é somente leitura.");
        }
    }

    private static ObjectResult Negar(AuthorizationFilterContext context, string mensagem) =>
        new(new ApiErrorResponse(
            "PERMISSAO_INSUFICIENTE",
            mensagem,
            new Dictionary<string, string[]>(),
            context.HttpContext.TraceIdentifier))
        {
            StatusCode = StatusCodes.Status403Forbidden
        };
}
