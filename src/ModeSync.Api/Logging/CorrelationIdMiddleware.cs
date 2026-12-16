using System.Text.RegularExpressions;
using Serilog.Context;

namespace ModeSync.Api.Logging;

/// <summary>
/// Бере <c>X-Correlation-Id</c> від клієнта (якщо він безпечний) або генерує новий,
/// повертає його у відповіді й додає до всіх логів запиту як <c>correlation_id</c>.
/// </summary>
public sealed partial class CorrelationIdMiddleware(RequestDelegate next)
{
    public const string Header = "X-Correlation-Id";

    public async Task InvokeAsync(HttpContext context)
    {
        var incoming = context.Request.Headers[Header].ToString();
        var id = SafeId().IsMatch(incoming) ? incoming : Guid.CreateVersion7().ToString("N");

        context.TraceIdentifier = id;
        // OnStarting: обробник винятків очищає заголовки, тож ставимо їх в останній момент.
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[Header] = id;
            return Task.CompletedTask;
        });

        using (LogContext.PushProperty("correlation_id", id))
        {
            await next(context);
        }
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{8,64}$")]
    private static partial Regex SafeId();
}
