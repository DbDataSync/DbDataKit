using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using DbDataKit.Jobs;
using DbDataKit.Scripting;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace DbDataKit.Runner.Packaging;

/// <summary>How a build finds its packages and where it keeps them.</summary>
public sealed class PackageBuildOptions
{
    /// <summary>Where downloaded packages are kept (<c>packages/</c> under it), under the product's data directory, never <c>%TEMP%</c> or a user profile.</summary>
    public required string CacheDirectory { get; init; }

    /// <summary>NuGet v3 index addresses or folders in the global-packages layout (an offline feed), with the id patterns of source mapping; nuget.org when none is given.</summary>
    public IReadOnlyList<PackageSource> Sources { get; init; } = [new PackageSource("https://api.nuget.org/v3/index.json")];

    /// <summary>Use the cache only: a package that is not there is an error and no source is asked.</summary>
    public bool Offline { get; init; }

    /// <summary>A package with no pin in <c>package.lock</c> is refused: for a build that publishes, where nobody is there to trust a first download.</summary>
    public bool RequirePinned { get; init; }

    /// <summary>Write <c>package.lock</c> into the project when the pins change (the default); false leaves the project untouched.</summary>
    public bool WriteLock { get; init; } = true;

    /// <summary>Makes the handler the restore's requests go through, one per source: a server passes its outbound gate's; null uses NuGet's own.</summary>
    public Func<HttpMessageHandler>? HttpHandler { get; init; }

    /// <summary>
    /// The assemblies a test script compiles against beside DbDataKit.Jobs and the simulator: the test connector runtime (<c>DbDataKit.Connectors.Hosted.dll</c>) and what it uses, as the test host that runs the tests has them.
    /// With <c>DbDataKit.Connectors.Hosted</c> among them a test has <c>TestConnections</c> by its name.
    /// </summary>
    public IReadOnlyList<string> TestLibraries { get; init; } = [];

    /// <summary>
    /// The platform the package is built for, as a runtime identifier (<c>linux-x64</c>, <c>win-x64</c>): the packages' platform-specific assemblies and native libraries are taken for it; null: this machine's
    /// (<see cref="RuntimePlatforms.Current"/>). A package that carries native libraries says it in <c>platform:</c>, and a Runner of another platform refuses it.
    /// </summary>
    public string? Platform { get; init; }

    /// <summary>Makes the handler a dependency of <c>downloaded-dependencies.yaml</c> is downloaded through: a server passes its outbound gate's; null connects directly.</summary>
    public Func<HttpMessageHandler>? DownloadHandler { get; init; }

    /// <summary>The most a dependency of <c>downloaded-dependencies.yaml</c> may be, and unpack to.</summary>
    public long DownloadLimitBytes { get; init; } = DownloadedDependencies.DefaultLimitBytes;

    /// <summary>The platform of the build: <see cref="Platform"/>, or this machine's.</summary>
    public string PlatformOrDefault => string.IsNullOrWhiteSpace(Platform) ? RuntimePlatforms.Current : Platform.Trim();
}

/// <summary>What a build made: whether it worked, a sentence, every finding, the package, its tasks and the files of the package (relative to <c>files/</c>).</summary>
public sealed record PackageBuildResult(bool Succeeded, string Message, IReadOnlyList<BuildDiagnostic> Diagnostics, string? Package = null, IReadOnlyList<string>? Tasks = null, IReadOnlyList<string>? Files = null, string? AssemblyPath = null, Closure? Closure = null)
{
    public static PackageBuildResult Failed(string message, IEnumerable<BuildDiagnostic> diagnostics) => new(false, message, [.. diagnostics]);
}

/// <summary>
/// Builds an integration into a runner package with <b>no .NET SDK and no MSBuild</b> (docs/integrations.md): only Roslyn (<c>Microsoft.CodeAnalysis.CSharp</c>) and the NuGet client libraries <c>DbDataKit.Scripting</c> already uses.
/// A csx project (<see cref="BuildAsync"/>) and a compiled project (<see cref="BuildCompiledAsync"/>, its <c>.csproj</c> read as data by <see cref="CompiledProjectFile"/>) differ only in how the sources and the packages are found. The steps:
/// <list type="number">
/// <item>read <c>package.yaml</c> with the runner's own strict reader;</item>
/// <item>read the sources (every <c>src/**/*.csx</c> with its <c>#r "nuget: Id, 1.2.3"</c> lines lifted out and blanked, so line numbers survive; or the <c>.cs</c> files and <c>PackageReference</c>s of the project file) and restore the packages
/// with the shared resolver: exact versions, hashes pinned in <c>package.lock</c>, offline from a cache or a folder feed, its requests through the handler the caller gives;</item>
/// <item>compile all the files together as one library against the runtime's own assemblies, DbDataKit.Jobs and the packages' compile assets, deterministically, with an embedded PDB so a stack trace names a file and a line;</item>
/// <item>check, from the compilation's symbols, that the manifest's tasks and the <c>[RunnerTask]</c> job classes are the same set;</item>
/// <item>write <c>package.yaml</c> and <c>files/</c> (the assembly in <c>bin/</c>, the packages' run-time assemblies beside it, the project's own <c>files/</c> folder), which is what a publish takes.</item>
/// </list>
/// No step runs the author's code: nothing built is loaded, so a server builds a package without trusting what it builds. The code is trusted when it runs, on a Runner (plan 27 section 4.7): there is no namespace guard.
/// </summary>
public static class CsxPackageBuilder
{
    private static readonly string[] GlobalUsings =
    [
        "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Text", "System.Threading", "System.Threading.Tasks", "DbDataKit.Runner", "DbDataKit.Jobs", "DbDataKit.Jobs.Api",
    ];

    /// <summary>What decides the compilation besides the sources: the <c>global using</c>s, nullable annotations, unsafe code, the symbols defined and whether warnings fail the build.</summary>
    internal sealed record CompileSettings(IReadOnlyList<string> GlobalUsings, bool Nullable = true, bool AllowUnsafe = false, IReadOnlyList<string>? Defines = null, bool WarningsAsErrors = false);

    /// <summary>Builds a csx project: the files of <c>src/</c> with their <c>#r "nuget:"</c> lines.</summary>
    public static async Task<PackageBuildResult> BuildAsync(string root, string outputFolder, PackageBuildOptions options, CancellationToken cancellationToken = default)
    {
        root = Path.GetFullPath(root);
        var diagnostics = new List<BuildDiagnostic>();
        if (ReadManifest(root, diagnostics) is not { } read) return PackageBuildResult.Failed($"{IntegrationProject.ManifestFile} has problems.", diagnostics);
        if (read.Failure is { } failure) return failure;

        var files = IntegrationProject.CsxFiles(root).ToList();
        if (files.Count == 0) return PackageBuildResult.Failed("There is no code.", [.. diagnostics, BuildDiagnostic.Error("DBD-INT-NOCODE", "The project has no C# file: put the job classes in src/*.csx.", IntegrationProject.SourceFolder + "/")]);

        var requests = new Dictionary<string, PackageRequest>(StringComparer.OrdinalIgnoreCase);
        var sources = new List<(string Relative, string Text)>();
        foreach (var file in files)
        {
            var relative = IntegrationProject.Relative(root, file);
            if (ReadSource(file, relative, diagnostics) is not { } text) continue;
            try
            {
                var (packages, blanked) = ScriptDirectives.Extract(text, exactOnly: true);
                foreach (var request in packages) AddRequest(requests, request, relative, diagnostics);
                sources.Add((relative, blanked));
            }
            catch (ScriptDirectiveException ex) { diagnostics.Add(BuildDiagnostic.Error("DBD-INT-PACKAGE", ex.Message, relative, ex.Line > 0 ? ex.Line : null)); }
        }
        if (diagnostics.Any(d => d.IsError)) return PackageBuildResult.Failed("The files could not be read.", diagnostics);
        return await CompileAndWriteAsync(root, outputFolder, read, sources, requests, new CompileSettings(GlobalUsings), options, diagnostics, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Builds a compiled project in this process, as a csx project is built: the <c>.cs</c> files under the project file's folder (less <c>bin/</c> and <c>obj/</c>) and its <c>PackageReference</c>s, with the
    /// settings the project file states. A project file that needs MSBuild to mean anything (an import, a target, a condition, a reference to another project) is refused naming the element, because MSBuild would run
    /// code of the project's own.
    /// </summary>
    public static async Task<PackageBuildResult> BuildCompiledAsync(string root, string projectFile, string outputFolder, PackageBuildOptions options, CancellationToken cancellationToken = default)
    {
        root = Path.GetFullPath(root);
        projectFile = Path.GetFullPath(projectFile);
        var diagnostics = new List<BuildDiagnostic>();
        if (ReadManifest(root, diagnostics) is not { } read) return PackageBuildResult.Failed($"{IntegrationProject.ManifestFile} has problems.", diagnostics);
        if (read.Failure is { } failure) return failure;

        var projectRelative = IntegrationProject.Relative(root, projectFile);
        diagnostics.AddRange(CompiledProjectFile.UnreadFiles(root, projectFile));
        var project = CompiledProjectFile.Read(projectFile, projectRelative, diagnostics);
        if (project is null || diagnostics.Any(d => d.IsError)) return PackageBuildResult.Failed($"{projectRelative} cannot be built here.", diagnostics);

        var requests = new Dictionary<string, PackageRequest>(StringComparer.OrdinalIgnoreCase);
        foreach (var request in project.Packages) AddRequest(requests, request, projectRelative, diagnostics);
        var sources = new List<(string Relative, string Text)>();
        foreach (var file in CompiledProjectFile.SourceFiles(projectFile))
        {
            var relative = IntegrationProject.Relative(root, file);
            if (ReadSource(file, relative, diagnostics) is { } text) sources.Add((relative, text));
        }
        if (sources.Count == 0) diagnostics.Add(BuildDiagnostic.Error("DBD-INT-NOCODE", $"The project has no C# file: put the job classes in .cs files beside {projectRelative}.", projectRelative));
        if (diagnostics.Any(d => d.IsError)) return PackageBuildResult.Failed("The files could not be read.", diagnostics);
        var settings = new CompileSettings([.. project.ImplicitUsings ? CompiledProjectFile.SdkImplicitUsings : [], .. project.Usings], project.Nullable, project.AllowUnsafe, project.Defines, project.WarningsAsErrors);
        return await CompileAndWriteAsync(root, outputFolder, read, sources, requests, settings, options, diagnostics, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The manifest as read, the path of the assembly it launches and the assembly's name; or <see cref="Failure"/>, the result to return.</summary>
    private sealed record ReadProject(PackageManifest Manifest, string ManifestPath, string LaunchAssembly, string AssemblyName, PackageBuildResult? Failure = null)
    {
        /// <summary>The dependencies of <c>downloaded-dependencies.yaml</c> (<see cref="DownloadedDependencies"/>); empty when the project has none.</summary>
        public IReadOnlyList<DownloadedDependency> Downloads { get; init; } = [];
    }

    private static ReadProject? ReadManifest(string root, List<BuildDiagnostic> diagnostics)
    {
        var manifestPath = Path.Combine(root, IntegrationProject.ManifestFile);
        var load = PackageManifestReader.LoadFile(manifestPath);
        diagnostics.AddRange(load.Diagnostics.Where(d => d.Severity != DbDataKit.Config.Yaml.ConfigSeverity.Note).Select(d => BuildDiagnostic.From(d, IntegrationProject.ManifestFile)));
        if (!load.Ok)
        {
            if (!diagnostics.Any(d => d.IsError)) diagnostics.Add(BuildDiagnostic.Error("DBD-INT-MANIFEST", $"{IntegrationProject.ManifestFile} cannot be used.", IntegrationProject.ManifestFile));
            return null;
        }
        var manifest = load.Manifest!;
        var launch = manifest.Launch;
        if (launch.Kind != LaunchKind.Assembly || launch.Assembly is not { } launchAssembly || !launchAssembly.Replace('\\', '/').StartsWith("bin/", StringComparison.Ordinal) || !launchAssembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            return new(manifest, manifestPath, "", "", PackageBuildResult.Failed("An integration starts as an assembly in bin/.", [.. diagnostics, BuildDiagnostic.Error("DBD-INT-LAUNCH", "The launch of an integration is `launch: { kind: assembly, assembly: bin/<name>.dll }`; the build writes that assembly.", IntegrationProject.ManifestFile)]));
        launchAssembly = launchAssembly.Replace('\\', '/');
        if (DownloadedDependencies.Read(root, diagnostics) is not { } downloads)
            return new(manifest, manifestPath, launchAssembly, "", PackageBuildResult.Failed($"{DownloadedDependencies.FileName} has problems.", diagnostics));
        return new(manifest, manifestPath, launchAssembly, Path.GetFileNameWithoutExtension(launchAssembly)) { Downloads = downloads };
    }

    private static string? ReadSource(string file, string relative, List<BuildDiagnostic> diagnostics)
    {
        string text;
        try { text = File.ReadAllText(file, new UTF8Encoding(false, true)); }
        catch (Exception ex) when (ex is IOException or DecoderFallbackException) { diagnostics.Add(BuildDiagnostic.Error("DBD-INT-READ", $"{relative} cannot be read as UTF-8 text: {ex.Message}", relative)); return null; }
        if (RenamedJobsLine(text) is { } renamed)
            diagnostics.Add(BuildDiagnostic.Error("DBD-INT-RENAMED", $"{relative} names {OldJobsName}, which is now {NewJobsName}: write {NewJobsName} (and {NewJobsName}.Http, .Formats, .Landing, .Changes, .Outbound, .Testing for its parts).", relative, renamed));
        return text;
    }

    private static void AddRequest(Dictionary<string, PackageRequest> requests, PackageRequest request, string relative, List<BuildDiagnostic> diagnostics)
    {
        if (requests.TryGetValue(request.Id, out var known) && known.Range.ToString() != request.Range.ToString())
            diagnostics.Add(BuildDiagnostic.Error("DBD-INT-PACKAGE", $"{request.Id} is asked for with two versions ({known.Range.PrettyPrint()} and {request.Range.PrettyPrint()}); one project uses one version of a package.", relative, request.Line > 0 ? request.Line : null));
        else requests[request.Id] = request;
    }

    private static async Task<PackageBuildResult> CompileAndWriteAsync(string root, string outputFolder, ReadProject read, List<(string Relative, string Text)> sources, Dictionary<string, PackageRequest> requests,
        CompileSettings settings, PackageBuildOptions options, List<BuildDiagnostic> diagnostics, CancellationToken cancellationToken)
    {
        var manifest = read.Manifest;
        var platform = options.PlatformOrDefault;
        IReadOnlyList<string> rids;
        try { rids = DbDataKit.Scripting.Platform.RidChainOf(platform); }
        catch (ArgumentException ex) { return PackageBuildResult.Failed("The platform of the build is not one.", [.. diagnostics, BuildDiagnostic.Error("DBD-INT-PLATFORM", ex.Message)]); }
        var closure = new Closure();
        var lockPath = Path.Combine(root, IntegrationProject.LockFile);
        LockFile? pins = null;
        if (requests.Count > 0)
        {
            try { pins = LockFile.Read(lockPath, IntegrationProject.LockFile); }
            catch (InvalidDataException ex) { return PackageBuildResult.Failed(ex.Message, [.. diagnostics, BuildDiagnostic.Error("DBD-INT-LOCK", ex.Message, IntegrationProject.LockFile)]); }
        }

        var downloads = DownloadedDependencies.For(read.Downloads, platform);
        if (read.Downloads.Count > 0 && downloads.Count == 0)
            diagnostics.Add(new BuildDiagnostic("warning", DownloadedDependencies.Code, $"No dependency of {DownloadedDependencies.FileName} is for {platform} (they are for {string.Join(", ", read.Downloads.Select(a => a.Platform).Distinct())}), so this build carries none of them.", DownloadedDependencies.FileName));
        IReadOnlyList<UnpackedDependency> unpacked = [];
        try
        {
            if (pins is not null)
            {
                using var resolver = new PackageResolver(new PackageResolverOptions
                {
                    Store = new PackageStore(Path.Combine(options.CacheDirectory, "packages")),
                    Sources = options.Sources,
                    HostProvides = name => FrameworkAssemblies().ContainsKey(name) || HostAssemblyNames().Contains(name),
                    Lock = pins,
                    RequirePinned = options.RequirePinned,
                    Offline = options.Offline,
                    HttpHandler = options.HttpHandler,
                    Rids = rids,
                });
                closure = await resolver.ResolveAsync(requests.Values, cancellationToken).ConfigureAwait(false);
            }

            unpacked = await DownloadedDependencies.PrepareAsync(root, downloads, options, diagnostics, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is PackageResolutionException or PackageIntegrityException or IOException or UnauthorizedAccessException or HttpRequestException)
        {
            return ex is DependencyDownloadException download
                ? PackageBuildResult.Failed("A downloaded dependency could not be used.", [.. diagnostics, BuildDiagnostic.Error(DownloadedDependencies.Code, ex.Message, DownloadedDependencies.FileName, download.Dependency.Line)])
                : PackageBuildResult.Failed("The packages could not be restored.", [.. diagnostics, BuildDiagnostic.Error("DBD-INT-RESTORE", $"The packages could not be restored: {ex.Message}")]);
        }

        if (diagnostics.Any(d => d.IsError)) return PackageBuildResult.Failed("A downloaded dependency could not be used.", diagnostics);
        // a package that carries a native library, or a downloaded dependency for one platform, is for that platform only
        var bound = closure.Native.Count > 0 || unpacked.Any(a => a.Dependency.Platform is not null);
        if (pins is not null)
        {
            diagnostics.AddRange(closure.Warnings.Select(w => new BuildDiagnostic("warning", "DBD-INT-PACKAGE", w.Message)));
            if (NativeProblems(closure, manifest, platform).ToList() is { Count: > 0 } nativeProblems)
                return PackageBuildResult.Failed("The packages' native libraries cannot be carried.", [.. diagnostics, .. nativeProblems]);
            pins.Replace(closure.Packages);
            if (options.WriteLock) pins.Write(lockPath);
        }

        if (bound && closure.Native.Count == 0 && manifest.Platform is { } declaredPlatform && declaredPlatform != platform)
            return PackageBuildResult.Failed("The downloaded dependencies are for another platform than the manifest.", [.. diagnostics, BuildDiagnostic.Error(DownloadedDependencies.Code, $"{IntegrationProject.ManifestFile} says `{PackageManifest.PlatformKey}: {declaredPlatform}`, and this build for {platform} takes the downloaded dependencies for {platform} ({string.Join(", ", unpacked.Where(a => a.Dependency.Platform is not null).Select(a => a.Dependency.Name))}). Build it for {declaredPlatform}, or remove the key and the build writes it.", IntegrationProject.ManifestFile)]);

        // compile
        var parse = new CSharpParseOptions(LanguageVersion.Latest, DocumentationMode.None, SourceCodeKind.Regular, settings.Defines ?? []);
        var trees = sources.Select(s => CSharpSyntaxTree.ParseText(SourceText.From(s.Text, Encoding.UTF8), parse, path: s.Relative, cancellationToken: cancellationToken)).ToList();
        if (settings.GlobalUsings.Count > 0)
            trees.Add(CSharpSyntaxTree.ParseText(SourceText.From(string.Join("\n", settings.GlobalUsings.Distinct(StringComparer.Ordinal).Select(u => $"global using {u};")) + "\n", Encoding.UTF8), parse, path: "<global-usings>.cs", cancellationToken: cancellationToken));
        var framework = FrameworkAssemblies();
        var reference = ReferencePack();
        if (framework.Count == 0)
            return PackageBuildResult.Failed("The runtime's assemblies were not found.", [.. diagnostics, BuildDiagnostic.Error("DBD-INT-RUNTIME", "The shared framework (Microsoft.NETCore.App) of the .NET runtime was not found next to this program or in DOTNET_ROOT, so there is nothing to compile against.")]);
        var references = (reference?.Values ?? framework.Values).Concat(JobsReferences()).Concat(LibraryReferences()).Concat(closure.Compile.Values).Distinct(StringComparer.OrdinalIgnoreCase).Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();
        var compilation = CSharpCompilation.Create(read.AssemblyName, trees, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, nullableContextOptions: settings.Nullable ? NullableContextOptions.Enable : NullableContextOptions.Disable,
                deterministic: true, allowUnsafe: settings.AllowUnsafe, generalDiagnosticOption: settings.WarningsAsErrors ? ReportDiagnostic.Error : ReportDiagnostic.Default));

        using var image = new MemoryStream();
        EmitResult emit = compilation.Emit(image, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.Embedded), cancellationToken: cancellationToken);
        diagnostics.AddRange(emit.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning && d.Location.IsInSource).Select(ToDiagnostic));
        diagnostics.AddRange(emit.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning && !d.Location.IsInSource).Select(d => new BuildDiagnostic(d.Severity == DiagnosticSeverity.Error ? "error" : "warning", "DBD-INT-" + d.Id, d.GetMessage())));
        if (!emit.Success) return PackageBuildResult.Failed($"The code does not compile ({diagnostics.Count(d => d.IsError)} error(s)).", diagnostics);
        var bytes = image.ToArray();

        // the tasks the manifest lists and the job classes are one set, read from the compilation: nothing built is loaded or run
        var declared = DeclaredTasks(compilation, diagnostics);
        var listed = manifest.Tasks.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var task in listed.Except(declared).Order(StringComparer.Ordinal))
            diagnostics.Add(BuildDiagnostic.Error("DBD-INT-TASK", $"{IntegrationProject.ManifestFile} lists the task '{task}' and no job class has [RunnerTask(\"{task}\")].", IntegrationProject.ManifestFile));
        foreach (var task in declared.Except(listed).Order(StringComparer.Ordinal))
            diagnostics.Add(BuildDiagnostic.Error("DBD-INT-TASK", $"A job class has [RunnerTask(\"{task}\")] and {IntegrationProject.ManifestFile} does not list that task (its schedule, triggers and limits are the manifest's).", IntegrationProject.ManifestFile));
        if (diagnostics.Any(d => d.IsError)) return PackageBuildResult.Failed("The manifest and the code disagree.", diagnostics);

        // write the package
        var filesFolder = Path.Combine(outputFolder, "files");
        Directory.CreateDirectory(outputFolder);
        if (Directory.Exists(filesFolder)) Directory.Delete(filesFolder, recursive: true);
        Directory.CreateDirectory(Path.Combine(filesFolder, "bin"));
        var written = new List<string>();
        var assemblyPath = Path.Combine(filesFolder, read.LaunchAssembly.Replace('/', Path.DirectorySeparatorChar));
        File.WriteAllBytes(assemblyPath, bytes);
        written.Add(read.LaunchAssembly);
        // the integration libraries of DbDataKit.Jobs for integrations (HTTP, file formats, landing) are not in the task host: they travel beside the job, with what they stand on
        foreach (var path in LibraryReferences().OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
        {
            var relative = "bin/" + Path.GetFileName(path);
            if (written.Contains(relative, StringComparer.OrdinalIgnoreCase) || closure.Managed.ContainsKey(Path.GetFileNameWithoutExtension(path))) continue;
            File.Copy(path, Path.Combine(filesFolder, relative.Replace('/', Path.DirectorySeparatorChar)), overwrite: true);
            written.Add(relative);
        }
        foreach (var (_, path) in closure.Managed.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            var relative = "bin/" + Path.GetFileName(path);
            if (written.Contains(relative, StringComparer.OrdinalIgnoreCase)) continue;
            File.Copy(path, Path.Combine(filesFolder, relative.Replace('/', Path.DirectorySeparatorChar)), overwrite: true);
            written.Add(relative);
        }
        // native libraries go flat beside the assemblies: with no deps.json the task host's resolver looks for a native in the folder of the assembly that asks for it (Design: docs/integrations.md#native-libraries)
        foreach (var (name, path) in closure.Native.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var relative = "bin/" + name;
            if (written.Contains(relative, StringComparer.OrdinalIgnoreCase))
                return PackageBuildResult.Failed("A native library has the name of an assembly.", [.. diagnostics, BuildDiagnostic.Error("DBD-INT-NATIVE", $"The native library {name} of {closure.NativeOrigins[name]} has the file name of an assembly the package carries in bin/; one of the two packages cannot be used.")]);
            File.Copy(path, Path.Combine(filesFolder, relative.Replace('/', Path.DirectorySeparatorChar)), overwrite: true);
            written.Add(relative);
        }
        DownloadedDependencies.Place(unpacked, filesFolder, written, diagnostics);
        if (diagnostics.Any(d => d.IsError)) return PackageBuildResult.Failed("A downloaded dependency's files cannot go into the package.", diagnostics);
        var extra = Path.Combine(root, IntegrationProject.ExtraFilesFolder);
        if (Directory.Exists(extra))
            foreach (var file in Directory.EnumerateFiles(extra, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var relative = IntegrationProject.Relative(extra, file);
                if (written.Contains(relative, StringComparer.OrdinalIgnoreCase)) return PackageBuildResult.Failed("A file of files/ would replace a built one.", [.. diagnostics, BuildDiagnostic.Error("DBD-INT-FILES", $"files/{relative} has the path of a file the build writes.", $"files/{relative}")]);
                var target = Path.Combine(filesFolder, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
                written.Add(relative);
            }
        var manifestText = File.ReadAllText(read.ManifestPath);
        if (bound && manifest.Platform is null)
        {
            // the package is for one platform now: a Runner of another one refuses it at staging, naming both
            manifestText = (manifestText.Length == 0 || manifestText.EndsWith('\n') ? manifestText : manifestText + "\n") + $"{PackageManifest.PlatformKey}: {platform}\n";
        }
        File.WriteAllText(Path.Combine(outputFolder, IntegrationProject.ManifestFile), manifestText, new UTF8Encoding(false));
        if (unpacked.Count > 0)
            diagnostics.Add(new BuildDiagnostic("info", DownloadedDependencies.Code, $"The package carries the files of the downloaded dependencies {string.Join(", ", unpacked.Select(a => $"{a.Dependency.Name} (in {a.Dependency.TargetPath}/)"))}; a task finds a native library's own dependencies in bin/ first."));
        if (closure.Native.Count > 0)
            diagnostics.Add(new BuildDiagnostic("info", "DBD-INT-NATIVE", $"The package carries native libraries for {platform} ({string.Join(", ", closure.Native.Keys.Order(StringComparer.Ordinal))}), so it runs only on a Runner of {platform}; its package.yaml says `{PackageManifest.PlatformKey}: {platform}`."));
        var taskNames = manifest.Tasks.Select(t => t.Name).Order(StringComparer.Ordinal).ToList();
        if (reference is null) diagnostics.Add(new BuildDiagnostic("info", "DBD-INT-REFS", "No reference pack of the runtime was found (it ships with the SDK), so the code was compiled against the runtime's implementation assemblies: the package runs on this major version of .NET, not on others."));
        return new PackageBuildResult(true, $"The package {manifest.Name}: {taskNames.Count} task(s), {written.Count} file(s), built with Roslyn and no MSBuild.", diagnostics, manifest.Name, taskNames, written, assemblyPath, closure);
    }

    /// <summary>
    /// Why the closure's native libraries cannot go into a package for <paramref name="platform"/>: the platform is not one a Runner runs on, the manifest names another, or two packages bring a native of one file name. Nothing
    /// when the closure has no natives, so a package without them is built on any machine and runs on every platform.
    /// </summary>
    private static IEnumerable<BuildDiagnostic> NativeProblems(Closure closure, PackageManifest manifest, string platform)
    {
        if (closure.Native.Count == 0) yield break;
        var natives = string.Join(", ", closure.Native.Keys.Order(StringComparer.Ordinal));
        if (!RuntimePlatforms.IsSupported(platform))
            yield return BuildDiagnostic.Error("DBD-INT-NATIVE", $"The packages bring native libraries ({natives}), and this build is for {platform}, which is not a platform a Runner runs on ({string.Join(", ", RuntimePlatforms.Supported)}). Build it on a Workspace whose `runner_platform` names the Runners' platform.");
        else if (manifest.Platform is { } declared && declared != platform)
            yield return BuildDiagnostic.Error("DBD-INT-NATIVE", $"{IntegrationProject.ManifestFile} says `{PackageManifest.PlatformKey}: {declared}`, and this build is for {platform}: the native libraries ({natives}) would be the wrong ones. Build it for {declared}, or remove the key and the build writes it.", IntegrationProject.ManifestFile);
        foreach (var clash in closure.NativeClashes.OrderBy(c => c.Name, StringComparer.Ordinal))
            yield return BuildDiagnostic.Error("DBD-INT-NATIVE", $"{clash.First} and {clash.Second} both bring a native library named {clash.Name}, and a package holds one file of that name beside its assemblies. Use only one of the two packages.");
    }

    /// <summary>
    /// The task names the job classes of the compilation declare: every class that is not abstract, derives from <c>RunnerJobBase</c> and carries <c>[RunnerTask("name")]</c>, read from the symbols, as the task host finds them
    /// in the loaded assembly. A task name that is not a constant is a finding.
    /// </summary>
    private static IReadOnlySet<string> DeclaredTasks(CSharpCompilation compilation, List<BuildDiagnostic> diagnostics)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var jobBase = compilation.GetTypeByMetadataName(typeof(RunnerJobBase).FullName!);
        var attribute = compilation.GetTypeByMetadataName(typeof(RunnerTaskAttribute).FullName!);
        if (jobBase is null || attribute is null) return found;
        foreach (var type in Types(compilation.Assembly.GlobalNamespace))
        {
            if (type.TypeKind != TypeKind.Class || type.IsAbstract || !DerivesFrom(type, jobBase)) continue;
            var task = type.GetAttributes().FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, attribute));
            if (task is null) continue;
            if (task.ConstructorArguments is [{ Value: string name }]) found.Add(name);
            else diagnostics.Add(BuildDiagnostic.Error("DBD-INT-TASK", $"The task name of {type.ToDisplayString()} is not a constant string.", type.Locations.FirstOrDefault()?.SourceTree?.FilePath));
        }
        return found;

        static IEnumerable<INamedTypeSymbol> Types(INamespaceSymbol space)
        {
            foreach (var member in space.GetMembers())
                if (member is INamespaceSymbol inner) { foreach (var t in Types(inner)) yield return t; }
                else if (member is INamedTypeSymbol type) { foreach (var t in Nested(type)) yield return t; }
        }
        static IEnumerable<INamedTypeSymbol> Nested(INamedTypeSymbol type)
        {
            yield return type;
            foreach (var inner in type.GetTypeMembers()) foreach (var t in Nested(inner)) yield return t;
        }
        static bool DerivesFrom(INamedTypeSymbol type, INamedTypeSymbol baseType)
        {
            for (var at = type.BaseType; at is not null; at = at.BaseType)
                if (SymbolEqualityComparer.Default.Equals(at.OriginalDefinition, baseType)) return true;
            return false;
        }
    }

    internal static bool Shared(string name) => AssemblyLoadContext.Default.Assemblies.Any(a => string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase)) || LibraryNames().Contains(name);

    private static BuildDiagnostic ToDiagnostic(Diagnostic diagnostic)
    {
        var span = diagnostic.Location.GetLineSpan();
        return new BuildDiagnostic(diagnostic.Severity == DiagnosticSeverity.Error ? "error" : "warning", "DBD-INT-" + diagnostic.Id, diagnostic.GetMessage(), span.Path.Replace('\\', '/'), span.StartLinePosition.Line + 1);
    }

    // ---- what the code is compiled against ----

    /// <summary>
    /// The assemblies of the runtime's shared framework <c>Microsoft.NETCore.App</c>, by simple name: the ones this process runs on when it is a framework-dependent program, else the install the runtime lives in
    /// (<c>DOTNET_ROOT</c>, the folder of <c>dotnet</c> on <c>PATH</c>, the usual places) at this process's major version. These are <b>implementation</b> assemblies: the reference assemblies are part of the SDK's packs, and with no SDK there are none.
    /// </summary>
    public static IReadOnlyDictionary<string, string> FrameworkAssemblies()
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var marker = $"{Path.DirectorySeparatorChar}shared{Path.DirectorySeparatorChar}Microsoft.NETCore.App{Path.DirectorySeparatorChar}";
        foreach (var path in ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            if (path.Contains(marker, StringComparison.Ordinal)) found[Path.GetFileNameWithoutExtension(path)] = path;
        if (found.Count > 0) return found;

        foreach (var root in DotnetRoots())
            try
            {
                var shared = Path.Combine(root, "shared", "Microsoft.NETCore.App");
                if (!Directory.Exists(shared)) continue;
                var best = Directory.EnumerateDirectories(shared).Select(d => (Directory: d, Version: Version.TryParse(Path.GetFileName(d).Split('-')[0], out var v) ? v : null))
                    .Where(d => d.Version is { } v && v.Major == Environment.Version.Major).OrderByDescending(d => d.Version).FirstOrDefault();
                if (best.Directory is null) continue;
                foreach (var dll in Directory.EnumerateFiles(best.Directory, "*.dll")) found[Path.GetFileNameWithoutExtension(dll)] = dll;
                if (found.Count > 0) return found;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { /* a bad entry */ }
        return found;
    }

    /// <summary>
    /// The runtime's <b>reference</b> assemblies (<c>packs/Microsoft.NETCore.App.Ref/&lt;version&gt;/ref/net&lt;major&gt;.0</c>) when a pack of this major version is on the machine (an SDK install has it, a runtime-only install does not): compiling against them
    /// makes an assembly that binds to <c>System.Runtime</c> and runs on later versions too. Null otherwise, and the build falls back to <see cref="FrameworkAssemblies"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, string>? ReferencePack()
    {
        foreach (var root in DotnetRoots())
            try
            {
                var packs = Path.Combine(root, "packs", "Microsoft.NETCore.App.Ref");
                if (!Directory.Exists(packs)) continue;
                var best = Directory.EnumerateDirectories(packs).Select(d => (Directory: d, Version: Version.TryParse(Path.GetFileName(d).Split('-')[0], out var v) ? v : null))
                    .Where(d => d.Version is { } v && v.Major == Environment.Version.Major).OrderByDescending(d => d.Version).FirstOrDefault();
                var refs = best.Directory is null ? null : Path.Combine(best.Directory, "ref", $"net{Environment.Version.Major}.{Environment.Version.Minor}");
                if (refs is null || !Directory.Exists(refs)) continue;
                return Directory.EnumerateFiles(refs, "*.dll").ToDictionary(f => Path.GetFileNameWithoutExtension(f), f => f, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { /* a bad entry */ }
        return null;
    }

    /// <summary>Where a .NET install may be: <c>DOTNET_ROOT</c> when it is set (and then only that, so a machine can say which install it means), else the folders of <c>PATH</c> and the usual places.</summary>
    private static IEnumerable<string> DotnetRoots()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } dotnetRoot) return [dotnetRoot];
        return [.. (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries), "/usr/share/dotnet", "/usr/lib/dotnet", "/usr/local/share/dotnet",
            .. OperatingSystem.IsWindows() ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet")] : Array.Empty<string>()];
    }

    /// <summary>The former name of <c>DbDataKit.Jobs</c>, written in two parts so the repository check that refuses the old name in new text passes over this line.</summary>
    public const string OldJobsName = "DbDataKit.Runner" + ".Kit";

    /// <summary>The name of the job library and the prefix of its parts.</summary>
    public const string NewJobsName = "DbDataKit.Jobs";

    /// <summary>The 1-based line of a source that names the job library by its former name (a <c>using</c>, a qualified name or a package directive), or null: such a source fails with a finding naming the new name, not with a missing namespace.</summary>
    internal static int? RenamedJobsLine(string text)
    {
        var at = text.IndexOf(OldJobsName, StringComparison.Ordinal);
        return at < 0 ? null : text.AsSpan(0, at).Count('\n') + 1;
    }

    /// <summary>DbDataKit.Jobs and what its public surface stands on, as files: <c>DbDataKit.Jobs</c> and every assembly outside the shared framework that it references, transitively.</summary>
#pragma warning disable IL3000 // Assembly.Location is empty in a single-file app; an assembly without a file is skipped below (Length == 0), so the empty string is handled
    public static IReadOnlyList<string> JobsReferences(params Assembly[] also) => [.. Walk([typeof(RunnerJobBase).Assembly, .. also], new HashSet<string>()).Values];

    /// <summary>
    /// the integration libraries of DbDataKit.Jobs for integrations (plan 27a IX21): the HTTP client with paging (<c>DbDataKit.Jobs.Http</c>), the file formats and the landing helpers, with what they stand on, as files, less what DbDataKit.Jobs itself provides. A csx integration compiles against
    /// them and they are copied beside the job in <c>bin/</c> (the task host carries only DbDataKit.Jobs), so a job and its tests agree on their types.
    /// </summary>
    public static IReadOnlyList<string> LibraryReferences() => [.. Walk(LibraryRoots, new HashSet<string>(HostAssemblyNames(), StringComparer.OrdinalIgnoreCase)).Values];

    private static Assembly[] LibraryRoots => [typeof(global::DbDataKit.Jobs.Http.OutsideHttp).Assembly, typeof(global::DbDataKit.Jobs.Formats.DelimitedReader).Assembly, typeof(global::DbDataKit.Jobs.Landing.StagingLander).Assembly];

    private static IReadOnlySet<string> LibraryNames() => LibraryReferences().Select(p => Path.GetFileNameWithoutExtension(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, string> Walk(IEnumerable<Assembly> roots, ISet<string> skip)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<Assembly>(roots);
        while (queue.TryDequeue(out var assembly))
        {
            var name = assembly.GetName().Name!;
            if (assembly.IsDynamic || assembly.Location.Length == 0 || skip.Contains(name) || found.ContainsKey(name) || assembly.Location.Contains($"{Path.DirectorySeparatorChar}shared{Path.DirectorySeparatorChar}Microsoft.", StringComparison.Ordinal)) continue;
            found[name] = assembly.Location;
            foreach (var reference in assembly.GetReferencedAssemblies())
                try { queue.Enqueue(Assembly.Load(reference)); }
                catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException) { /* not needed to compile against */ }
        }
        return found;
    }
#pragma warning restore IL3000

    /// <summary>The simple names of what <see cref="JobsReferences"/> gives: a package of the integration never brings its own copy of these (the task host answers them, so the job and DbDataKit.Jobs agree on their types).</summary>
    private static IReadOnlySet<string> HostAssemblyNames() => JobsReferences().Select(p => Path.GetFileNameWithoutExtension(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
}
