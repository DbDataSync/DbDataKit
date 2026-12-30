using System.Text;
using DbDataKit.Authoring;
using DbDataKit.Config.Yaml;
using DbDataKit.Scripting.Abstractions;

namespace DbDataKit.Actions;

/// <summary>
/// The <c>action</c> kind of project in the Workspace: one file per action in <c>actions/</c> (<c>actions/&lt;name&gt;.yaml</c>, <c>action/1</c>), with a code action's body beside it (<c>&lt;name&gt;.csx</c> or
/// <c>&lt;name&gt;.sql</c>, and the <c>&lt;name&gt;.lock</c> of a script that names packages). The check reads each file with the reader a Gateway uses; the build writes each action as a Gateway definition of the kind <c>action</c>
/// (its file as the manifest, its body as the version's files), which a deploy stages on a Gateway for an administrator to approve.
/// Design: Shared/src/DbDataKit.Actions/README.md
/// </summary>
public sealed class ActionProject(IActionPackages packages) : IProjectKind
{
    public const string Folder = "actions";
    public const string KindName = "action";
    public const string MissingBody = "DBD-ACT-005";
    public const string NoAction = "DBD-ACT-006";
    public const string StrayFile = "DBD-ACT-007";
    public const string PackagesProblem = "DBD-ACT-008";

    private const string SchemaId = "action.schema.json";
    private static readonly UTF8Encoding Utf8 = new(false);

    public string Name => KindName;
    public string Title => "Actions";
    public string Description => "Actions that apps, agents and people call to do something: a script in C# or SQL with parameters, or a declarative change of one Store row. Each version is published to a Gateway and waits for an administrator's approval there.";
    public bool Buildable => false;
    public string? GitIgnore => null;
    public bool Produces => true;

    public IReadOnlyList<ProjectPublishRoute> Publishes { get; } =
        [ProjectPublishRoute.GatewayDefinition(ActionDefinition.Kind, "Each action staged on a Gateway as a new version, which an administrator approves before it can be made active in a channel.")];

    public IReadOnlyList<ProjectFileSchema> FileSchemas { get; } = [new(Folder + "/*.yaml", SchemaId, "action")];

    public IReadOnlyDictionary<string, string> Schemas { get; } = new Dictionary<string, string> { [SchemaId] = ActionDefinitionLoader.Schema() };

    /// <summary>
    /// The files of a version of <paramref name="action"/>, as the version names them: the body, and the lock file of a C# body that names packages (<paramref name="namesPackages"/>); none for a declarative action.
    /// </summary>
    public static IEnumerable<string> FilesOf(ActionDefinition action, bool namesPackages)
    {
        if (action.Code is not { } code) yield break;
        yield return action.Name + code.Extension;
        if (code.Language == ScriptLanguage.CSharp && namesPackages) yield return action.Name + ScriptFiles.LockExtension;
    }

    public IReadOnlyList<ProjectKindFile> Template(string id, string? title)
    {
        var manifest = $"""
            action: 1
            name: lookup-order
            title: Look up an order
            description: Gives the status of one order.
            parameters:
              - name: order_id
                type: number
                required: true
                description: The order's number.
            output:
              - name: status
                type: text
            code:
              language: sql
              effect: target-read-only
              connection: orders
            """.Replace("\r\n", "\n") + "\n";
        const string body = "SELECT status FROM sales.orders WHERE order_id = @order_id\n";
        var readme = $"# {title ?? id}\n\nActions that apps and agents call. One file per action in `{Folder}/` (`<name>.yaml`), with a code action's body beside it (`<name>.sql` or `<name>.csx`).\nA code action will reach a database only through the connection slot it names, which each channel will bind.\n";
        return [new($"{Folder}/lookup-order.yaml", Utf8.GetBytes(manifest)), new($"{Folder}/lookup-order.sql", Utf8.GetBytes(body)), new("README.md", Utf8.GetBytes(readme))];
    }

    public Task<IReadOnlyList<ProjectDiagnostic>> CheckAsync(string root, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ProjectDiagnostic>>([.. Read(root).Diagnostics]);

    public Task<ProjectArtifact> ProduceAsync(string root, string projectId, string outputFolder, CancellationToken cancellationToken)
    {
        var read = Read(root);
        if (read.Diagnostics.Any(d => d.IsError)) return Task.FromResult(new ProjectArtifact(false, "The draft has errors; fix them before it is built.", [.. read.Diagnostics.Where(d => d.IsError)]));
        var written = new List<(string Name, string Text, List<ProjectKindFile> Files)>();
        foreach (var (action, text) in read.Actions)
        {
            var files = new List<ProjectKindFile>();
            if (action.Code is { } code)
            {
                var body = File.ReadAllBytes(Path.Combine(root, Folder, action.Name + code.Extension));
                files.Add(new(action.Name + code.Extension, body));
                if (code.Language == ScriptLanguage.CSharp)
                {
                    var lockName = action.Name + ScriptFiles.LockExtension;
                    var pins = packages.Pin(Utf8.GetString(body), Path.Combine(root, Folder, lockName), $"{Folder}/{lockName}");
                    if (pins.Problem is { } problem)
                        return Task.FromResult(new ProjectArtifact(false, problem, [new("error", PackagesProblem, problem, $"{Folder}/{action.Name}{code.Extension}")]));
                    if (pins.Lock is { } lockText) files.Add(new(lockName, Utf8.GetBytes(lockText)));
                }
            }

            written.Add((action.Name, text, files));
        }

        foreach (var (name, text, files) in written) ProjectDefinitionFolder.Write(outputFolder, name, text, files);
        var names = written.Select(a => a.Name).ToList();
        return Task.FromResult(new ProjectArtifact(true, $"{names.Count} action(s): {string.Join(", ", names)}.", [], new Dictionary<string, string> { ["actions"] = string.Join(",", names) }));
    }

    private sealed record Draft(IReadOnlyList<(ActionDefinition Action, string Text)> Actions, IReadOnlyList<ProjectDiagnostic> Diagnostics);

    // every action of the draft read with the reader a Gateway uses, and what is wrong around them: a file named other than its action, a body that is missing, a body no action names
    private Draft Read(string root)
    {
        var found = new List<ProjectDiagnostic>();
        var actions = new List<(ActionDefinition, string)>();
        var folder = Path.Combine(root, Folder);
        var files = Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToList() : [];
        var manifests = files.Where(f => f.EndsWith(".yaml", StringComparison.Ordinal)).ToList();
        if (manifests.Count == 0) found.Add(new("error", NoAction, $"This draft has no action: a project of actions keeps one file per action in {Folder}/ (<name>.yaml)."));
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in manifests)
        {
            var relative = Folder + "/" + name;
            string text;
            try { text = File.ReadAllText(Path.Combine(folder, name), Utf8); }
            // recovery: a file that cannot be read is a finding of the check, with the reason, and the other actions are still read
            catch (Exception ex) when (ex is IOException or DecoderFallbackException) { found.Add(new("error", ActionDefinitionLoader.BadAction, $"{relative} cannot be read: {ex.Message}", relative)); continue; }
            var loaded = ActionDefinitionLoader.Load(text, relative);
            found.AddRange(loaded.Diagnostics.Select(d => Of(d, relative)));
            if (loaded.Definition is not { } action) continue;
            var stem = name[..^".yaml".Length];
            if (action.Name != stem) { found.Add(new("error", ActionDefinitionLoader.BadAction, $"The action is called `{action.Name}` and its file `{name}`: name the file `{action.Name}.yaml`.", relative, 1)); continue; }
            // the lock of a script that names no package is not part of the action, so it stays a stray
            var bodyFile = action.Code is null ? null : Path.Combine(folder, action.Name + action.Code.Extension);
            var read = action.Code?.Language == ScriptLanguage.CSharp && File.Exists(bodyFile) ? packages.Read(File.ReadAllText(bodyFile, Utf8)) : default;
            if (read.Problem is { } wrong) found.Add(new("error", PackagesProblem, wrong, $"{Folder}/{action.Name}{action.Code!.Extension}"));
            foreach (var file in FilesOf(action, read.NamesPackages)) named.Add(file);
            if (action.Code is { } code && !files.Contains(action.Name + code.Extension))
            {
                found.Add(new("error", MissingBody, $"The action `{action.Name}` is written in {(code.Language == ScriptLanguage.CSharp ? "C#" : "SQL")} and its body `{Folder}/{action.Name}{code.Extension}` is not in the draft.", relative, 1));
                continue;
            }
            if (action.Code is not null && File.ReadAllText(Path.Combine(folder, action.Name + action.Code.Extension), Utf8).Trim().Length == 0)
            {
                found.Add(new("error", MissingBody, $"The body `{Folder}/{action.Name}{action.Code.Extension}` is empty.", Folder + "/" + action.Name + action.Code.Extension));
                continue;
            }
            actions.Add((action, text));
        }
        foreach (var stray in files.Where(f => !f.EndsWith(".yaml", StringComparison.Ordinal) && !named.Contains(f) && (f.EndsWith(ScriptFiles.CSharpExtension, StringComparison.Ordinal) || f.EndsWith(ScriptFiles.SqlExtension, StringComparison.Ordinal) || f.EndsWith(ScriptFiles.LockExtension, StringComparison.Ordinal))))
            found.Add(new("warning", StrayFile, $"No action names `{stray}`, so it is not published.", Folder + "/" + stray));
        return new(actions, found);
    }

    private static ProjectDiagnostic Of(ConfigDiagnostic d, string file) =>
        new(d.Severity switch { ConfigSeverity.Error => "error", ConfigSeverity.Warning => "warning", _ => "info" }, d.Code, d.Message, file, d.Line > 0 ? d.Line : null);
}
