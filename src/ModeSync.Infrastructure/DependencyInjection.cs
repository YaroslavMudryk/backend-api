using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModeSync.Application;
using ModeSync.Infrastructure.Alerts;
using ModeSync.Infrastructure.GeoIp;
using ModeSync.Infrastructure.Integrations;
using ModeSync.Infrastructure.Calendar;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Infrastructure.Reminders;
using ModeSync.Infrastructure.Power;
using ModeSync.Infrastructure.Rates;
using ModeSync.Infrastructure.Weather;
using StackExchange.Redis;

namespace ModeSync.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<CurrentUser>();
        services.AddScoped<ReminderScheduleInterceptor>();
        services.AddScoped<EntityStampInterceptor>();
        services.AddScoped<ChangeJournalInterceptor>();
        services.AddScoped<IAuditLog, AuditLog>();
        services.Configure<GeoIpOptions>(configuration.GetSection("GeoIp"));
        services.AddSingleton<GeoIpLocator>();
        services.Configure<AlertsEnergyOptions>(configuration.GetSection("Integrations:AlertsEnergy"));
        services.AddHttpClient<AlertsEnergyClient>(client => client.Timeout = TimeSpan.FromSeconds(20));
        services.AddScoped<IntegrationMeter>();
        services.Configure<AlertsInUaOptions>(configuration.GetSection("Integrations:AlertsInUa"));
        services.AddHttpClient<AirAlertSync>(client => client.Timeout = TimeSpan.FromSeconds(8));
        services.AddScoped<PowerScheduleSync>();
        services.AddHttpClient<WeatherService>(client =>
        {
            client.BaseAddress = new Uri(configuration["Integrations:OpenMeteo:BaseUrl"] ?? "https://api.open-meteo.com/");
            client.Timeout = TimeSpan.FromSeconds(10);
        });
        services.AddScoped<FxRatesSync>();
        services.AddHttpClient(FxRatesSync.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddScoped<CustomSourceSync>();
        services.AddHttpClient(CustomSourceSync.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(20);
            client.MaxResponseContentBufferSize = 2_000_000;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ModeSync/1.0 (+power schedules)");
        }).ConfigurePrimaryHttpMessageHandler(PublicOnlyConnect.Handler);
        services.Configure<FcmOptions>(configuration.GetSection(FcmOptions.Section));
        services.AddHttpClient(nameof(FcmPushSender), client => client.Timeout = TimeSpan.FromSeconds(10));
        // Одиночка: OAuth-токен FCM живе годину й перевикористовується.
        services.AddSingleton<IPushSender>(sp => new FcmPushSender(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(FcmPushSender)), sp.GetRequiredService<IOptions<FcmOptions>>(), sp.GetRequiredService<TimeProvider>()));
        services.Configure<GoogleCalendarOptions>(configuration.GetSection(GoogleCalendarOptions.Section));
        services.AddSingleton<TokenCipher>();
        services.AddHttpClient<GoogleCalendarClient>(client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddScoped<GoogleCalendarSync>();
        services.Configure<SmtpOptions>(configuration.GetSection(SmtpOptions.Section));
        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        services.AddDbContext<ModeSyncDbContext>((sp, options) => options
            .UseNpgsql(configuration.GetConnectionString("Postgres"))
            .UseModeSyncConventions()
            .AddInterceptors(sp.GetRequiredService<ReminderScheduleInterceptor>(), sp.GetRequiredService<EntityStampInterceptor>(), sp.GetRequiredService<ChangeJournalInterceptor>()));

        // Підключення ліниве й переживає недоступність Redis: клієнт перепідключається сам.
        services.AddSingleton<IConnectionMultiplexer>(_ =>
        {
            var options = ConfigurationOptions.Parse(configuration.GetConnectionString("Redis")!);
            options.AbortOnConnectFail = false;
            return ConnectionMultiplexer.Connect(options);
        });

        return services;
    }

    /// <summary>Спільні налаштування контексту: snake_case і нумеровані міграції (<c>0001_Initial</c>).</summary>
    public static DbContextOptionsBuilder UseModeSyncConventions(this DbContextOptionsBuilder options) => options
        .UseSnakeCaseNamingConvention()
        .ReplaceService<IMigrationsIdGenerator, NumberedMigrationsIdGenerator>();
}
