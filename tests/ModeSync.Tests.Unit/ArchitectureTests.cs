using System.Xml.Linq;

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
