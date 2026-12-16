using Npgsql;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

[assembly: AssemblyFixture(typeof(ModeSync.Tests.Integration.Containers))]

namespace ModeSync.Tests.Integration;

/// <summary>Один PostgreSQL і один Redis на всі інтеграційні тести; кожен тест бере свою БД / префікс ключів.</summary>
public sealed class Containers : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18-alpine").Build();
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
