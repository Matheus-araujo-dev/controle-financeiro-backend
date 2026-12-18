using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Contracts.Errors;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Text.RegularExpressions;

namespace ControleFinanceiro.Api.Middleware;

public sealed class ExceptionHandlingMiddleware(
    RequestDelegate next,
    ILogger<ExceptionHandlingMiddleware> logger)
{
    // Redige pares chave=valor sensíveis. O valor aceita qualquer caractere que não seja
    // separador (espaço, aspas, & ou ;), cobrindo e-mails, tokens JWT, chaves com pontos etc.
    private static readonly Regex SensitiveDataPattern = new(
        @"(cpf|cnpj|senha|password|pass|token|secret|apikey|api[_-]?key|key|authorization|bearer|chavepix|chave[_-]?pix|pix|-chave|credito|cartao|cvv|agencia|conta|limite|email|e-mail|refresh|access)[""']?\s*[:=]\s*[""']?([^\s""'&;]+)[""']?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Redige CPF/CNPJ soltos (com ou sem máscara) que apareçam sem uma chave associada.
    private static readonly Regex DocumentoPattern = new(
        @"\b\d{3}\.?\d{3}\.?\d{3}-?\d{2}\b|\b\d{2}\.?\d{3}\.?\d{3}/?\d{4}-?\d{2}\b",
        RegexOptions.Compiled);

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (AuthenticationFailedException exception)
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status401Unauthorized,
                "AUTH_FAILED",
                exception.Message,
                new Dictionary<string, string[]>());
        }
        catch (ForbiddenException exception)
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status403Forbidden,
                "FORBIDDEN",
                exception.Message,
                new Dictionary<string, string[]>());
        }
        catch (ContaDuplicadaException exception)
        {
            // Aviso, não bloqueio: o cliente mostra as contas parecidas e reenvia com criarMesmoAssim=true.
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsJsonAsync(new ControleFinanceiro.Contracts.Financeiro.Common.ContaDuplicadaErrorResponse(
                    "CONTA_DUPLICADA", exception.Message, exception.Duplicadas, context.TraceIdentifier));
            }
        }
        catch (FaturaIndisponivelException exception)
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status422UnprocessableEntity,
                "FATURA_INDISPONIVEL",
                exception.Message,
                new Dictionary<string, string[]>());
        }
        catch (ApplicationValidationException exception)
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status400BadRequest,
                "VALIDATION_ERROR",
                exception.Message,
                exception.Errors);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Cliente desconectou antes da resposta — não registrar como erro.
            if (!context.Response.HasStarted)
                context.Response.StatusCode = 499;
        }
        catch (OperationCanceledException exception)
        {
            // LOG-20: cancelamento sem o cliente ter desconectado é timeout de uma dependência
            // (HttpClient do provedor de LLM, BCB, bridge...). Registra e responde 504.
            logger.LogWarning(exception, "Tempo esgotado aguardando dependência em {Path}", SanitizeLog(context.Request.Path.ToString()));
            await WriteErrorAsync(
                context,
                StatusCodes.Status504GatewayTimeout,
                "TIMEOUT",
                "Um serviço externo demorou demais para responder. Tente novamente em instantes.",
                new Dictionary<string, string[]>());
        }
        catch (BadHttpRequestException exception)
        {
            // LOG-34: corpo acima do limite (413), corpo malformado (400)... o Kestrel já informa o status.
            await WriteErrorAsync(
                context,
                exception.StatusCode,
                "BAD_REQUEST",
                exception.StatusCode == StatusCodes.Status413PayloadTooLarge
                    ? "O conteúdo enviado excede o tamanho máximo permitido."
                    : "Requisição inválida.",
                new Dictionary<string, string[]>());
        }
        catch (DbUpdateConcurrencyException)
        {
            // Outra operação alterou o mesmo registro entre a leitura e a gravação
            // (ex.: liquidação concorrente da mesma conta). O cliente deve recarregar e repetir.
            await WriteErrorAsync(
                context,
                StatusCodes.Status409Conflict,
                "CONCURRENCY_CONFLICT",
                "O registro foi modificado por outra operação. Recarregue os dados e tente novamente.",
                new Dictionary<string, string[]>());
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Índice único do banco barrou a gravação (ex.: duplo clique criando o mesmo registro,
            // alerta já registrado por outra execução). É conflito de estado, não falha do servidor.
            logger.LogWarning(
                "Violação de unicidade em {Path}: {Constraint}",
                SanitizeLog(context.Request.Path.ToString()),
                ((PostgresException)exception.InnerException).ConstraintName);

            await WriteErrorAsync(
                context,
                StatusCodes.Status409Conflict,
                "CONFLICT",
                "Já existe um registro com esses dados. Recarregue e tente novamente.",
                new Dictionary<string, string[]>());
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.StringDataRightTruncation })
        {
            // R2-BE-09: texto maior que a coluna. É dado de entrada inválido que escapou da validação
            // do request; o cliente recebe 400 em vez de 500. O log aponta o endpoint a validar.
            logger.LogWarning(
                "Texto acima do tamanho da coluna em {Path}: {Detalhe}",
                SanitizeLog(context.Request.Path.ToString()),
                ((PostgresException)exception.InnerException).MessageText);

            await WriteErrorAsync(
                context,
                StatusCodes.Status400BadRequest,
                "VALIDATION_ERROR",
                "Um dos textos informados excede o tamanho máximo permitido.",
                new Dictionary<string, string[]>());
        }
        catch (LlmUnavailableException exception)
        {
            // Provedor de LLM fora do ar (ex.: saldo insuficiente — HTTP 402 —,
            // rate limit ou 5xx). Não é um erro inesperado da aplicação: responde
            // 503 para o cliente poder tentar novamente depois que a causa for resolvida.
            logger.LogWarning(
                exception,
                "Provedor de LLM indisponível (HTTP {ProviderStatusCode}) em {Path}. Detalhe do provedor: {ProviderError}",
                exception.ProviderStatusCode,
                SanitizeLog(context.Request.Path.ToString()),
                exception.ProviderError);

            await WriteErrorAsync(
                context,
                StatusCodes.Status503ServiceUnavailable,
                "LLM_UNAVAILABLE",
                exception.Message,
                new Dictionary<string, string[]>());
        }
        catch (KeyNotFoundException exception) when (VemDoNegocio(exception))
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status404NotFound,
                "NOT_FOUND",
                exception.Message,
                new Dictionary<string, string[]>());
        }
        catch (UnauthorizedAccessException exception) when (VemDoNegocio(exception))
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status401Unauthorized,
                "UNAUTHORIZED",
                exception.Message,
                new Dictionary<string, string[]>());
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException && VemDoNegocio(exception))
        {
            // Regra de negócio violada no domínio ou na aplicação (mês já fechado, investimento
            // encerrado, valor inválido...). O usuário precisa ver o motivo; não é falha do servidor.
            await WriteErrorAsync(
                context,
                StatusCodes.Status422UnprocessableEntity,
                "BUSINESS_RULE",
                MensagemSemParametro(exception),
                new Dictionary<string, string[]>());
        }
        catch (Exception exception)
        {
            var sanitizedPath = SanitizeLog(context.Request.Path.ToString());
            logger.LogError(exception, "Unexpected request failure for {Path}", sanitizedPath);

            await WriteErrorAsync(
                context,
                StatusCodes.Status500InternalServerError,
                "UNEXPECTED_ERROR",
                "An unexpected error occurred.",
                new Dictionary<string, string[]>());
        }
    }

    private static string SanitizeLog(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return input;
        
        var semParesSensiveis = SensitiveDataPattern.Replace(input, "$1=[REDACTED]");
        return DocumentoPattern.Replace(semParesSensiveis, "[REDACTED]");
    }

    /// <summary>
    /// Só trata como regra de negócio a exceção lançada diretamente por código do domínio ou da
    /// aplicação. A mesma classe vinda do framework (LINQ, EF, DI) continua sendo erro 500,
    /// para não expor mensagem interna.
    /// </summary>
    private static bool VemDoNegocio(Exception exception)
    {
        var assembly = exception.TargetSite?.DeclaringType?.Assembly.GetName().Name;
        return assembly is "ControleFinanceiro.Domain" or "ControleFinanceiro.Application";
    }

    private static string MensagemSemParametro(Exception exception)
    {
        var mensagem = exception.Message;
        var sufixo = mensagem.IndexOf(" (Parameter '", StringComparison.Ordinal);
        return sufixo > 0 ? mensagem[..sufixo] : mensagem;
    }

    private Task WriteErrorAsync(
        HttpContext context,
        int statusCode,
        string code,
        string message,
        IReadOnlyDictionary<string, string[]> errors)
    {
        // LOG-34: com a resposta já iniciada (ex.: stream do agente) não há como trocar status nem corpo.
        if (context.Response.HasStarted)
        {
            logger.LogWarning("Erro {Code} depois de a resposta ter começado em {Path}; resposta não alterada.",
                code, SanitizeLog(context.Request.Path.ToString()));
            return Task.CompletedTask;
        }

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";

        var response = new ApiErrorResponse(
            code,
            message,
            errors,
            context.TraceIdentifier);

        return context.Response.WriteAsJsonAsync(response);
    }
}
