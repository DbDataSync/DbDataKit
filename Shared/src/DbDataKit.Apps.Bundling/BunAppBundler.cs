using System.Diagnostics;
using System.Text;
using DbDataKit.Sandbox;

namespace DbDataKit.Apps.Bundling;

/// <summary>
/// Bundles with <c>bun</c> run as a child process: <c>bun install</c> first when the source has a <c>package.json</c> with dependencies (Bun does not run a dependency's install scripts unless the package
/// lists it as trusted, and <c>--ignore-scripts</c> is passed besides), then <c>bun build</c> for the browser as one script per entry: no code splitting, because the page is a sandboxed document with an opaque origin and a script that imports another file (a chunk, a dynamic <c>import()</c>) is fetched with CORS, which the host does not answer; a dynamic import is bundled in place. The child gets a minimal environment (no secrets of the server's), the source
/// folder as its working directory, and is stopped when the timeout passes. The entry point must be inside the source folder.
/// <para>With <see cref="AppBundleRequest.PackageStore"/> the build is the one of plan 22a GP33: a copy of the source and of a vendored store (checked against the store's hashes) in a folder of its own, no install, no registry settings, and the
/// child process in a network namespace with no route where the machine can make one.</para>
/// </summary>
public sealed class BunAppBundler(string bunPath = "bun") : IAppBundler
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(3);

    /// <summary>The note of a build whose bundler ran in a container of the sandbox launcher.</summary>
    public const string SandboxedNote = "The bundler ran in a container of the sandbox launcher: no network, and no file of the machine but the build's own folder and, read only, Bun and the package store.";

    /// <summary>The note of a build whose bundler ran in a container the host service started for this service.</summary>
    public const string HostSandboxedNote = "The bundler ran in a container the host service started: no network, and no file of the machine but the build's own volume and, read only, Bun and the package store.";

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>How the note of a build that ran without the sandbox, because none answered and <c>sandbox.missing</c> is <c>allow</c>, starts.</summary>
    public const string UnsandboxedNote = "Unsandboxed (allowed): ";

    /// <summary>
    /// The sandbox a build from a package store runs its bundler in; null runs it as a child process of this one (in a network namespace with no
    /// route where the machine can make one), as a developer's <c>apps build</c> does.
    /// </summary>
    public AppBuildSandbox? Sandbox { get; init; }

    public async Task<AppBundleResult> BundleAsync(AppBundleRequest request, CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.StartNew();
        var source = Path.GetFullPath(request.SourceDirectory);
        if (!Directory.Exists(source)) return AppBundleResult.Failed(started.Elapsed, $"The source folder {request.SourceDirectory} does not exist.");
        var entry = Path.GetFullPath(Path.Combine(source, request.EntryPoint));
        if (!entry.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return AppBundleResult.Failed(started.Elapsed, $"The entry point {request.EntryPoint} is outside the app's source folder.");
        if (!File.Exists(entry)) return AppBundleResult.Failed(started.Elapsed, $"The entry point {request.EntryPoint} does not exist.");
        // a Bun macro runs its code while Bun bundles, so it is refused before Bun starts, on every kind of build
        var macros = BunMacros.Find(source);
        if (macros.Count > 0) return AppBundleResult.Failed(started.Elapsed, ["The source imports a Bun macro; nothing was built.", .. macros.Select(m => m.Message)]);

        var output = Path.GetFullPath(request.OutputDirectory);
        if (output == source || source.StartsWith(output + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return AppBundleResult.Failed(started.Elapsed, "The output folder must not be the source folder or hold it.");
        if (Directory.Exists(output)) Directory.Delete(output, true);
        Directory.CreateDirectory(output);

        using var timeout = new CancellationTokenSource(request.Timeout ?? DefaultTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        string? generatedStage = null;
        try
        {
            if (request.PackageStore is not null) return await BundleFromStoreAsync(request, source, output, started, linked.Token);
            if (request.GeneratedFiles is { Count: > 0 })
            {
                // the build works on a copy that holds the generated files; the source folder is never written to
                generatedStage = Path.Combine(Path.GetTempPath(), "dbdata-appbuild-" + Guid.NewGuid().ToString("N")[..12]);
                CopySource(source, generatedStage, output, isolate: false);
                WriteGenerated(generatedStage, request.GeneratedFiles);
                source = generatedStage;
                entry = Path.GetFullPath(Path.Combine(source, request.EntryPoint));
            }
            if (HasDependencies(Path.Combine(source, "package.json")))
            {
                if (request.Offline)
                {
                    if (!Directory.Exists(Path.Combine(source, "node_modules")))
                        return AppBundleResult.Failed(started.Elapsed, "The app's package.json lists packages and the build is offline, so none can be installed, and there is no node_modules folder in the source. Install them where a network is (bun install --ignore-scripts) and build again, or build without --offline.");
                }
                else
                {
                    var install = await RunAsync(["install", "--ignore-scripts"], source, linked.Token);
                    if (install.ExitCode != 0) return Failure(started, "Installing the app's packages failed.", install);
                }
            }
            var arguments = new List<string> { "build", entry, "--outdir", output, "--target", "browser", "--format", "esm", "--entry-naming", "[name].[ext]" };
            if (request.Minify) arguments.AddRange(["--minify", "--define", "process.env.NODE_ENV=\"production\""]);   // a deployed build is the libraries' production build
            var build = await RunAsync(arguments, source, linked.Token);
            if (build.ExitCode != 0) return Failure(started, "The bundler refused the source.", build);

            var files = Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(output, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();
            var total = files.Sum(f => new FileInfo(Path.Combine(output, f)).Length);
            if (total > request.MaxBundleBytes) return AppBundleResult.Failed(started.Elapsed, $"The bundle is {total:N0} bytes, over the {request.MaxBundleBytes:N0} allowed.");
            return files.Count == 0
                ? AppBundleResult.Failed(started.Elapsed, "The bundler wrote nothing.")
                : new AppBundleResult(true, files, total, [], started.Elapsed);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return AppBundleResult.Failed(started.Elapsed, $"The build took longer than {(request.Timeout ?? DefaultTimeout).TotalSeconds:N0} seconds and was stopped.");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            // a missing program is the usual case; any other cause (no execute permission, a file still open for writing: "Text file busy") is told in the system's own words
            return AppBundleResult.Failed(started.Elapsed, ex.NativeErrorCode == 2
                ? $"The bundler '{bunPath}' could not be started: it is not installed or not on the path."
                : $"The bundler '{bunPath}' could not be started: {ex.Message}");
        }
        finally
        {
            if (generatedStage is not null) DeleteQuietly(generatedStage);
        }
    }

    private static void DeleteQuietly(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (IOException) { /* a temporary folder left behind is the system's to clean */ }
        catch (UnauthorizedAccessException) { /* the same */ }
    }

    /// <summary>Writes the generated files into the copy; a path that leaves it is refused.</summary>
    private static void WriteGenerated(string stage, IReadOnlyDictionary<string, byte[]> files)
    {
        foreach (var (relative, bytes) in files)
        {
            var target = Path.GetFullPath(Path.Combine(stage, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(stage + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new ArgumentException($"The generated file {relative} is outside the app's source folder.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, bytes);
        }
    }

    private async Task<AppBundleResult> BundleFromStoreAsync(AppBundleRequest request, string source, string output, Stopwatch started, CancellationToken cancellationToken)
    {
        var store = request.PackageStore!;
        if (Sandbox is null && request.Isolation == NetworkIsolation.Required && !NetworkIsolator.IsAvailable)
            return AppBundleResult.Failed(started.Elapsed, $"The build must run with no network and {NetworkIsolator.WhyNot}.");

        // the store itself first (a changed file is named before any work is done), then the source's imports
        var damaged = store.Verify();
        if (damaged.Count > 0) return AppBundleResult.Failed(started.Elapsed, [$"The package store {store.Folder} does not match its {VendoredPackageStore.ManifestName}; nothing was built.", .. damaged]);
        var violations = AppPackagePolicy.Check(source, store, request.AllowedPackages);
        if (violations.Count > 0) return AppBundleResult.Failed(started.Elapsed, ["The source imports packages that are not allowed; nothing was built.", .. violations.Select(v => v.Message)]);

        string? unsandboxed = null;
        if (Sandbox is { } sandbox)
        {
            try
            {
                return await BundleInSandboxAsync(sandbox, request, source, output, store, started, cancellationToken);
            }
            catch (SandboxUnavailableException ex)
            {
                // no launcher, or no container platform behind it: sandbox.missing decides, and at allow the build runs as it did before the sandbox
                var (_, refusal) = SandboxMissingSetting.Unavailable(ex.Message, sandbox.Missing, sandbox.Service);
                if (refusal is not null) return AppBundleResult.Failed(started.Elapsed, refusal);
                unsandboxed = $"{UnsandboxedNote}{ex.Message} The build ran as builds ran before the sandbox, because {SandboxMissingSetting.Name} is allow.";
                if (request.Isolation == NetworkIsolation.Required && !NetworkIsolator.IsAvailable)
                    return AppBundleResult.Failed(started.Elapsed, unsandboxed, $"The build must run with no network and {NetworkIsolator.WhyNot}.");
            }
        }

        // the build gets a copy of both, in a folder of its own: the source's node_modules, .npmrc and bunfig.toml are not in it, and nothing the build writes reaches the source or the store
        var stage = Path.Combine(Path.GetTempPath(), "dbdata-appbuild-" + Guid.NewGuid().ToString("N")[..12]);
        try
        {
            CopySource(source, stage, output, isolate: true);
            if (request.GeneratedFiles is { Count: > 0 }) WriteGenerated(stage, request.GeneratedFiles);
            store.CopyTo(stage);
            var copied = store.Verify(stage);   // the copy is what runs, so the copy is what is checked
            if (copied.Count > 0) return AppBundleResult.Failed(started.Elapsed, [$"The copy of the package store made for this build does not match {VendoredPackageStore.ManifestName}; nothing was built.", .. copied]);
            await File.WriteAllTextAsync(Path.Combine(stage, "bunfig.toml"), "[install]\nauto = \"disable\"\n", cancellationToken);

            var arguments = BuildArguments(Path.Combine(stage, request.EntryPoint.Replace('/', Path.DirectorySeparatorChar)), output, request.Minify);
            var isolated = request.Isolation != NetworkIsolation.None && NetworkIsolator.IsAvailable;
            var build = await RunAsync(arguments, stage, cancellationToken, isolated);
            if (build.ExitCode != 0) return Failure(started, "The bundler refused the source.", build);

            var files = Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(output, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();
            var total = files.Sum(f => new FileInfo(Path.Combine(output, f)).Length);
            if (total > request.MaxBundleBytes) return AppBundleResult.Failed(started.Elapsed, $"The bundle is {total:N0} bytes, over the {request.MaxBundleBytes:N0} allowed.");
            var notes = new List<string>
            {
                $"Built from the package store {store.Folder} ({store.Packages.Count} packages, {VendoredPackageStore.ManifestName} {store.Digest[..12]}); nothing was installed.",
                isolated ? "The bundler ran in a network namespace with no route." : $"The bundler ran without network isolation: {NetworkIsolator.WhyNot}. Nothing is installed and no proxy is configured, but the program could open a socket.",
            };
            if (unsandboxed is not null) notes.Add(unsandboxed);
            return files.Count == 0
                ? AppBundleResult.Failed(started.Elapsed, "The bundler wrote nothing.")
                : new AppBundleResult(true, files, total, [], started.Elapsed, notes);
        }
        finally
        {
            try { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
            catch (IOException) { /* a temporary folder left behind is the system's to clean */ }
            catch (UnauthorizedAccessException) { /* the same */ }
        }
    }

    /// <summary>The arguments of <c>bun build</c>: one script per entry, for the browser.</summary>
    private static List<string> BuildArguments(string entry, string output, bool minify)
    {
        var arguments = new List<string> { "build", entry, "--outdir", output, "--target", "browser", "--format", "esm", "--entry-naming", "[name].[ext]" };
        if (minify) arguments.AddRange(["--minify", "--define", "process.env.NODE_ENV=\"production\""]);   // a deployed build is the libraries' production build
        return arguments;
    }

    // Inside the build's container: the run's folder, Bun's shared folder and the store's, and the folder Bun writes the bundle to. A name that
    // starts with a dot cannot be a file of the source's copy, which leaves out hidden files.
    private const string Work = "/work";
    private const string BundleFolder = ".bundle";

    /// <summary>
    /// Builds in a container of the sandbox launcher: Bun and the store are shared once (each under its hash) and checked again on every build,
    /// the run's folder gets the copy of the source with <c>node_modules</c> as a link to the shared store, and Bun writes the bundle into the
    /// run's folder, which is copied to <paramref name="output"/> before the run is closed. Throws <see cref="SandboxUnavailableException"/> when
    /// no launcher or container platform answers, so the caller applies <c>sandbox.missing</c>.
    /// </summary>
    private async Task<AppBundleResult> BundleInSandboxAsync(AppBuildSandbox sandbox, AppBundleRequest request, string source, string output, VendoredPackageStore store, Stopwatch started, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows()) throw new SandboxUnavailableException("The sandbox launcher runs on Linux; this machine runs Windows.");
        if (ResolveProgram(bunPath) is not { } program)
            return AppBundleResult.Failed(started.Elapsed, $"The bundler '{bunPath}' could not be started: it is not installed or not on the path.");

        var bunHash = AppBuildSandbox.ProgramHash(program);
        var bunShare = $"{AppBuildSandbox.BunShares}/{bunHash}";
        var sharedBunFolder = await sandbox.ShareOnceAsync(bunShare, folder =>
        {
            var copy = Path.Combine(folder, "bun");
            File.Copy(program, copy);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(copy, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }, cancellationToken);
        var storeShare = $"{AppBuildSandbox.StoreShares}/{store.Digest}";
        var sharedStore = await sandbox.ShareOnceAsync(storeShare, store.CopyTo, cancellationToken);

        // a shared folder is the launcher's and does not change, but another account the launcher serves could have shared the same path first;
        // what runs is the shared copy, so the shared copy is what is checked. The host keeps a service's shares to its own runs, and this service
        // does not see them (null).
        if (sharedBunFolder is not null)
        {
            var sharedBun = Path.Combine(sharedBunFolder, "bun");
            if (!File.Exists(sharedBun) || AppBuildSandbox.ProgramHash(sharedBun) != bunHash)
                return AppBundleResult.Failed(started.Elapsed, $"The shared copy of Bun ({sharedBun}) is not the program {program}; nothing was built. Remove the folder {sharedBunFolder} as the launcher's administrator and build again.");
        }
        IReadOnlyList<string> damaged = sharedStore is null ? [] : store.Verify(sharedStore);
        if (damaged.Count > 0)
            return AppBundleResult.Failed(started.Elapsed, [$"The shared copy of the package store ({sharedStore}) does not match {VendoredPackageStore.ManifestName}; nothing was built. Remove the folder as the launcher's administrator and build again.", .. damaged]);

        var timeout = request.Timeout ?? DefaultTimeout;
        var timeoutSeconds = (int)Math.Ceiling(timeout.TotalSeconds);
        var said = new List<string>();
        // a time limit over the launcher's ceiling would be refused; the build runs with the ceiling instead, and its notes say so
        try
        {
            var limits = await sandbox.Launcher.LimitsAsync(cancellationToken);
            if (timeoutSeconds > limits.TimeoutSeconds)
            {
                said.Add($"The build's time limit of {timeoutSeconds} seconds is over {sandbox.Launcher.Name}'s ceiling of {limits.TimeoutSeconds} seconds{(sandbox.Launcher is SandboxClient ? " (limits.timeout_seconds in the launcher's settings file)" : "")}, so the build ran with a time limit of {limits.TimeoutSeconds} seconds.");
                timeoutSeconds = limits.TimeoutSeconds;
            }
        }
        catch (SandboxRefusedException ex)
        {
            said.Add($"{Capital(sandbox.Launcher.Name)} did not say its limits ({ex.Message}), so the build asked for a time limit of {timeoutSeconds} seconds as set.");
        }
        AppBundleResult WithNotes(AppBundleResult result) => result with { Notes = [.. result.Notes ?? [], .. said] };

        var entry = Work + "/" + request.EntryPoint.Replace('\\', '/');
        var command = new List<string> { $"/input/{bunShare}/bun" };
        command.AddRange(BuildArguments(entry, Work + "/" + BundleFolder, request.Minify));
        var variables = new Dictionary<string, string> { ["HOME"] = "/tmp", ["TMPDIR"] = "/tmp", ["CI"] = "1", ["NO_COLOR"] = "1" };
        var run = new SandboxRequest("app-build-" + Guid.NewGuid().ToString("N")[..12], sandbox.Runtime, command, [bunShare, storeShare], variables,
            sandbox.MemoryMb, sandbox.Cpus, sandbox.Processes, timeoutSeconds);

        ISandboxRun open;
        try
        {
            open = await sandbox.Launcher.CreateRunAsync(run, cancellationToken);
        }
        catch (SandboxRefusedException ex)
        {
            return WithNotes(AppBundleResult.Failed(started.Elapsed, $"{Capital(sandbox.Launcher.Name)} did not run the build: {ex.Message}"));
        }
        await using (open)
        {
            CopySource(source, open.Folder, output, isolate: true);
            if (request.GeneratedFiles is { Count: > 0 }) WriteGenerated(open.Folder, request.GeneratedFiles);
            await File.WriteAllTextAsync(Path.Combine(open.Folder, "bunfig.toml"), "[install]\nauto = \"disable\"\n", cancellationToken);
            File.CreateSymbolicLink(Path.Combine(open.Folder, "node_modules"), $"/input/{storeShare}/node_modules");
            ReadableByGroup(open.Folder);

            var result = await open.StartAsync(cancellationToken);
            if (result.Unavailable is { } gone) throw new SandboxUnavailableException(gone);
            if ((result.Refused ?? result.Failure) is { } why) return WithNotes(AppBundleResult.Failed(started.Elapsed, $"{Capital(sandbox.Launcher.Name)} did not run the build: {why}"));
            if (result.TimedOut) return WithNotes(AppBundleResult.Failed(started.Elapsed, $"The build took longer than {timeoutSeconds} seconds and was stopped."));
            // Bun names the files as the container sees them (/work/src/main.ts); the person reads them relative to the app's folder
            var bunOutput = (result.Stdout + "\n" + result.Stderr).Replace(Work + "/", "", StringComparison.Ordinal);
            if (result.ExitCode != 0) return WithNotes(Failure(started, "The bundler refused the source.", (result.ExitCode, bunOutput)));

            var bundle = Path.Combine(open.Folder, BundleFolder);
            if (Directory.Exists(bundle))
                foreach (var file in Directory.EnumerateFiles(bundle, "*", SearchOption.AllDirectories))
                {
                    var target = Path.Combine(output, Path.GetRelativePath(bundle, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target, overwrite: true);
                }
        }

        var files = Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(output, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();
        var total = files.Sum(f => new FileInfo(Path.Combine(output, f)).Length);
        if (total > request.MaxBundleBytes) return WithNotes(AppBundleResult.Failed(started.Elapsed, $"The bundle is {total:N0} bytes, over the {request.MaxBundleBytes:N0} allowed."));
        var notes = new List<string>
        {
            $"Built from the package store {store.Folder} ({store.Packages.Count} packages, {VendoredPackageStore.ManifestName} {store.Digest[..12]}); nothing was installed.",
        };
        notes.AddRange(sandbox.Launcher is SandboxClient
            ? [SandboxedNote, $"Bun ran from the launcher's shared folder {bunShare}, read only; its SHA-256 was checked against {bunHash} before the build."]
            : [HostSandboxedNote, $"Bun ran from the share {bunShare} the host service keeps for this service's runs, read only; it was shared from the program {program} (SHA-256 {bunHash})."]);
        notes.AddRange(said);
        return files.Count == 0
            ? WithNotes(AppBundleResult.Failed(started.Elapsed, "The bundler wrote nothing."))
            : new AppBundleResult(true, files, total, [], started.Elapsed, notes);
    }

    /// <summary>The program's full path: a path as given, or the first match on the PATH; null when there is none.</summary>
    private static string? ResolveProgram(string program)
    {
        if (program.Contains('/')) return File.Exists(program) ? Path.GetFullPath(program) : null;
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder, program)).FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Lets the run's account read what this process wrote into the run's folder: the account shares this process's group, and a service's umask
    /// may leave group bits out.
    /// </summary>
    private static void ReadableByGroup(string folder)
    {
        if (OperatingSystem.IsWindows()) return;
        foreach (var entry in Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories))
        {
            if (new FileInfo(entry).LinkTarget is not null) continue;
            var mode = File.GetUnixFileMode(entry);
            File.SetUnixFileMode(entry, mode | UnixFileMode.GroupRead | (Directory.Exists(entry) ? UnixFileMode.GroupExecute : 0));
        }
    }

    /// <summary>Copies the source. With <paramref name="isolate"/> (a build from a package store) without what would change the build's reach: <c>node_modules</c>, hidden files and folders (<c>.npmrc</c>), <c>bunfig.toml</c>; always without <c>.git</c> and the output folder.</summary>
    private static void CopySource(string source, string stage, string output, bool isolate)
    {
        Directory.CreateDirectory(stage);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var parts = relative.Split(Path.DirectorySeparatorChar);
            if (Path.GetFullPath(file).StartsWith(output + Path.DirectorySeparatorChar, StringComparison.Ordinal) || parts.Contains(".git")) continue;
            if (isolate && (parts.Any(p => p.StartsWith('.') || p == "node_modules") || parts[^1].Equals("bunfig.toml", StringComparison.OrdinalIgnoreCase))) continue;
            var target = Path.Combine(stage, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static bool HasDependencies(string packageJson)
    {
        if (!File.Exists(packageJson)) return false;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(packageJson));
            return new[] { "dependencies", "devDependencies" }.Any(k => document.RootElement.TryGetProperty(k, out var d) && d.ValueKind == System.Text.Json.JsonValueKind.Object && d.EnumerateObject().Any());
        }
        catch (System.Text.Json.JsonException) { return false; }
    }

    private static AppBundleResult Failure(Stopwatch started, string headline, (int ExitCode, string Output) run) =>
        new(false, [], 0, [new AppBundleDiagnostic(headline), .. run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(40).Select(l => new AppBundleDiagnostic(l))], started.Elapsed);

    /// <summary>The only variables of the host's environment a build child may see (plan 33 section 3: an allow-list, never an inherited environment).</summary>
    public static IReadOnlyList<string> AllowedVariables { get; } = ["PATH", "HOME", "USERPROFILE", "TEMP", "TMP", "TMPDIR", "SystemRoot", "LOCALAPPDATA", "APPDATA"];

    /// <summary>
    /// The environment of a build child: the allow-listed variables the host has, and <c>CI</c> and <c>NO_COLOR</c>. Nothing else is passed, so a host's data protection key ring, signing key, secrets, connection strings and every <c>DBDATAKIT_*</c> variable
    /// stay out of it, whatever the host holds.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ChildEnvironment(Func<string, string?> host)
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in AllowedVariables)
            if (host(name) is { } value) environment[name] = value;
        environment["CI"] = "1";
        environment["NO_COLOR"] = "1";
        return environment;
    }

    private async Task<(int ExitCode, string Output)> RunAsync(IReadOnlyList<string> arguments, string workingDirectory, CancellationToken cancellationToken, bool isolated = false)
    {
        var wrapped = isolated ? NetworkIsolator.Wrap(bunPath, arguments) : null;
        var info = new ProcessStartInfo(wrapped?.FileName ?? bunPath) { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in wrapped?.Arguments ?? arguments) info.ArgumentList.Add(argument);
        // only what a build needs: the server's own environment (tokens, secrets, connection strings) stays out of the child
        info.Environment.Clear();
        foreach (var (name, value) in ChildEnvironment(Environment.GetEnvironmentVariable)) info.Environment[name] = value;

        using var process = Process.Start(info) ?? throw new System.ComponentModel.Win32Exception("the process did not start");
        process.StandardInput.Close();
        var text = new StringBuilder();
        async Task Pump(StreamReader reader) { string? line; while ((line = await reader.ReadLineAsync(CancellationToken.None)) is not null) lock (text) text.AppendLine(line); }
        var pumps = Task.WhenAll(Pump(process.StandardOutput), Pump(process.StandardError));
        try { await process.WaitForExitAsync(cancellationToken); }
        catch (OperationCanceledException) { try { process.Kill(true); } catch (InvalidOperationException) { } throw; }
        await pumps;
        return (process.ExitCode, text.ToString());
    }
}
