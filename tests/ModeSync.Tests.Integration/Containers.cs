using Npgsql;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

[assembly: AssemblyFixture(typeof(ModeSync.Tests.Integration.Containers))]

namespace ModeSync.Tests.Integration;

/// <summary>Один PostgreSQL і один Redis на всі інтеграційні тести; кожен тест бере свою БД / префікс ключів.</summary>
public sealed class Containers : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18-alpine")
        // Кожен тестовий клас піднімає свій API чи вузол Quartz зі своїм пулом з'єднань; 100 за замовчуванням замало.
        .WithCommand("-c", "max_connections=1000")
        .Build();
    private readonly RedisContainer redis = new RedisBuilder("redis:8-alpine").Build();

    public string ConnectionString(string database) =>
        new NpgsqlConnectionStringBuilder(postgres.GetConnectionString()) { Database = database }.ConnectionString;

    public string RedisConnectionString => redis.GetConnectionString();

    public async ValueTask InitializeAsync() => await Task.WhenAll(postgres.StartAsync(), redis.StartAsync());

    public async ValueTask DisposeAsync()
    {
        await postgres.DisposeAsync();
        await redis.DisposeAsync();
    }
}
