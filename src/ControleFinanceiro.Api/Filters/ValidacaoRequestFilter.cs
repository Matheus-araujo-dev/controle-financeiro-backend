using ControleFinanceiro.Contracts.Errors;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ControleFinanceiro.Api.Filters;

/// <summary>
/// Executa os validators FluentValidation registrados para cada argumento da action antes do
/// controller. Sem este filtro os validators existiam só nos testes e as regras (limite de
/// parcelas, casas decimais, valores negativos, tamanhos de texto) não protegiam a API.
/// Erros respondem 400 no formato padrão <see cref="ApiErrorResponse"/>.
/// </summary>
public sealed class ValidacaoRequestFilter : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var erros = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var argumento in context.ActionArguments.Values)
        {
            if (argumento is null)
            {
                continue;
            }

            var tipoValidator = typeof(IValidator<>).MakeGenericType(argumento.GetType());
            if (context.HttpContext.RequestServices.GetService(tipoValidator) is not IValidator validator)
            {
                continue;
            }

            var resultado = await validator.ValidateAsync(
                new ValidationContext<object>(argumento),
                context.HttpContext.RequestAborted);

            foreach (var falha in resultado.Errors)
            {
                var campo = string.IsNullOrWhiteSpace(falha.PropertyName) ? "request" : falha.PropertyName;
                if (!erros.TryGetValue(campo, out var mensagens))
                {
                    erros[campo] = mensagens = [];
                }

                mensagens.Add(falha.ErrorMessage);
            }
        }

        if (erros.Count > 0)
        {
            context.Result = new BadRequestObjectResult(new ApiErrorResponse(
                "VALIDATION_ERROR",
                "Um ou mais campos são inválidos.",
                erros.ToDictionary(x => x.Key, x => x.Value.ToArray()),
                context.HttpContext.TraceIdentifier));
            return;
        }

        await next();
    }
}
