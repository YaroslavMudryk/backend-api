using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Errors;
using ModeSync.Api.Health;
using ModeSync.Api.Localization;
using ModeSync.Api.Logging;
using ModeSync.Api.RateLimiting;
using ModeSync.Application;
using ModeSync.Infrastructure;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Jobs;
using Serilog;
using Serilog.Formatting.Compact;

namespace ModeSync.Api;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Services.AddSingleton<Serilog.Core.ILogEventEnricher, SensitiveDataMasker>();
        // preserveStaticLogger: кожен хост пише у свій логер, а не в статичний Log.Logger (кілька хостів у тестах).
        builder.Services.AddSerilog((services, logger) =>
        {
            logger.ReadFrom.Configuration(builder.Configuration)
                .ReadFrom.Services(services)
                .Enrich.FromLogContext()
                .WriteTo.Console(new RenderedCompactJsonFormatter());

            if (builder.Configuration["Seq:ServerUrl"] is { Length: > 0 } seqUrl)
            {
                logger.WriteTo.Seq(seqUrl, formatProvider: System.Globalization.CultureInfo.InvariantCulture);
            }
        }, preserveStaticLogger: true);

        builder.Services.AddApiProblemDetails();
        builder.Services.AddApiLocalization();
        builder.Services.AddApiHealthChecks();
        builder.Services.AddApiRateLimiting(builder.Configuration);
        builder.Services.AddInfrastructure(builder.Configuration);
        builder.Services.AddJobs(builder.Configuration);
        builder.Services.AddAuthorization();
        builder.Services.AddOpenApi();

        var app = builder.Build();

        // ponytail: міграції при старті під advisory lock; винести в окремий крок розгортання, якщо стануть довгими.
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
            await db.MigrateWithLockAsync();
            await JobRunPartitions.EnsureAsync(db, DateOnly.FromDateTime(DateTime.UtcNow), 4, CancellationToken.None);
        }

        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseSerilogRequestLogging(options =>
        {
            options.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0} ms";
            options.Logger = app.Services.GetRequiredService<Serilog.ILogger>();
            options.EnrichDiagnosticContext = (diagnostics, http) =>
            {
                if (http.RequestServices.GetService<CurrentUser>()?.UserId is { } userId)
                {
                    diagnostics.Set("user_id", userId);
                }

                if (http.GetRouteValue("locationId") is { } locationId)
                {
                    diagnostics.Set("location_id", locationId);
                }
            };
        });
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        // Мова береться з профілю, тож після автентифікації (етап 1); ліміти — після неї, щоб 429 був мовою запиту.
        app.UseRequestLocalization();
        app.UseRateLimiter();

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
            app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "ModeSync API v1"));
        }

        app.UseAuthorization();
        app.MapApiHealthChecks();

        await app.RunAsync();
    }
}
