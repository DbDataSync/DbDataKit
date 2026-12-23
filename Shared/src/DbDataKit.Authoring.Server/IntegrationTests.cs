using System.Diagnostics;
using System.Globalization;
using DbDataKit.Runner.Packaging;
using DbDataKit.Sandbox;

namespace DbDataKit.Authoring.Server;

/// <summary>
/// Where an integration's tests run: the server's sandbox (<see cref="Launcher"/>: the sandbox launcher, or the host service that started this server's container), with <see cref="Missing"/> deciding when none
/// answers, and the limits of one test run. <see cref="TestHost"/> is the test host's <c>dbdatakit-testhost.dll</c>; null: <c>testhost/</c> beside this server.
/// </summary>
public sealed record IntegrationTestSettings(ISandboxClient? Launcher, SandboxMissing Missing, string Service = "Workspace")
{
    public int MemoryMb { get; init; } = 1024;

    public double Cpus { get; init; } = 1;

    public int Processes { get; init; } = 256;

    /// <summary>The launcher's runtime the test host runs in: an image with the .NET runtime.</summary>
    public string Runtime { get; init; } = "dotnet";

    public string? TestHost { get; init; }

    /// <summary>Where a run without the sandbox (<c>sandbox.missing: allow</c>) is recorded: the project, the draft, the person who asked and why no sandbox ran it.</summary>
    public Action<IntegrationTestUnsandboxed>? Unsandboxed { get; init; }
}

/// <summary>A test run that ran without the sandbox, for the audit: no sandbox answered (<paramref name="Why"/>) and <c>sandbox.missing</c> is <c>allow</c>.</summary>
public sealed record IntegrationTestUnsandboxed(string Project, string Workspace, string Person, string Why);

/// <summary>
/// One test run of an integration draft: how it ran (<see cref="Isolation"/>: <c>sandboxed</c>, <c>unsandboxed-allowed</c>, or <c>refused</c> when no sandbox answered at <c>sandbox.missing: refuse</c>, or
/// <c>not-run</c> when the package did not build), each test's outcome, and the findings with their files.
/// </summary>
public sealed record IntegrationTestReport(bool Ok, string Message, string Isolation, IReadOnlyList<TestOutcome> Tests, IReadOnlyList<BuildDiagnostic> Diagnostics);

/// <summary>
/// Runs the tests of an integration draft. The server builds the package and compiles the tests in its own process, which runs none of the project's code; the test host then runs them in a container of the
/// sandbox launcher that may read only the test host and write only its run's folder (the package, a copy of the draft for fixtures and the compiled tests), with no network, no secret and a time limit. A test
/// reaches its slots only through connection fakes (<c>TestConnections</c>). When no sandbox answers, <c>sandbox.missing</c> decides: <c>refuse</c> runs nothing and says so, naming the setting; <c>allow</c>
/// runs the test host as a child process with a cleared environment, labelled Unsandboxed (allowed), and the run is recorded in the audit.
/// Design: docs/integrations.md#running-the-tests-in-the-sandbox
/// </summary>
public sealed class IntegrationTests(IntegrationBuildSettings build, IntegrationTestSettings settings)
{
    /// <summary>The folder under the launcher's <c>shared</c> folder that holds the test host, one folder per hash of its files.</summary>
    public const string TestHostShares = "testhost";

    /// <summary>The audit's command for a test run without the sandbox (<c>sandbox.missing: allow</c>).</summary>
    public const string UnsandboxedAuditCommand = "integration.test.unsandboxed";

    /// <summary>How long one test may run (<see cref="IntegrationTester.TestTimeout"/>); a run may take this for each test and a minute more.</summary>
    public static TimeSpan RunTimeout(int tests) => IntegrationTester.TestTimeout * Math.Max(1, tests) + TimeSpan.FromMinutes(1);

    public async Task<IntegrationTestReport> RunAsync(string root, string project, string workspace, string person, CancellationToken cancellationToken)
    {
        root = Path.GetFullPath(root);
        var scratch = Directory.CreateTempSubdirectory("dbdatakit-integration-test-").FullName;
        try
        {
            var packaged = Path.Combine(scratch, "build");
            var options = build.Options(writeLock: false, IntegrationTester.TestLibrariesIn(Path.GetDirectoryName(TestHostPath())!));
            var built = IntegrationProject.ProjectFile(root) is { } file
                ? await CsxPackageBuilder.BuildCompiledAsync(root, file, packaged, options, cancellationToken).ConfigureAwait(false)
                : await CsxPackageBuilder.BuildAsync(root, packaged, options, cancellationToken).ConfigureAwait(false);
            if (!built.Succeeded) return new(false, built.Message, "not-run", [], built.Diagnostics);

            var tests = await IntegrationTester.CompileTestsAsync(root, built, options, cancellationToken).ConfigureAwait(false);
            if (tests.Count == 0)
            {
                var none = IntegrationTester.NoTests(built);
                return new(true, none.Message, "not-run", [], none.Diagnostics);
            }

            var stage = Path.Combine(scratch, "run");
            Stage(root, built, tests, stage);
            var (isolation, outcomes, problem) = await RunStagedAsync(stage, tests.Count, project, workspace, person, cancellationToken).ConfigureAwait(false);
            if (outcomes is null) return new(false, problem!, isolation, [], [.. built.Diagnostics, BuildDiagnostic.Error("DBD-INT-TEST-RUN", problem!)]);
            var result = IntegrationTester.Result(built, outcomes);
            return new(result.Succeeded, result.Message, isolation, outcomes, result.Diagnostics);
        }
        finally
        {
            try { Directory.Delete(scratch, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a file the test host's account wrote; the temp folder's to clean */ }
        }
    }

    /// <summary>The run's folder: the package's assemblies in <c>package/</c>, a copy of the draft without its git folder in <c>project/</c>, each compiled test in <c>tests/</c>, and the request.</summary>
    private static void Stage(string root, PackageBuildResult built, IReadOnlyList<CompiledTest> tests, string stage)
    {
        var bin = Path.GetDirectoryName(built.AssemblyPath!)!;
        Copy(bin, Path.Combine(stage, "package"), _ => true);
        Copy(root, Path.Combine(stage, "project"), relative => relative.Split('/')[0] is not (".git" or "bin" or "obj" or ".build"));
        Directory.CreateDirectory(Path.Combine(stage, "tests"));
        var scripts = new List<TestRunScript>();
        for (var i = 0; i < tests.Count; i++)
        {
            string? image = null;
            if (tests[i].Image is { } bytes)
            {
                image = $"tests/{i.ToString(CultureInfo.InvariantCulture)}.dll";
                File.WriteAllBytes(Path.Combine(stage, image), bytes);
            }

            scripts.Add(new TestRunScript(tests[i].File, image, tests[i].Error));
        }

        IntegrationTestRun.Write(Path.Combine(stage, IntegrationTestRun.RequestFile), new TestRunRequest(IntegrationTestRun.Version, "package", "project", scripts));
    }

    private static void Copy(string from, string to, Func<string, bool> take)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(from, file).Replace('\\', '/');
            if (!take(relative)) continue;
            var target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private string TestHostPath() => settings.TestHost ?? Path.Combine(AppContext.BaseDirectory, "testhost", IntegrationTestRun.Program + ".dll");

    private async Task<(string Isolation, IReadOnlyList<TestOutcome>? Outcomes, string? Problem)> RunStagedAsync(string stage, int count, string project, string workspace, string person, CancellationToken cancellationToken)
    {
        var host = TestHostPath();
        if (!File.Exists(host)) return ("not-run", null, $"The test host {host} is not installed beside the server; the tests were not run.");
        var timeout = RunTimeout(count);
        string why;
        if (settings.Launcher is { } launcher)
        {
            try
            {
                return await RunSandboxedAsync(launcher, host, stage, timeout, cancellationToken).ConfigureAwait(false);
            }
            catch (SandboxUnavailableException ex)
            {
                why = ex.Message;
            }
        }
        else
        {
            why = "This server has no sandbox section in its settings.";
        }

        var (_, refusal) = SandboxMissingSetting.Unavailable(why, settings.Missing, settings.Service);
        if (refusal is not null) return ("refused", null, refusal);
        settings.Unsandboxed?.Invoke(new IntegrationTestUnsandboxed(project, workspace, person, why));
        return await RunUnsandboxedAsync(host, stage, timeout, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(string, IReadOnlyList<TestOutcome>?, string?)> RunSandboxedAsync(ISandboxClient launcher, string host, string stage, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var share = await SandboxFolderShares.ShareAsync(launcher, TestHostShares, Path.GetDirectoryName(host)!, null, cancellationToken).ConfigureAwait(false);
        var (seconds, memory, cpus, processes) = ((int)Math.Ceiling(timeout.TotalSeconds), settings.MemoryMb, settings.Cpus, settings.Processes);
        try
        {
            // each limit within the launcher's ceiling
            var ceilings = await launcher.LimitsAsync(cancellationToken).ConfigureAwait(false);
            (seconds, memory, cpus, processes) = (Math.Min(seconds, ceilings.TimeoutSeconds), Math.Min(memory, ceilings.MemoryMb), Math.Min(cpus, ceilings.Cpus), Math.Min(processes, ceilings.Processes));
        }
        catch (SandboxRefusedException)
        {
            // the launcher did not say its ceilings: the run asks for its own time limit, and the launcher lowers it if it must
        }

        var variables = new Dictionary<string, string>(StringComparer.Ordinal) { ["HOME"] = "/tmp", ["TMPDIR"] = "/tmp", ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1" };
        var request = new SandboxRequest("test-" + Guid.NewGuid().ToString("N"), settings.Runtime, ["dotnet", $"/input/{share}/{IntegrationTestRun.Program}.dll", "/work"], [share], variables,
            memory, cpus, processes, seconds);
        await using var run = await launcher.CreateRunAsync(request, cancellationToken).ConfigureAwait(false);
        Copy(stage, run.Folder, _ => true);
        var result = await run.StartAsync(cancellationToken).ConfigureAwait(false);
        if (result.Unavailable is { } gone) throw new SandboxUnavailableException(gone);
        return Read(run.Folder, result.ExitCode, result.TimedOut, (result.Refused ?? result.Failure) is { } why ? $"{launcher.Name} did not run the tests: {why}" : null, result.Stderr, "sandboxed");
    }

    private static async Task<(string, IReadOnlyList<TestOutcome>?, string?)> RunUnsandboxedAsync(string host, string stage, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(DotnetHost(), [host, stage]) { RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = stage, UseShellExecute = false };
        // a cleared environment: the server's variables (its folders, its secrets' locations) are not the test's
        start.Environment.Clear();
        foreach (var name in new[] { "PATH", "DOTNET_ROOT", "SYSTEMROOT" })
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value) start.Environment[name] = value;
        start.Environment["HOME"] = stage;
        start.Environment["TMPDIR"] = Path.Combine(stage, "tmp");
        Directory.CreateDirectory(Path.Combine(stage, "tmp"));
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"The test host {host} did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        var timedOut = false;
        try { await process.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            timedOut = true;
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }

        await stdout.ConfigureAwait(false);
        return Read(stage, process.ExitCode, timedOut, null, await stderr.ConfigureAwait(false), "unsandboxed-allowed");
    }

    private static (string, IReadOnlyList<TestOutcome>?, string?) Read(string folder, int exitCode, bool timedOut, string? refused, string stderr, string isolation)
    {
        if (refused is not null) return (isolation, null, refused);
        if (timedOut) return (isolation, null, "The tests ran longer than their time limit and were stopped.");
        var result = Path.Combine(folder, IntegrationTestRun.ResultFile);
        if (exitCode != IntegrationTestRun.Ran || !File.Exists(result))
            return (isolation, null, $"The test host ended with code {exitCode.ToString(CultureInfo.InvariantCulture)} and no result: {Last(stderr)}");
        var read = IntegrationTestRun.Read<TestRunResult>(result);
        return (isolation, [.. read.Tests.Select(t => new TestOutcome(t.File, t.Passed, t.Message, TimeSpan.FromMilliseconds(t.Milliseconds)))], null);
    }

    private static string Last(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? "it wrote nothing on its standard error." : string.Join(" ", lines.TakeLast(5));
    }

    private static string DotnetHost()
    {
        var current = Environment.ProcessPath;
        if (current is not null && Path.GetFileNameWithoutExtension(current).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) return current;
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } fromSdk && File.Exists(fromSdk)) return fromSdk;
        var runtime = System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory().TrimEnd(Path.DirectorySeparatorChar);
        var root = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(runtime)))!;
        var dotnet = Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        return File.Exists(dotnet) ? dotnet : "dotnet";
    }
}
