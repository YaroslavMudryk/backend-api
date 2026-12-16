using System.Text.Json;

namespace ModeSync.Tests.Integration.Api;

/// <summary>
/// <c>openapi.json</c> у корені репозиторію — контракт для веб- і мобільного клієнтів.
/// Якщо API змінилось, тест перезаписує файл і падає: перевір diff і закоміть файл.
/// </summary>
public sealed class OpenApiTests(Containers containers) : IDisposable
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private readonly ApiFactory api = new(containers, "openapi");

    [Fact]
    public async Task Committed_openapi_json_matches_the_code()
    {
        var json = await api.CreateClient().GetStringAsync("/openapi/v1.json", TestContext.Current.CancellationToken);
        var actual = JsonSerializer.Serialize(JsonElement.Parse(json), Indented).ReplaceLineEndings("\r\n") + "\r\n";
        var path = Path.Combine(RepoRoot(), "openapi.json");
        var committed = File.Exists(path) ? (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).ReplaceLineEndings("\r\n") : null;

        if (committed != actual)
        {
            await File.WriteAllTextAsync(path, actual, TestContext.Current.CancellationToken);
            Assert.Fail("openapi.json changed and was regenerated: review the diff and commit it.");
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ModeSync.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("ModeSync.slnx not found");
    }

    public void Dispose() => api.Dispose();
}
