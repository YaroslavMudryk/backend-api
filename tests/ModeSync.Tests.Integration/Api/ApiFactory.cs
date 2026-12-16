using Microsoft.AspNetCore.Builder;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Core;
using Serilog.Events;

namespace ModeSync.Tests.Integration.Api;

/// <summary>API на тестовому PostgreSQL з перехопленням логів. Кожен екземпляр — своя БД.</summary>
public class ApiFactory(PostgresFixture postgres, string database = "api") : WebApplicationFactory<ModeSync.Api.Program>
{
    public LogCapture Logs { get; } = new();

    /// <summary>Додаткові ендпоінти для тестів, що додаються в кінець конвеєра.</summary>
    public Action<IApplicationBuilder>? TestEndpoints { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Postgres", postgres.ConnectionString(database));
        builder.UseSetting("Seq:ServerUrl", "");
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<ILogEventSink>(Logs);
            if (TestEndpoints is not null)
            {
                services.AddSingleton<IStartupFilter>(new AppendEndpoints(TestEndpoints));
            }
        });
    }

    private sealed class AppendEndpoints(Action<IApplicationBuilder> configure) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            configure(app);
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
