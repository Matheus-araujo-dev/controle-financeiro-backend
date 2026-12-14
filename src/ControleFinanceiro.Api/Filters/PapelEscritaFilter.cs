using ControleFinanceiro.Contracts.Errors;
using ControleFinanceiro.Domain.Identidade;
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

/// <summary>Endpoint da fila do worker de IA: o único que uma API key de escopo Worker alcança.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class PermiteEscopoWorkerAttribute : Attribute;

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

        if (currentUser.AutenticadoPorApiKey)
        {
            var escopo = currentUser.EscopoApiKey;
            if (EscopoApiKey.EhWorker(escopo))
            {
                // R2-BE-38: a chave do worker só opera a fila; não lê nem grava dados da família.
                if (!metadata.OfType<PermiteEscopoWorkerAttribute>().Any())
                {
                    context.Result = Negar(context, "Esta API key só opera a fila do worker de IA.");
                    return;
                }
            }
            else if (!leitura
                && !EscopoApiKey.PermiteEscrita(escopo)
                && !metadata.OfType<PermiteVisualizadorAttribute>().Any())
            {
                // R2-BE-34: chave de leitura não grava. Endpoints que aplicam o papel por conta
                // própria (MCP e agente) recebem a chave como Visualizador.
                context.Result = Negar(context, "Esta API key é somente leitura.");
                return;
            }
        }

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
