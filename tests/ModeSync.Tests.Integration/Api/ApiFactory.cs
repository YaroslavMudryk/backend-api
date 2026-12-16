using Microsoft.AspNetCore.Builder;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Core;
using Serilog.Events;

namespace ModeSync.Tests.Integration.Api;

/// <summary>API на тестовому PostgreSQL з перехопленням логів. Кожен екземпляр — своя БД.</summary>
public class ApiFactory(Containers containers, string database = "api") : WebApplicationFactory<ModeSync.Api.Program>
{
    public LogCapture Logs { get; } = new();

    /// <summary>Префікс ключів лімітів у Redis: свій для кожної фабрики, щоб тести не ділили лічильники.</summary>
    public string RateLimitPrefix { get; init; } = "rl-" + Guid.NewGuid().ToString("N");

    /// <summary>Додаткові налаштування конфігурації.</summary>
    public Dictionary<string, string?> Settings { get; init; } = [];

    /// <summary>Middleware для тестів, що стоїть першим у конвеєрі.</summary>
    public Action<IApplicationBuilder>? TestMiddleware { get; init; }

    /// <summary>Додаткові ендпоінти для тестів, що додаються в кінець конвеєра.</summary>
    public Action<IApplicationBuilder>? TestEndpoints { get; init; }

    /// <summary>Підміна сервісів, наприклад фейкових зовнішніх API.</summary>
    public Action<IServiceCollection>? TestServices { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Postgres", containers.ConnectionString(database));
        builder.UseSetting("ConnectionStrings:Redis", containers.RedisConnectionString);
        builder.UseSetting("RateLimits:KeyPrefix", RateLimitPrefix);
        builder.UseSetting("Seq:ServerUrl", "");
        builder.UseSetting("Auth:Jwt:SigningKey", "test-signing-key-0123456789abcdef0123456789");
        builder.UseSetting("Auth:Google:ClientIds:0", FakeGoogle.ClientId);
        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureServices(services =>
        {
            services.AddSingleton<ILogEventSink>(Logs);
            services.AddSingleton(FakeGoogle.Keys);
            if (TestEndpoints is not null || TestMiddleware is not null)
            {
                services.AddSingleton<IStartupFilter>(new TestPipeline(TestMiddleware, TestEndpoints));
            }

            TestServices?.Invoke(services);
        });
    }

    private sealed class TestPipeline(Action<IApplicationBuilder>? first, Action<IApplicationBuilder>? last) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            first?.Invoke(app);
            next(app);
            last?.Invoke(app);
        };
    }
}

public sealed class LogCapture : ILogEventSink
{
    public ConcurrentQueue<LogEvent> Events { get; } = new();

    public void Emit(LogEvent logEvent) => Events.Enqueue(logEvent);

    public IEnumerable<LogEvent> WithProperty(string name, string value) =>
        Events.Where(e => e.Properties.TryGetValue(name, out var v) && v is ScalarValue { Value: var s } && s?.ToString() == value);
}
