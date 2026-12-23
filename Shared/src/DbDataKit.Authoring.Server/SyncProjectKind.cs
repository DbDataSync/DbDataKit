using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DbDataKit.Authoring;
using DbDataKit.Sync.Packaging;
using DbDataSync.TaskRunner.Runner;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Authoring.Server;

/// <summary>How this server makes a Sync project's package: the platform of the runners that take it and the range of Sync runtimes it accepts.</summary>
/// <param name="Platform">The runtime identifier the runners that take the package run on (<c>linux-x64</c> or <c>win-x64</c>), which decides the driver libraries restored into it; null: the platform of the machine this server runs on.</param>
/// <param name="RuntimeRange">The versions of <c>dbdatasync-runtime</c> the package accepts (<c>2026.12.x</c>); null: the release line of this server's own version.</param>
/// <param name="NuGetSource">The feed the set's libraries are restored from; null: nuget.org.</param>
/// <param name="NuGetHandler">Makes the handler the restore's requests go through: the server's outbound gate's, so a download follows the server's outbound list; null: NuGet's own.</param>
public sealed record SyncPackageSettings(string? Platform = null, string? RuntimeRange = null, string? NuGetSource = null, Func<HttpMessageHandler>? NuGetHandler = null)
{
    /// <summary>The platform a package is made for: <see cref="Platform"/>, or this machine's.</summary>
    public string PlatformOrDefault => string.IsNullOrWhiteSpace(Platform) ? (OperatingSystem.IsWindows() ? "win-x64" : "linux-x64") : Platform.Trim();
}

/// <summary>
/// The <c>sync</c> kind (plan 33 SC22a): a Sync replication set authored as files in a git workspace, in the layout Sync's own repository keeps (<c>config/replications/&lt;name&gt;/task.yaml</c>, <c>table-mappings/</c>, <c>config/connections/</c>, the
/// <c>config/scripts/</c> and <c>libraries/</c> a replication uses), so a Sync repository on this machine is hosted in place with <c>project add</c>. A draft is checked in this process, in three steps:
/// first what must never reach git (a password in a connection file, anything under <c>secrets/</c>), then the package the draft would make (<see cref="ReplicationSetPackage.Build"/>, Sync's own packaging, which reads every file with the
/// strict readers the engine uses, compiles and runs nothing and refuses what would fail at the first run: a bad schedule, a mapping with no column cache), then the mappings against the draft's catalog cache (<see cref="SyncOfflineCheck"/>):
/// a table or column the cache does not hold is an error, a type or key that does not agree a warning. Nothing reads a secret: a connection file names its secret, and no secret store is opened. The same packaging writes the package
/// (<see cref="ProduceAsync"/>), with the libraries of the set restored for the runners' platform.
/// </summary>
public sealed partial class SyncProjectKind(SyncPackageSettings? settings = null) : IProjectKind
{
    public string Name => "sync";
    public string Title => "Sync replication set";
    public string Description => "Replications of dbdatasync: tasks, table mappings with their column cache, connection references and the scripts and libraries they use. Checked with Sync's own readers; published to a Runner as a package.";
    public bool Buildable => false;
    public string? GitIgnore => "secrets/\nstate/\nscript-cache/\nnode_modules/\n**/lib/\n";

    public IReadOnlyList<ProjectPublishRoute> Publishes { get; } =
        [new("runner", "package", "The replications as a definition package: one task per replication with its schedule and connection slots, staged on a channel of a Runner, which runs them from the connections bound there.")];

    public bool Produces => true;

    private static readonly UTF8Encoding Utf8 = new(false, true);

    public IReadOnlyList<ProjectKindFile> Template(string id, string? title)
    {
        static ProjectKindFile File(string path, string text) => new(path, Utf8.GetBytes(text.Replace("\r\n", "\n")));
        static string Connection(string name, string engine, string host, string database) => string.Join("\n",
            "schema: connection/1", $"name: {name}", $"engine: {engine}", "address:", $"  host: {host}", $"  database: {database}", "auth:", "  mode: sql", "  user: sync", $"  password_secret: secret:dbdatakit:sync:connection:{name}", "");
        var task = string.Join("\n",
            "schemaVersion: 2", "name: orders", "scheduling:", "  mode: Periodic", "  cronExpression: '*/15 * * * *'",
            "changeProcessing:", "  reader:", "    kind: MsSqlChangeTracking", "    options: {}", "  cache:", "    kind: MsSqlStagingTable", "    options: {}", "  writer:", "    kind: PostgresMerge", "    options: {}",
            "bulkLoad:", "  reader:", "    kind: BatchReload", "    options: {}", "endpoints: {}", "scripts: {}", "hooks: {}", "provisioning: {}",
            "reconcile:", "  afterChange:", "    mode: none", "  deleteGuard:", "    mode: ratio", "    maxRatio: 0.5", "segmentingStrategies: []", "");
        var mapping = string.Join("\n",
            "schemaVersion: 1", "name: orders", "sources:", "- allowSubquery: true", "  connectionName: source-db", "  database: App", "  schema: dbo", "  table: Orders",
            "targets:", "- connectionName: target-db", "  database: dw", "  schema: public", "  table: orders",
            "columnMappings: []", "relationships: []", "scripts: {}", "hooks: {}", "provisioning: {}", "verification: []", "defaultSegmenting: []", "primaryKey: []",
            "sourceColumns:", "- name: id", "  nativeType: bigint", "  isPrimaryKey: true", "  keyOrdinal: 1", "targetColumns:", "- name: id", "  nativeType: bigint", "  isPrimaryKey: true", "  keyOrdinal: 1", "relationshipColumns: {}", "");
        var readme = $"# {title ?? id}\n\nA replication set of Sync. `config/replications/<name>/task.yaml` is a replication, `table-mappings/` its mappings (with the cache of the columns they read and write), `config/connections/` the connections by reference:\n"
            + "a connection holds the name of its secret (`password_secret: secret:dbdatakit:sync:connection:<name>`), never a password. Edit in a workspace, check, merge, publish to a Runner; the connections are bound there.\n"
            + "`config/scripts/` holds the C# scripts a mapping can name (`<name>.yaml` the manifest, `<name>.csx` the code); the Scripts tab compiles and tests one against generated input, offline.\n";
        var scriptManifest = string.Join("\n", "schemaVersion: 1", "name: upper-name", "kind: sqlColumnExpression", "language: CSharp",
            "description: Upper-cases the Name column. A starting point; a mapping uses it once its column names it.", "parameters: []", "enabled: true", "");
        var scriptCode = string.Join("\n", "using DbDataKit.Sync.Scripting.Abstractions;", "",
            "public sealed class UpperName : ISqlColumnExpression", "{", "    // Return null to leave the column exactly as it would have been.",
            "    public string? RenderSql(SqlColumnExpressionContext context) => context.SourceColumn == \"Name\" ? $\"UPPER({context.ColumnReference})\" : null;", "}", "",
            "// The script ends with an expression, with no semicolon after it: the implementation the slot asks for.", "new UpperName()", "");
        return
        [
            File("config/scripts/upper-name.yaml", scriptManifest),
            File("config/scripts/upper-name.csx", scriptCode),
            File("config/connections/source-db.yaml", Connection("source-db", EngineNames.SqlServer, "source.example.com", "App")),
            File("config/connections/target-db.yaml", Connection("target-db", EngineNames.Postgres, "target.example.com", "dw")),
            File("config/replications/orders/task.yaml", task),
            File("config/replications/orders/table-mappings/orders.yaml", mapping),
            File("README.md", readme),
        ];
    }

    [GeneratedRegex(@"^\s*password\s*:\s*(?<value>\S.*)$", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex PasswordKey();

    [GeneratedRegex(@"^\s*password_secret\s*:\s*['""]?(?<value>[^'""\s]*)", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex PasswordSecretKey();

    [GeneratedRegex(@"(?:password|pwd)\s*=\s*(?<value>[^;'""\s]+)", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex PasswordInString();

    /// <summary>What must never reach git, found by looking at the files themselves: a password where a reference belongs (any of the three ways a connection can carry one) and a file under <c>secrets/</c>.</summary>
    internal static List<ProjectDiagnostic> SecretFindings(string root)
    {
        var found = new List<ProjectDiagnostic>();
        foreach (var top in new[] { "secrets", "config/secrets" })
        {
            var folder = Path.Combine(root, top.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any())
                found.Add(new("error", "DBD-WS-SYNC-SECRET", $"{top}/ holds files: the secrets of a Sync server are not part of a project and are never committed. Remove them; a connection names its secret by reference.", top + "/"));
        }
        var connections = Path.Combine(root, "config", "connections");
        if (!Directory.Exists(connections)) return found;
        foreach (var file in Directory.EnumerateFiles(connections, "*.y*ml", SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal))
        {
            var relative = "config/connections/" + Path.GetFileName(file);
            string[] lines;
            try { lines = File.ReadAllLines(file, Utf8); }
            catch (Exception ex) when (ex is IOException or DecoderFallbackException) { found.Add(new("error", "DBD-WS-SYNC-READ", $"{relative} cannot be read: {ex.Message}", relative)); continue; }
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.TrimStart().StartsWith('#')) continue;
                string? why = null;
                if (PasswordKey().IsMatch(line)) why = "holds a password value under `password`";
                else if (PasswordSecretKey().Match(line) is { Success: true } s && s.Groups["value"].Value is { Length: > 0 } reference && !reference.StartsWith("secret:", StringComparison.Ordinal)) why = "has a `password_secret` that is not a secret reference (`secret:dbdatakit:sync:connection:<name>`)";
                else if (line.Contains("connection_string", StringComparison.OrdinalIgnoreCase) && PasswordInString().Match(line) is { Success: true } p
                    && !p.Groups["value"].Value.StartsWith("secret:", StringComparison.Ordinal) && !p.Groups["value"].Value.StartsWith("env:", StringComparison.Ordinal)) why = "has a password in its connection string";
                if (why is not null) found.Add(new("error", "DBD-WS-SYNC-SECRET", $"{relative} {why}. A connection names its secret by reference and the value is set on the server that runs it; a password in a file would reach git.", relative, i + 1));
            }
        }
        return found;
    }

    private readonly SyncPackageSettings settings = settings ?? new SyncPackageSettings();

    [GeneratedRegex(@"^(?<file>.+?\.(?:ya?ml|csx|sql|json|lock))(?::(?<line>\d+))?(?::\d+)?:\s*(?<message>.*)$", RegexOptions.NonBacktracking)]
    private static partial Regex Located();

    /// <summary>The problems Sync's packaging found as findings: <c>/abs/config/replications/x/task.yaml: message</c> becomes the file relative to the draft and the message; a line that names no file is a finding without one.</summary>
    internal static List<ProjectDiagnostic> FindingsOf(string root, string error, string code)
    {
        var found = new List<ProjectDiagnostic>();
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        foreach (var raw in error.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line is "Nothing was sent." or "Nothing more was done.") continue;
            if (Located().Match(line) is { Success: true } m)
            {
                var file = m.Groups["file"].Value;
                if (file.StartsWith(prefix, StringComparison.Ordinal)) file = file[prefix.Length..];
                file = file.Replace('\\', '/').TrimStart('/');
                found.Add(new("error", code, m.Groups["message"].Value.Trim(), file, m.Groups["line"].Success ? int.Parse(m.Groups["line"].Value) : null));
            }
            else found.Add(new("error", code, line));
        }
        return found;
    }

    /// <summary>The runtime range a package accepts: the settings', or the release line of this library's version (the suite's release, which the Sync runtime of the same release has).</summary>
    private string RuntimeRange() => settings.RuntimeRange ?? ReplicationSetPackage.RuntimeRange(
        (typeof(ReplicationSetPackage).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "0").Split('+')[0]);

    /// <summary>The package the draft makes, or null with the problems as findings; what cannot be read at all is a finding too, with the reader's words.</summary>
    private static BuiltReplicationSet? Build(string root, string package, string runtimeRange, List<ProjectDiagnostic> found)
    {
        var problems = new List<string>();
        BuiltReplicationSet? built;
        try { built = ReplicationSetPackage.Build(root, package, runtimeRange, problems); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or FormatException or YamlDotNet.Core.YamlException)
        {
            found.Add(new("error", "DBD-WS-SYNC-FAILED", $"The draft could not be read as a Sync replication set: {ex.Message}"));
            return null;
        }
        if (built is null)
        {
            var said = FindingsOf(root, string.Join("\n", problems), "DBD-WS-SYNC");
            found.AddRange(said.Count > 0 ? said : [new("error", "DBD-WS-SYNC-FAILED", "Sync's packaging refused the draft and said nothing more.")]);
        }
        return built;
    }

    public Task<IReadOnlyList<ProjectDiagnostic>> CheckAsync(string root, CancellationToken cancellationToken)
    {
        var found = SecretFindings(root);
        Build(root, ReplicationSetPackage.NameOf(Path.GetFileName(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))), RuntimeRange(), found);
        found.AddRange(SyncOfflineCheck.Check(root));
        return Task.FromResult<IReadOnlyList<ProjectDiagnostic>>(found);
    }

    public async Task<ProjectArtifact> ProduceAsync(string root, string projectId, string outputFolder, CancellationToken cancellationToken)
    {
        var package = PackageArtifacts.NameOf(projectId);
        var found = new List<ProjectDiagnostic>();
        var built = Build(root, package, RuntimeRange(), found);
        if (built is null) return new(false, found.FirstOrDefault()?.Message ?? "The draft does not make a package.", found);

        var part = Directory.CreateTempSubdirectory("ddw-sync-part-").FullName;
        try
        {
            try { built = await ReplicationSetPackage.AddLibrariesAsync(built, root, Path.Combine(part, "part"), settings.PlatformOrDefault, settings.NuGetSource, cancellationToken, settings.NuGetHandler); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                return new(false, ex.Message, [new("error", "DBD-WS-SYNC-LIBRARIES", ex.Message)]);
            }
            ReplicationSetPackage.Write(built, Path.GetFullPath(outputFolder));
        }
        finally
        {
            try { Directory.Delete(part, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a temporary folder; the package is written */ }
        }

        var tasks = built.Replications.Select(r => r.Task).Distinct(StringComparer.Ordinal).ToList();
        var info = new Dictionary<string, string> { ["package"] = package, ["tasks"] = string.Join(", ", tasks), ["files"] = built.Files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        return new(true, $"The package {package}: {tasks.Count} task(s), {built.Files.Count} file(s).", [], info);
    }
}
