using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Errors;
using ModeSync.Api.Logging;
using ModeSync.Application;
using ModeSync.Infrastructure;
using ModeSync.Infrastructure.Persistence;
using Serilog;
using Serilog.Formatting.Compact;

namespace ModeSync.Api;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Services.AddSingleton<Serilog.Core.ILogEventEnricher, SensitiveDataMasker>();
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
        });

        builder.Services.AddApiProblemDetails();
        builder.Services.AddInfrastructure(builder.Configuration);
        builder.Services.AddAuthorization();
        builder.Services.AddOpenApi();

        var app = builder.Build();

        // ponytail: міграції при старті (EF бере блокування, тож кілька інстансів не заважають одне одному);
        // винести в окремий крок розгортання, якщо міграції стануть довгими.
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>().Database.MigrateAsync();
        }

        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseSerilogRequestLogging(options =>
        {
            options.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0} ms";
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

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
            app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "ModeSync API v1"));
        }

        app.UseAuthorization();

        await app.RunAsync();
    }
}
