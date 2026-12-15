using ControleFinanceiro.Application.Common.Persistence;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ControleFinanceiro.Api.Filters;

/// <summary>Endpoint de escrita que não abre operação desfazível (agente/MCP abrem por ferramenta; o próprio desfazer).</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class SemOperacaoDesfazivelAttribute : Attribute;

/// <summary>
/// Toda requisição de escrita da API vira uma operação desfazível: o que ela gravar é registrado e
/// a resposta leva o id no cabeçalho <c>X-Operacao-Id</c> (POST /api/v1/operacoes/{id}/desfazer).
/// </summary>
public sealed class OperacaoDesfazivelFilter(IOperacaoCorrente operacao) : IAsyncActionFilter
{
    public const string Cabecalho = "X-Operacao-Id";

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var metodo = context.HttpContext.Request.Method;
        var escrita = !(HttpMethods.IsGet(metodo) || HttpMethods.IsHead(metodo) || HttpMethods.IsOptions(metodo));
        if (!escrita || context.ActionDescriptor.EndpointMetadata.OfType<SemOperacaoDesfazivelAttribute>().Any())
        {
            await next();
            return;
        }

        var id = operacao.Iniciar();
        await next();
        if (operacao.Registrou)
            context.HttpContext.Response.Headers[Cabecalho] = id.ToString();
    }
}
