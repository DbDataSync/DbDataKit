using DbDataKit.State;
using System.Text;
using DbDataKit.Authoring;
using DbDataKit.Runner;
using DbDataKit.Runner.Packaging;

namespace DbDataKit.Authoring.Server;

/// <summary>How this server builds an integration: where it finds NuGet packages and keeps them, and the handler their downloads go through.</summary>
/// <param name="Sources">NuGet v3 index addresses or folders in the global-packages layout (an offline feed); empty: nuget.org.</param>
/// <param name="Cache">Where downloaded packages are kept, under the server's directory.</param>
/// <param name="NuGetHandler">Makes the handler a download goes through: the server's outbound gate's, so it follows the server's outbound list; null: NuGet's own.</param>
/// <param name="Platform">The platform the Runners run on (<c>linux-x64</c> or <c>win-x64</c>), which a package with native libraries is built for; null: the platform of the machine this server runs on.</param>
/// <param name="DownloadHandler">Makes the handler a dependency of a project's <c>downloaded-dependencies.yaml</c> is downloaded through: the server's outbound gate's; null: a direct connection.</param>
public sealed record IntegrationBuildSettings(IReadOnlyList<string> Sources, string Cache, Func<HttpMessageHandler>? NuGetHandler = null, string? Platform = null, Func<HttpMessageHandler>? DownloadHandler = null)
{
    /// <summary>The options of one build: offline is never forced, a package's pin is written by the first build of a draft (the lock is a file of the draft, committed with it).</summary>
    internal PackageBuildOptions Options(bool writeLock, IReadOnlyList<string>? testLibraries = null, string? platform = null) => new()
    {
        TestLibraries = testLibraries ?? [],
        CacheDirectory = Cache,
        Sources = Sources.Count == 0 ? new PackageBuildOptions { CacheDirectory = Cache }.Sources : [.. Sources.Select(s => new DbDataKit.Scripting.PackageSource(s))],
        WriteLock = writeLock,
        HttpHandler = NuGetHandler,
        DownloadHandler = DownloadHandler,
        Platform = platform ?? Platform,
    };
}

/// <summary>
/// The <c>integration</c> kind (plan 27a IX20, docs/integrations.md): an integration for the Runner authored as files in a git workspace, in one of two shapes. <b>csx</b>: <c>package.yaml</c> (the <c>package/1</c> manifest), the job classes in
/// <c>src/*.csx</c> with <c>#r "nuget: Id, 1.2.3"</c> lines, test scripts in <c>tests/*.csx</c>. <b>Compiled</b>: a <c>.csproj</c> in the root or in <c>src/</c> with its <c>.cs</c> files. Both are checked and built in this process with the
/// shared package build (<see cref="CsxPackageBuilder"/>), which restores the packages through the server's outbound gate and compiles with Roslyn, and runs none of the author's code: no program is started, nothing built is loaded.
/// The draft is checked into a scratch folder and nothing of it is kept; a build writes the package (<c>package.yaml</c> and <c>files/</c>) that is published to a Runner with the existing publish path. The tests are not run here:
/// they run the author's code, which this server does not (Design: docs/integrations.md#through-the-workspace).
/// </summary>
public sealed class IntegrationProjectKind(IntegrationBuildSettings settings) : IProjectKind
{
    /// <summary>What the panel and a build say about the tests: they are not run on this server.</summary>
    public const string TestsRunApart = "A build runs none of the tests: Run tests runs them in the Workspace's sandbox.";

    public string Name => ProjectKindNames.Integration;
    public string Title => "Integration";
    public string Description => "Code that moves data between the suite and an outside system, run by a Runner on a schedule or a trigger: a manifest of tasks and the job classes (C# files with NuGet references, or a .NET project's .cs files), with tests. Built here with no SDK; published to a Runner as a package.";
    public bool Buildable => false;
    public string? GitIgnore => "bin/\nobj/\n.build/\n";

    public IReadOnlyList<ProjectPublishRoute> Publishes { get; } =
        [new("runner", "package", "The integration as a package: its manifest and built assemblies, staged on a channel of a Runner, which runs its tasks from the connections bound there.")];

    public bool Produces => true;

    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>The starting points beside the plain one (plan 27a IX21). They generate ordinary code, which the author then owns: there is no engine behind a template and nothing keeps a project tied to it.</summary>
    public IReadOnlyList<ProjectTemplate> Templates { get; } =
    [
        new("rest-api-to-staging", "Pull pages from a REST API into a staging table", "A task that reads an API page by page (cursor paging, retries, a rate limit) and lands each page in a staging table once, with the API's answers recorded for tests that need no network."),
        new("csv-files-from-share", "Pick up CSV files from a share", "A task that picks up the finished CSV files of a folder, lands their rows in a staging table once per content and moves them aside, with a fake share for tests that need no share."),
    ];

    public IReadOnlyList<ProjectKindFile> Template(string id, string? title, string? template)
    {
        if (template is null) return Template(id, title);
        if (Templates.All(t => t.Name != template)) throw new ArgumentException($"The integration kind has no template called '{template}'.", nameof(template));
        return IntegrationTemplates.Files(template, id, title);
    }

    public IReadOnlyList<ProjectKindFile> Template(string id, string? title)
    {
        var package = PackageArtifacts.NameOf(id);
        static ProjectKindFile File(string path, string text) => new(path, Utf8.GetBytes(text.Replace("\r\n", "\n")));
        var manifest = string.Join("\n",
            "schema: package/1", $"name: {package}", $"launch: {{ kind: assembly, assembly: bin/{package}.dll }}",
            "built_against: { dotnet: \"10.0\", jobs: \"1\", protocol: dbdatakit.runner.v1 }",
            "tasks:", "  - name: hello", "    entry: { type: Integration.Hello }", "    triggers:", "      - manual: true", "");
        var job = string.Join("\n",
            "// One job class per task of package.yaml: [RunnerTask(\"<task name>\")] on a class of RunnerJob<TInput, TProgress, TSlots>.",
            "// Packages: #r \"nuget: Id, 1.2.3\" (an exact version) at the top of a file; the first build pins them in package.lock.",
            "namespace Integration;", "",
            "public static class HelloCounters { public static readonly Counter Greetings = new(\"greetings\"); }", "",
            "[RunnerTask(\"hello\")]", "public sealed class Hello : RunnerJob<NoInput, NoProgress, NoSlots>", "{",
            "    protected override Task RunAsync(CancellationToken ct)", "    {", "        Count(HelloCounters.Greetings, 1);", "        return Task.CompletedTask;", "    }", "}", "");
        var test = string.Join("\n",
            "// A test is a script: it passes when it finishes and fails when it throws. True, Equal and Fail are in scope; Project is this folder.",
            "var sim = new RunSimulator<Integration.Hello>();", "await sim.RunAsync();",
            "True(sim.Outcome == DbDataKit.Monitoring.RunOutcome.Succeeded, \"the run did not succeed\");",
            "Equal(1L, sim.Counted(Integration.HelloCounters.Greetings));", "sim.Dispose();", "");
        var readme = $"# {title ?? id}\n\nAn integration for the Runner. `package.yaml` lists the tasks (schedule, triggers, inputs, connection slots, limits), `src/` holds the job classes, `tests/` the tests.\n"
            + "Secrets are never in a file: a connection slot is bound to a connection on the Runner, and a connection names its secret by reference (`dbdatakit:<service>:<kind>:<name>`).\n"
            + "Check, build, run the tests (in the Workspace's sandbox) and publish from the Workspace; `docs/integrations.md` of the suite has the whole picture.\n";
        return [File("package.yaml", manifest), File("src/hello.csx", job), File("tests/hello.csx", test), File("README.md", readme)];
    }

    public async Task<IReadOnlyList<ProjectDiagnostic>> CheckAsync(string root, CancellationToken cancellationToken)
    {
        var found = new List<ProjectDiagnostic>();
        if (!System.IO.File.Exists(Path.Combine(root, "package.yaml"))) { found.Add(new("error", "DBD-WS-INTEGRATION-MANIFEST", "package.yaml is missing: an integration is a package/1 manifest and its code.", "package.yaml")); return found; }
        if (IntegrationProject.Detect(root) is null) { found.Add(NoCode); return found; }
        var scratch = Path.Combine(Path.GetTempPath(), "ddw-int-check-" + Guid.NewGuid().ToString("N"));
        try
        {
            var result = await BuildAsync(root, scratch, writeLock: false, cancellationToken);
            found.AddRange(result.Diagnostics.Where(d => d.Severity != "info").Select(Finding));
            if (!result.Succeeded && !found.Any(f => f.IsError)) found.Add(new("error", "DBD-WS-INTEGRATION-FAILED", result.Message));
        }
        finally { Cleanup(scratch); }
        return found;
    }

    public async Task<ProjectArtifact> ProduceAsync(string root, string projectId, string outputFolder, CancellationToken cancellationToken)
    {
        var package = PackageArtifacts.NameOf(projectId);
        var language = IntegrationProject.Detect(root);
        if (language is null) return new(false, "The project has no code.", [NoCode]);
        var built = await BuildAsync(root, outputFolder, writeLock: true, cancellationToken);
        var diagnostics = built.Diagnostics.Select(Finding).ToList();
        if (!built.Succeeded)
        {
            if (!diagnostics.Any(d => d.IsError)) diagnostics.Add(new("error", "DBD-WS-INTEGRATION-FAILED", built.Message));
            return new(false, built.Message, diagnostics);
        }
        var tasks = built.Tasks ?? [];
        var files = built.Files?.Count ?? 0;
        var info = new Dictionary<string, string>
        {
            ["package"] = package, ["tasks"] = string.Join(", ", tasks), ["files"] = files.ToString(System.Globalization.CultureInfo.InvariantCulture), ["tests"] = TestsRunApart,
            ["language"] = language == IntegrationLanguage.Csx ? "csx" : "compiled",
        };
        return new(true, $"The package {package}: {tasks.Count} task(s), {files} file(s).", diagnostics, info);
    }

    private static readonly ProjectDiagnostic NoCode = new("error", "DBD-WS-INTEGRATION-NOCODE", "The project has no code: put the job classes in src/*.csx (C# files), or a .csproj and its .cs files in src/ for a compiled project.", "src/");

    private Task<PackageBuildResult> BuildAsync(string root, string outputFolder, bool writeLock, CancellationToken cancellationToken) =>
        IntegrationProject.ProjectFile(root) is { } project
            ? CsxPackageBuilder.BuildCompiledAsync(root, project, outputFolder, settings.Options(writeLock), cancellationToken)
            : CsxPackageBuilder.BuildAsync(root, outputFolder, settings.Options(writeLock), cancellationToken);

    private static ProjectDiagnostic Finding(BuildDiagnostic d) => new(d.Severity, d.Code, d.Message, d.File, d.Line);

    private static void Cleanup(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (IOException) { /* a scratch folder in the temp area */ }
    }
}
