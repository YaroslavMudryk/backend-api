using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(ModeSync.Tests.Integration.PostgresFixture))]

namespace ModeSync.Tests.Integration;

/// <summary>Один контейнер PostgreSQL на всі інтеграційні тести; кожен тест бере свою БД.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder("postgres:18-alpine").Build();

    public string ConnectionString(string database) =>
        new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = database }.ConnectionString;

    public ValueTask InitializeAsync() => new(container.StartAsync());

    public ValueTask DisposeAsync() => container.DisposeAsync();
}
