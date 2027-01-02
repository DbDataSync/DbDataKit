using DbDataKit.State;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DbDataKit.Authoring;
using DbDataKit.Sql.Polyglot;

namespace DbDataKit.Authoring.Server;

/// <summary>
/// The <c>build</c> kind (plan 33 SC20c): a Build project, the models, sample queries, tests and connections of Build, authored as files in a git workspace. A new project starts as Build's own <c>starter</c> template, and a draft is
/// checked by Build's own check (<c>project show metadata</c>), which loads and validates the whole project offline and writes nothing; its diagnostics (<c>DDB-</c> codes with file and line) are the ones Build's own screens show.
/// It is checked, not built: what it produces is published (SC20d, SC20e). Build's engine runs in this process (<see cref="IBuildEngine"/>); a host without it answers that it cannot work on a Build project.
/// </summary>
public sealed partial class BuildProjectKind(IBuildEngine? engine, TimeSpan? timeLimit = null) : IProjectKind, IDraftCompiler
{
    public const string Missing = "This server cannot work on a Build project: it was started without Build's engine.";

    /// <summary>How long one call of the engine may run when the host sets no limit of its own.</summary>
    public static readonly TimeSpan DefaultTimeLimit = TimeSpan.FromSeconds(120);

    /// <summary>The exit code of a call that ran past the time limit, the one a shell gives a command <c>timeout</c> stopped.</summary>
    public const int TookTooLong = 124;

    private readonly TimeSpan callLimit = timeLimit ?? DefaultTimeLimit;

    /// <summary>
    /// Runs one call of the engine off the request's thread; a host without the engine is refused with <see cref="Missing"/>. The call gets a token that is cancelled at the time limit, and the engine checks it between its steps.
    /// At the limit the request is answered at once, with exit <see cref="TookTooLong"/> and a sentence that says so, whether or not the engine has reached its next step yet; a call the request itself cancels (the person
    /// went away, the server is stopping) is cancelled as any other request.
    /// </summary>
    private async Task<BuildAnswer> RunAsync(Func<IBuildEngine, CancellationToken, BuildAnswer> call, CancellationToken cancellationToken)
    {
        if (engine is null) throw new ProjectKindUnavailableException(Missing);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(callLimit);
        var running = Task.Run(() => call(engine, timer.Token), timer.Token);
        try { return await running.WaitAsync(timer.Token); }
        // an engine that cannot load its SQL library is unavailable here: the caller is told which library and how to get it, not only that the request failed
        catch (PolyglotLibraryMissingException ex) { throw new ProjectKindUnavailableException(ex.Message, ex); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // the engine's thread ends at its next step; what it throws then is observed here, so it is never an unobserved task exception
            _ = running.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return TimedOut(callLimit);
        }
    }

    /// <summary>
    /// The draft's metadata and model tests (<c>project tests run</c>): offline, on an in-memory DuckDB with no access to files or the network, so no target is contacted and nothing is written.
    /// </summary>
    public async Task<BuildAnswer> RunTestsAsync(string root, CancellationToken cancellationToken) =>
        await RunAsync((e, stop) => e.RunTests(root, [], [], kind: null, limit: null, strict: false, stop), cancellationToken).ConfigureAwait(false);

    /// <summary>Build's support matrix for the engines of the draft's connections. It reads the project's configuration and Build's own catalog, so it needs no time limit.</summary>
    public BuildSupportMatrix SupportMatrix(string root) => (engine ?? throw new ProjectKindUnavailableException(Missing)).SupportMatrix(root);

    /// <summary>The logical types of the columns a query on a connection of the draft answers. Like the matrix, it reads only the configuration.</summary>
    public IReadOnlyList<BuildColumnType> ColumnTypes(string root, string connection, IReadOnlyList<BuildColumn> columns) =>
        (engine ?? throw new ProjectKindUnavailableException(Missing)).ColumnTypes(root, connection, columns);

    /// <summary>The answer of a call that ran past <paramref name="limit"/>: what <see cref="BuildAnswers.Said"/> reads, in the document every call answers with.</summary>
    internal static BuildAnswer TimedOut(TimeSpan limit) =>
        new(TookTooLong, JsonSerializer.Serialize(new { errors = new[] { $"Build took too long: the call ran past this server's limit of {limit.TotalSeconds:0} seconds and was stopped." } }));

    public string Name => ProjectKindNames.Build;
    public string Title => "Build project";
    public string Description => "Models, sample queries, tests and connections of Build: tables and views built from DuckDB-dialect SQL. Checked with Build's own validators; published to a Runner as a package and to a Gateway as models.";
    public bool Buildable => false;
    public string? GitIgnore => null;       // the template carries its own .gitignore

    // the package of refresh plans goes to a Runner (SC20d); the compiled semantic models go to a Gateway (SC20e) over data sources the Gateway already has: a data source carries a login, the Workspace holds none, so no data source is made from here
    public IReadOnlyList<ProjectPublishRoute> Publishes { get; } =
        [new("runner", "package", "The project's refresh plans (the committed rendered/ files) as a definition package: one task per plan with its schedule and connection slots, staged on a channel of a Runner."),
         new("runner", OperationsRoute, "The project's person-driven writes (apply a plan, acknowledge a block, sample data, seeds, init, publish, key map repair) as a package of manual tasks, deployed with the refresh package to the same channel."),
         new("gateway", DefinitionKindNames.SemanticModel, "The project's compiled semantic models (semantic/), published to a Gateway over the data sources it already has under the connections' names. No login is sent: the Workspace holds none.")];

    public bool Produces => true;

    /// <summary>What the operations package of a build is to a Runner: a second package beside the refresh package, in <c>artifact/operations/</c>, deployed with it.</summary>
    public const string OperationsRoute = DbDataKit.Deploy.BuildContents.OperationsPackage;

    /// <summary>
    /// The package of Build's <c>project publish --to runner --out</c> (plan 28c E07): the committed files of the project, nothing compiled, nothing sent. A project with no <c>rendered/</c> plan, or one whose plan is refused (a bad cron, a file that
    /// changed after the plan hashed it) answers with Build's own words, which name the file.
    /// </summary>
    public async Task<ProjectArtifact> ProduceAsync(string root, string projectId, string outputFolder, CancellationToken cancellationToken)
    {
        // each thing the project has is made, and each that is made must succeed: the package of the committed plans (rendered/) for a Runner, the models (semantic/) for a Gateway (SC20e); a project with neither gets the package's own words
        var hasModels = Directory.Exists(Path.Combine(root, "semantic")) && Directory.EnumerateFiles(Path.Combine(root, "semantic"), "*.yml", SearchOption.AllDirectories).Any();
        var hasPlans = Directory.Exists(Path.Combine(root, "rendered"));
        ProjectArtifact? package = null, models = null;
        ProjectArtifact? operations = null;
        if (hasPlans || !hasModels) package = await ProducePackageAsync(root, projectId, outputFolder, cancellationToken);
        // the person-driven writes go with the refresh package they act on: the same connections, deployed to the same channel
        if (package is { Succeeded: true }) operations = await ProduceOperationsAsync(root, package.Info!["package"], Path.Combine(outputFolder, DbDataKit.Deploy.BuildContents.OperationsFolder), cancellationToken);
        if (hasModels && package is not { Succeeded: false } && operations is not { Succeeded: false }) models = await ProduceModelsAsync(root, PackageArtifacts.NameOf(projectId), Path.Combine(outputFolder, "gateway"), cancellationToken);
        if (package is { Succeeded: false }) return package;
        if (operations is { Succeeded: false }) return operations;
        if (models is { Succeeded: false }) return models;
        var info = new Dictionary<string, string>();
        foreach (var part in new[] { package, models })
            if (part?.Info is not null) foreach (var (k, v) in part.Info) info[k] = v;
        if (operations?.Info is { } ops)
        {
            info["operations_package"] = ops["package"];
            info["operations_tasks"] = ops["tasks"];
        }
        return new(true, string.Join(" ", new[] { package?.Message, operations?.Message, models?.Message }.Where(m => m is not null)), [], info);
    }

    /// <summary>The models a Gateway publish sends (Build's <c>project publish --to gateway --out</c>, SC20e): no database login is read, nothing is sent.</summary>
    private async Task<ProjectArtifact> ProduceModelsAsync(string root, string project, string folder, CancellationToken cancellationToken)
    {
        BuildAnswer result;
        try { result = await RunAsync((e, stop) => e.ModelsForGateway(root, folder, stop), cancellationToken); }
        catch (ProjectKindUnavailableException ex) { return new(false, ex.Message, [new("error", "DBD-WS-BUILD-MISSING", ex.Message)]); }
        if (result.Exit != 0)
        {
            var message = BuildAnswers.Said(result);
            return new(false, message, [new("error", "DBD-WS-BUILD-PUBLISH", message)]);
        }
        if (!File.Exists(Path.Combine(folder, "gateway.json")))
            return new(false, "The program said it wrote the models but gateway.json is not there.", [new("error", "DBD-WS-PACKAGE", "The program said it wrote the models but gateway.json is not there.")]);
        var models = new List<string>();
        var dataSources = new List<string>();
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "gateway.json")));
            if (document.RootElement.TryGetProperty("models", out var m) && m.ValueKind == JsonValueKind.Array)
                models.AddRange(m.EnumerateArray().Select(x => x.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "").Where(x => x.Length > 0));
            if (document.RootElement.TryGetProperty("data_sources", out var d) && d.ValueKind == JsonValueKind.Array)
                dataSources.AddRange(d.EnumerateArray().Select(x => x.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "").Where(x => x.Length > 0));
        }
        catch (JsonException) { return new(false, "gateway.json of the models is not a document.", [new("error", "DBD-WS-PACKAGE", "gateway.json of the models is not a document.")]); }
        // the dashboards and reports of the project (plan 33 SC20n) travel with the models they query: copied as the draft has them into views/, published after the models
        var views = CopyViews(root, folder, project);
        // each model's node of the dependency graph, sent with its version (docs/lineage.md, "Nodes of what a Gateway serves")
        var notes = new List<string>();
        DbDataKit.Deploy.GatewayBuildNodes.WriteModels(folder, project, notes);
        var info = new Dictionary<string, string> { ["models"] = string.Join(", ", models), ["data_sources"] = string.Join(", ", dataSources) };
        if (notes.Count > 0) info["lineage"] = string.Join(" ", notes);
        if (views.Count > 0) info["views"] = string.Join(", ", views);
        return new(true, $"The models: {string.Join(", ", models)}." + (views.Count > 0 ? $" The views: {string.Join(", ", views)}." : ""), [], info);
    }

    /// <summary>The folders of a project's dashboards and reports, as the Views tab and Build's `dashboard`/`report` commands keep them.</summary>
    public static IReadOnlyList<(string Folder, string Kind)> ViewFolders => DbDataKit.Deploy.BuildContents.ViewFolders;

    /// <summary>
    /// Copies <c>dashboards/*.yaml</c> and <c>reports/*.yaml</c> of the draft into <c>views/</c> of the models' folder, each with its node in <paramref name="project"/> (<see cref="DbDataKit.Deploy.GatewayBuildNodes"/>);
    /// returns them as <c>kind:name</c>.
    /// </summary>
    internal static List<string> CopyViews(string root, string folder, string project)
    {
        var copied = new List<string>();
        foreach (var (name, kind) in ViewFolders)
        {
            var source = Path.Combine(root, name);
            if (!Directory.Exists(source)) continue;
            foreach (var file in Directory.EnumerateFiles(source).Where(f => Path.GetExtension(f) is ".yaml" or ".yml").Order(StringComparer.Ordinal))
            {
                var target = Path.Combine(folder, "views", name, Path.GetFileName(file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
                DbDataKit.Deploy.GatewayBuildNodes.WritePage(folder, project, Path.GetFileNameWithoutExtension(file), File.ReadAllText(file));
                copied.Add($"{kind}:{Path.GetFileNameWithoutExtension(file)}");
            }
        }
        return copied;
    }

    private async Task<ProjectArtifact> ProducePackageAsync(string root, string projectId, string outputFolder, CancellationToken cancellationToken)
    {
        var package = PackageArtifacts.NameOf(projectId);
        BuildAnswer result;
        try { result = await RunAsync((e, stop) => e.PackageForRunner(root, outputFolder, package, stop), cancellationToken); }
        catch (ProjectKindUnavailableException ex) { return new(false, ex.Message, [new("error", "DBD-WS-BUILD-MISSING", ex.Message)]); }
        if (result.Exit != 0)
        {
            var message = BuildAnswers.Said(result);
            return new(false, message, [new("error", "DBD-WS-BUILD-PUBLISH", message)]);
        }
        return PackageArtifacts.FromOutput(package, outputFolder, result.Document, "tasks");
    }

    /// <summary>The package of the project's person-driven writes, named after the refresh package <paramref name="package"/>, in <paramref name="folder"/>; a refusal answers Build's own words.</summary>
    private async Task<ProjectArtifact> ProduceOperationsAsync(string root, string package, string folder, CancellationToken cancellationToken)
    {
        BuildAnswer result;
        try { result = await RunAsync((e, stop) => e.OperationsPackageForRunner(root, folder, package, stop), cancellationToken); }
        catch (ProjectKindUnavailableException ex)
        {
            // recovery: a host without Build's engine answers the build with that sentence, as the refresh package does
            return new(false, ex.Message, [new("error", "DBD-WS-BUILD-MISSING", ex.Message)]);
        }
        if (result.Exit != 0)
        {
            var message = "The operations package: " + BuildAnswers.Said(result);
            return new(false, message, [new("error", "DBD-WS-BUILD-PUBLISH", message)]);
        }
        var made = PackageArtifacts.FromOutput(PackageNameOf(result.Document) ?? package, folder, result.Document, "tasks");
        return made.Succeeded ? made with { Message = "The operations " + made.Message[4..] } : made;
    }

    /// <summary>The name of the package a publish wrote, as its document says (<c>package</c>); null when it does not say.</summary>
    private static string? PackageNameOf(string document)
    {
        try
        {
            using var parsed = JsonDocument.Parse(document);
            var at = parsed.RootElement;
            if (at.ValueKind == JsonValueKind.Object && at.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object) at = data;
            return at.ValueKind == JsonValueKind.Object && at.TryGetProperty("package", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null;
        }
        catch (JsonException)
        {
            // recovery: the package is on disk; its name in the document is a convenience, and the caller names it without
            return null;
        }
    }

    private static readonly UTF8Encoding Utf8 = new(false, true);

    public IReadOnlyList<ProjectKindFile> Template(string id, string? title)
    {
        var folder = Path.Combine(Path.GetTempPath(), "ddw-build-template-" + Guid.NewGuid().ToString("N"));
        try
        {
            if (engine is null) throw new ProjectKindUnavailableException(Missing);
            BuildAnswer made;
            using (var timer = new CancellationTokenSource(callLimit))
            {
                try { made = engine.Create("starter", folder, timer.Token); }
                catch (OperationCanceledException ex) { throw new ProjectKindUnavailableException(BuildAnswers.Said(TimedOut(callLimit)), ex); }
            }
            if (made.Exit != 0 || !Directory.Exists(folder)) throw new ProjectKindUnavailableException($"Build could not make the starter project (exit {made.Exit}): {BuildAnswers.Said(made)}");
            var files = new List<ProjectKindFile>();
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var relative = Path.GetRelativePath(folder, file).Replace('\\', '/');
                var bytes = File.ReadAllBytes(file);
                if (relative == "dbdatabuild.yml" && title is { Length: > 0 })
                    bytes = Utf8.GetBytes(Regex.Replace(Utf8.GetString(bytes), "(?m)^title:.*$", "title: " + JsonSerializer.Serialize(title), RegexOptions.None, TimeSpan.FromSeconds(2)));
                files.Add(new ProjectKindFile(relative, bytes));
            }
            return files;
        }
        finally
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    public async Task<IReadOnlyList<ProjectDiagnostic>> CheckAsync(string root, CancellationToken cancellationToken)
    {
        if (engine is null) return [new("error", "DBD-WS-BUILD-MISSING", Missing)];
        BuildAnswer result;
        try { result = await RunAsync((e, stop) => e.Check(root, stop), cancellationToken); }
        catch (ProjectKindUnavailableException ex) { return [new("error", "DBD-WS-BUILD-MISSING", ex.Message)]; }
        try
        {
            using var document = JsonDocument.Parse(result.Document);
            var found = ReadDiagnostics(document.RootElement);
            // an exit with findings is 1; anything else that is not 0 and left no diagnostic is the tool failing, which is said, never passed over
            if (result.Exit is not (0 or 1) && !found.Any(f => f.IsError))
                found.Add(new("error", "DBD-WS-BUILD-FAILED", $"Build stopped with exit code {result.Exit}: {BuildAnswers.Said(result)}"));
            return found;
        }
        catch (JsonException)
        {
            return [new("error", "DBD-WS-BUILD-FAILED", $"Build did not answer with a document (exit code {result.Exit}).")];
        }
    }

    /// <summary>The findings of a document of Build's commands (<c>diagnostics</c>, each with a code, severity, title, what was found, where and a fix), in the shape every kind answers.</summary>
    internal static List<ProjectDiagnostic> ReadDiagnostics(JsonElement root)
    {
        var found = new List<ProjectDiagnostic>();
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("diagnostics", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var d in list.EnumerateArray())
            {
                var severity = Text(d, "severity") is "note" ? "info" : Text(d, "severity") ?? "error";
                var location = d.TryGetProperty("location", out var l) && l.ValueKind == JsonValueKind.Object ? l : default;
                var message = Text(d, "title") is { } title && Text(d, "found") is { Length: > 0 } what ? $"{title}: {what}" : Text(d, "title") ?? Text(d, "found") ?? "A finding without a message.";
                if (Text(d, "fix") is { Length: > 0 } fix) message += " " + fix;
                found.Add(new ProjectDiagnostic(severity, Text(d, "code") ?? "DDB-000", message, location.ValueKind == JsonValueKind.Object ? Text(location, "file") : null,
                    location.ValueKind == JsonValueKind.Object && location.TryGetProperty("line", out var line) && line.ValueKind == JsonValueKind.Number ? line.GetInt32() : null));
            }
        return found;
    }

    internal static string? Text(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
