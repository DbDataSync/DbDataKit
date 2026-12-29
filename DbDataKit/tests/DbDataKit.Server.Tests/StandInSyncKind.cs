using System.Text;
using DbDataKit.Authoring;
using DbDataKit.Authoring.Server;

namespace DbDataKit.Server.Tests;

/// <summary>
/// A stand-in for the Sync kind, for tests of what the console does with a package: a draft with a file named <c>broken</c> fails its check naming that file; otherwise the package is a <c>package/1</c> manifest whose manual tasks
/// <c>load</c>, <c>provision</c> and <c>preview</c> read the connection slot <c>source</c>, with the project's files under <c>files/repo/</c>; <c>provision</c> declares a dry run and <c>ddl</c>, as Sync's does. A draft with a file named <c>preflight</c> also has the manual task <c>preflight</c>.
/// Sync's own packaging is tested by the Workspace's sync-kind tests; this one restores no library and needs no network.
/// </summary>
internal sealed class StandInSyncKind : IProjectKind
{
    public string Name => "sync";
    public string Title => "Sync replication set (stand-in)";
    public string Description => "A stand-in that writes a small package.";
    public bool Buildable => false;
    public string? GitIgnore => null;
    public IReadOnlyList<ProjectPublishRoute> Publishes { get; } = [new("runner", "package", "A package of tasks for a Runner.")];
    public bool Produces => true;

    public IReadOnlyList<ProjectKindFile> Template(string id, string? title) => [new("README.md", Encoding.UTF8.GetBytes($"# {title ?? id}\n"))];

    public Task<IReadOnlyList<ProjectDiagnostic>> CheckAsync(string root, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProjectDiagnostic>>(File.Exists(Path.Combine(root, "broken"))
            ? [new("error", "DBD-WS-SYNC", "this draft is broken on purpose", "broken")]
            : []);

    public Task<ProjectArtifact> ProduceAsync(string root, string projectId, string outputFolder, CancellationToken cancellationToken)
    {
        var package = PackageArtifacts.NameOf(projectId);
        var repo = Path.Combine(outputFolder, "files", "repo");
        Directory.CreateDirectory(repo);
        Directory.CreateDirectory(Path.Combine(outputFolder, "files", "bin"));
        File.WriteAllText(Path.Combine(outputFolder, "files", "bin", "Orders.dll"), "a stand-in assembly");
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file);
            if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0] == ".git") continue;
            var target = Path.Combine(repo, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }

        var manifest = new StringBuilder();
        manifest.Append($"schema: package/1\nname: {package}\nlaunch: {{ kind: assembly, assembly: bin/Orders.dll }}\nbuilt_against: {{ dotnet: \"10.0\", jobs: \"1\", protocol: dbdatakit.runner.v1 }}\ntasks:\n");
        var tasks = new List<string> { "load", "provision", "preview" };
        if (File.Exists(Path.Combine(root, "preflight"))) tasks.Add("preflight");
        foreach (var task in tasks)
        {
            manifest.Append($"  - name: {task}\n    entry: {{ type: Orders.{char.ToUpperInvariant(task[0])}{task[1..]} }}\n    triggers:\n      - manual: true\n    connections:\n      - {{ name: source, kind: sqlserver }}\n");
            // as the Sync set's provision: it creates and alters tables, so it runs only the statements a person approved after its dry run
            if (task == "provision") manifest.Append("    capabilities: [dry-run, ddl]\n");
        }
        File.WriteAllText(Path.Combine(outputFolder, "package.yaml"), manifest.ToString(), new UTF8Encoding(false));
        return Task.FromResult(new ProjectArtifact(true, $"The package {package}: 1 task(s), 1 file(s).", [], new Dictionary<string, string> { ["package"] = package, ["tasks"] = "load", ["files"] = "1" }));
    }
}
