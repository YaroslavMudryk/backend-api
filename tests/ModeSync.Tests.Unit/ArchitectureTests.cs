using System.Globalization;
using System.Reflection;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore.Migrations;
using ModeSync.Jobs;
using Quartz;

namespace ModeSync.Tests.Unit;

public class ArchitectureTests
{
    // Кожен шар може посилатися лише на перелічені тут проєкти рішення.
    private static readonly Dictionary<string, string[]> AllowedReferences = new()
    {
        ["ModeSync.Domain"] = [],
        ["ModeSync.Application"] = ["ModeSync.Domain"],
        ["ModeSync.Infrastructure"] = ["ModeSync.Application"],
        ["ModeSync.Jobs"] = ["ModeSync.Infrastructure"],
        ["ModeSync.Api"] = ["ModeSync.Jobs"],
    };

    [Fact]
    public void Layers_reference_only_allowed_projects()
    {
        var src = Path.Combine(RepoRoot(), "src");
        var violations = new List<string>();

        foreach (var (project, allowed) in AllowedReferences)
        {
            var csproj = XDocument.Load(Path.Combine(src, project, project + ".csproj"));
            var references = csproj.Descendants("ProjectReference")
                .Select(r => Path.GetFileNameWithoutExtension((string)r.Attribute("Include")!.Value.Replace('\\', '/')));

            violations.AddRange(references.Except(allowed).Select(r => $"{project} -> {r}"));
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void Every_src_project_has_a_layer_rule()
    {
        var projects = Directory.GetFiles(Path.Combine(RepoRoot(), "src"), "*.csproj", SearchOption.AllDirectories)
            .Select(Path.GetFileNameWithoutExtension);

        Assert.Empty(projects.Except(AllowedReferences.Keys));
    }

    [Fact]
    public void Every_job_inherits_TrackedJob()
    {
        var assemblies = new[] { typeof(TrackedJob), typeof(ModeSync.Infrastructure.DependencyInjection), typeof(ModeSync.Api.Program) }
            .Select(t => t.Assembly);

        var untracked = assemblies.SelectMany(a => a.GetTypes())
            .Where(t => t.IsClass && !t.IsAbstract && t.IsAssignableTo(typeof(IJob)) && !t.IsSubclassOf(typeof(TrackedJob)))
            .Select(t => t.FullName);

        Assert.Empty(untracked);
    }

    [Fact]
    public void Migrations_are_numbered_in_order()
    {
        var ids = typeof(ModeSync.Infrastructure.Persistence.ModeSyncDbContext).Assembly.GetTypes()
            .Select(t => t.GetCustomAttribute<MigrationAttribute>()?.Id)
            .OfType<string>()
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(ids);
        Assert.All(ids, id => Assert.Matches(@"^\d{4}_[A-Za-z0-9]+$", id));
        Assert.Equal(Enumerable.Range(1, ids.Count), ids.Select(id => int.Parse(id[..4], CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void Every_notification_type_has_a_sender()
    {
        var sources = Directory.GetFiles(Path.Combine(RepoRoot(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.EndsWith("NotificationCatalog.cs", StringComparison.Ordinal) && !f.Contains("Migrations"))
            .Select(File.ReadAllText).ToList();
        var constants = typeof(ModeSync.Domain.Notifications.NotificationCatalog).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral).ToDictionary(f => (string)f.GetRawConstantValue()!, f => f.Name);
        var unsent = ModeSync.Domain.Notifications.NotificationCatalog.Types.Select(t => t.Key)
            .Where(key => !sources.Any(s => s.Contains($"\"{key}\"")
                || (constants.TryGetValue(key, out var name) && s.Contains($"NotificationCatalog.{name}"))))
            .ToList();
        Assert.Empty(unsent);
    }

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ModeSync.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("ModeSync.slnx not found");
    }
}
