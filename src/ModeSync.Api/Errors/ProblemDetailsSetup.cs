using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ModeSync.Api.Localization;
using ModeSync.Application;

namespace ModeSync.Api.Errors;

/// <summary>
/// Усі помилки API — Problem Details (RFC 9457) з <c>error_code</c> і <c>correlation_id</c>.
/// <c>title</c> — текст з ресурсів <c>error.{error_code}</c> (або загальний для статусу) мовою запиту.
/// </summary>
public static class ProblemDetailsSetup
{
    public static IServiceCollection AddApiProblemDetails(this IServiceCollection services)
    {
        services.AddExceptionHandler<AppExceptionHandler>();
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            var problem = context.ProblemDetails;
            problem.Extensions.TryAdd("error_code", DefaultErrorCode(problem.Status));
            // Свій текст для коду помилки, якщо він є в ресурсах, інакше загальний для статусу.
            problem.Title = Title(context.HttpContext, problem.Extensions["error_code"]?.ToString())
                ?? Title(context.HttpContext, DefaultErrorCode(problem.Status));
            problem.Extensions["correlation_id"] = context.HttpContext.TraceIdentifier;
            problem.Extensions.Remove("traceId");
            problem.Extensions.Remove("requestId");
        });
        return services;
    }

    private static string? Title(HttpContext context, string? errorCode)
    {
        // Помилка може писатися вже після виходу з RequestLocalization middleware, тож мову беремо з запиту явно.
        CultureInfo.CurrentUICulture = LocalizationSetup.UiCulture(context);
        var title = context.RequestServices.GetRequiredService<IStringLocalizer<Messages>>()["error." + errorCode];
        return title.ResourceNotFound ? null : title.Value;
    }

    public static string DefaultErrorCode(int? status) => status switch
    {
        400 => "bad_request",
        401 => "unauthorized",
        403 => "forbidden",
        404 => "not_found",
        405 => "method_not_allowed",
        409 => "conflict",
        422 => "validation_failed",
        429 => "rate_limited",
        >= 500 => "internal_error",
        _ => "error",
    };
}

internal sealed class AppExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (status, code, detail, errors) = exception switch
        {
            AppException e => (Status(e.Kind), e.ErrorCode, e.Detail, e.Errors),
            DbUpdateConcurrencyException => (StatusCodes.Status409Conflict, "version_conflict", "The record was changed by someone else.", null),
            BadHttpRequestException e => (e.StatusCode, ProblemDetailsSetup.DefaultErrorCode(e.StatusCode), null, null),
            // Необроблений виняток: деталі лише в лозі, клієнт отримує загальну відповідь без стека.
            _ => (StatusCodes.Status500InternalServerError, "internal_error", null, null),
        };

        var problem = errors is null
            ? new ProblemDetails()
            : new HttpValidationProblemDetails(errors);
        problem.Status = status;
        problem.Detail = detail;
        problem.Extensions["error_code"] = code;
        foreach (var (key, value) in (exception as AppException)?.Extensions ?? new Dictionary<string, object?>())
        {
            problem.Extensions[key] = value;
        }

        httpContext.Response.StatusCode = status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem,
            Exception = exception,
        });
    }

    private static int Status(ErrorKind kind) => kind switch
    {
        ErrorKind.Validation => StatusCodes.Status422UnprocessableEntity,
        ErrorKind.NotFound => StatusCodes.Status404NotFound,
        ErrorKind.Unauthorized => StatusCodes.Status401Unauthorized,
        ErrorKind.Forbidden => StatusCodes.Status403Forbidden,
        ErrorKind.Conflict => StatusCodes.Status409Conflict,
        ErrorKind.Unavailable => StatusCodes.Status503ServiceUnavailable,
        ErrorKind.Gone => StatusCodes.Status410Gone,
        ErrorKind.TooManyRequests => StatusCodes.Status429TooManyRequests,
        _ => StatusCodes.Status500InternalServerError,
    };
}
