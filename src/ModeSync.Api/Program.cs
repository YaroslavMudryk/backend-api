using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Admin;
using ModeSync.Api.Announcements;
using ModeSync.Api.Comments;
using ModeSync.Api.WhatsNew;
using ModeSync.Api.Alerts;
using ModeSync.Api.Auth;
using ModeSync.Api.Dev;
using ModeSync.Api.Power;
using ModeSync.Api.Profile;
using ModeSync.Api.Rates;
using ModeSync.Api.Calendar;
using ModeSync.Api.Money;
using ModeSync.Api.Notifications;
using ModeSync.Api.Recipes;
using ModeSync.Api.Shopping;
using ModeSync.Api.Stream;
using ModeSync.Api.Sync;
using ModeSync.Api.Sessions;
using ModeSync.Api.Search;
using ModeSync.Api.Tasks;
using ModeSync.Api.Users;
using ModeSync.Api.Errors;
using ModeSync.Api.Health;
using ModeSync.Api.Localization;
using ModeSync.Api.History;
using ModeSync.Api.Home;
using ModeSync.Api.DataImport;
using ModeSync.Api.Locations;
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
        builder.Services.AddJobs(builder.Configuration, q => ModeSync.Jobs.DependencyInjection.Schedule<RecurringExpenseJob>(q, "0 15 * * * ?"));
        builder.Services.AddApiAuth(builder.Configuration, builder.Environment);
        builder.Services.Configure<StreamOptions>(builder.Configuration.GetSection("Stream"));
        builder.Services.AddSingleton<StreamHub>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<StreamHub>());
        builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
            foreach (var proxy in builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [])
            {
                options.KnownProxies.Add(System.Net.IPAddress.Parse(proxy));
            }
        });
        builder.Services.AddAdminAccess();
        builder.Services.AddCors();
        builder.Services.AddHttpContextAccessor();
        // JSON API: snake_case полів і перелічень (access_token, "GOOGLE"), як у modesync.md.
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper));
        });
        builder.Services.AddOpenApi(options => options.AddBearer());

        var app = builder.Build();

        // ponytail: міграції при старті під advisory lock; винести в окремий крок розгортання, якщо стануть довгими.
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
            await db.MigrateWithLockAsync();
            await JobRunPartitions.EnsureAsync(db, DateOnly.FromDateTime(DateTime.UtcNow), 4, CancellationToken.None);
            await DevSeeder.SeedAsync(db, app.Environment, app.Configuration, TimeProvider.System, CancellationToken.None);
        }

        // IP клієнта з X-Forwarded-For — лише від проксі з ForwardedHeaders:KnownProxies (Caddy, Cloudflare tunnel).
        app.UseForwardedHeaders();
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
        if (app.Environment.IsDevelopment())
        {
            // Лише для локального тестування: веб-клієнт з іншого порту чи ПК у мережі звертається напряму.
            // Токени йдуть у заголовку, cookie немає, тож будь-який origin безпечний. У продакшні веб і API за одним проксі.
            app.UseCors(policy => policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod());
        }

        // Мова береться з профілю, тож після автентифікації; ліміти — після обох: рахуються на користувача і 429 мовою запиту.
        app.UseAuthentication();
        app.UseRequestLocalization();
        // Перегляд як користувач: заборона змін ще до лімітів запитів, щоб жоден запис не дійшов далі.
        app.UseImpersonationGuard();
        app.UseRateLimiter();
        app.UseAuthorization();
        // Повтори з офлайн-черги (Idempotency-Key) не дублюють зміни.
        app.UseIdempotency();

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
            app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "ModeSync API v1"));

            // Сторінка для ручної перевірки входу через Google (і id_token для Postman).
            app.MapGet("/dev/sign-in", () =>
            {
                using var stream = typeof(Program).Assembly.GetManifestResourceStream("dev-sign-in.html")!;
                var clientId = app.Configuration.GetSection("Auth:Google:ClientIds").Get<string[]>()?.FirstOrDefault() ?? "";
                var html = new StreamReader(stream).ReadToEnd().Replace("__CLIENT_ID__", System.Net.WebUtility.HtmlEncode(clientId), StringComparison.Ordinal);
                return Results.Content(html, "text/html; charset=utf-8");
            }).ExcludeFromDescription();

            // Вхід за email без Google — лише для локального тестування з телефона чи іншого ПК у мережі (див. docs/local-run.md).
            if (app.Configuration.GetValue<bool>("DevSignIn:Enabled"))
            {
                app.MapPost("/dev/sign-in", (DevSignInRequest request, AuthService service, CancellationToken ct) =>
                        service.DevSignInAsync(request.Email, request.Device, ct))
                    .AllowAnonymous()
                    .ExcludeFromDescription();
                app.MapGet("/dev/sign-in-enabled", () => Results.Ok(new { enabled = true })).AllowAnonymous().ExcludeFromDescription();
            }
        }

        app.MapApiHealthChecks();

        // Усі ендпоінти API закриті за замовчуванням; відкриті позначаються AllowAnonymous.
        var api = app.MapGroup("").RequireAuthorization();
        api.MapAuthEndpoints();
        api.MapSessionEndpoints();
        api.MapProfileEndpoints();
        api.MapAccountEndpoints();
        api.MapSecurityEventEndpoints();
        api.MapLocationEndpoints();
        api.MapZoneEndpoints();
        api.MapMemberEndpoints();
        api.MapInviteEndpoints();
        api.MapAliasEndpoints();
        api.MapTaskEndpoints();
        api.MapSearchEndpoints();
        api.MapAssignmentEndpoints();
        api.MapUserSearchEndpoints();
        api.MapPowerEndpoints();
        api.MapPowerSourceEndpoints();
        api.MapHistoryEndpoints();
        api.MapAlertEndpoints();
        api.MapRateEndpoints();
        api.MapWeatherEndpoints();
        api.MapHomeEndpoints();
        api.MapStreamEndpoints();
        api.MapSyncEndpoints();
        api.MapAnnouncementEndpoints();
        api.MapPollEndpoints();
        api.MapCommentEndpoints();
        api.MapWhatsNewEndpoints();
        api.MapShoppingEndpoints();
        api.MapRecipeEndpoints();
        api.MapExpenseEndpoints();
        api.MapDebtEndpoints();
        api.MapImportEndpoints();
        api.MapCalendarEndpoints();
        api.MapNotificationEndpoints();
        app.MapUnsubscribeEndpoints();
        api.MapBannerEndpoints();
        api.MapGoogleCalendarEndpoints();
        var admin = api.MapGroup("/admin").RequireAuthorization(AdminAccess.Policy);
        admin.MapAdminUsers();
        admin.MapAdminUserSecurity();
        admin.MapAdminIntegrations();
        admin.MapAdminSystem();
        admin.MapAdminJobs();
        admin.MapAdminImpersonation();
        admin.MapAdminAudit();
        admin.MapAdminNotifications();
        admin.MapAdminBanners();

        await app.RunAsync();
    }
}
