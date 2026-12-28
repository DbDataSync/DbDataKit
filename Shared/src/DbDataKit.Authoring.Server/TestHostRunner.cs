using System.Diagnostics;
using System.Globalization;
using DbDataKit.Files;
using DbDataKit.Runner;
using DbDataKit.Runner.Packaging;
using DbDataKit.Sandbox;

namespace DbDataKit.Authoring.Server;

/// <summary>
/// Where the tests of author code run (an integration's tests, a Sync script's test): the server's sandbox (<see cref="Launcher"/>: the sandbox launcher, or the host service that started this server's container),
/// with <see cref="Missing"/> deciding when none answers, and the limits of one run. <see cref="TestHost"/> is the test host's <c>dbdatakit-testhost.dll</c>; null: <c>testhost/</c> beside this server.
/// </summary>
public sealed record TestHostSettings(ISandboxClient? Launcher, SandboxMissing Missing, string Service = "Workspace")
{
    public int MemoryMb { get; init; } = 1024;

    public double Cpus { get; init; } = 1;

    public int Processes { get; init; } = 256;

    /// <summary>The launcher's runtime the test host runs in: an image with the .NET runtime.</summary>
    public string Runtime { get; init; } = "dotnet";

    public string? TestHost { get; init; }

    /// <summary>Where a run without the sandbox (<c>sandbox.missing: allow</c>) is recorded: what ran, for whom, and why no sandbox ran it.</summary>
    public Action<TestRunUnsandboxed>? Unsandboxed { get; init; }

    /// <summary>The test host's program file.</summary>
    public string TestHostPath => TestHost ?? Path.Combine(AppContext.BaseDirectory, "testhost", IntegrationTestRun.Program + ".dll");
}

/// <summary>
/// A test run that ran without the sandbox, for the audit: no sandbox answered (<paramref name="Why"/>) and <c>sandbox.missing</c> is <c>allow</c>. <paramref name="Command"/> is the audit's command
/// (<see cref="IntegrationTests.UnsandboxedAuditCommand"/>, <see cref="SyncScriptTests.UnsandboxedAuditCommand"/>) and <paramref name="Target"/> what ran (<c>project/draft</c>, and the script for a script's test).
/// </summary>
public sealed record TestRunUnsandboxed(string Command, string Target, string Project, string Workspace, string Person, string Why);

/// <summary>How a run of the test host went: <c>sandboxed</c>, <c>unsandboxed-allowed</c>, <c>refused</c> or <c>not-run</c>; what it answered, or why there is no answer.</summary>
public sealed record TestHostRun<T>(string Isolation, T? Result, string? Problem) where T : class;

/// <summary>
/// Runs the test host on a staged run folder: in a container of the sandbox launcher that may read only the test host and write only its run's folder, with no network, no secret and a time limit; or, when no
/// sandbox answers, as <c>sandbox.missing</c> says: <c>refuse</c> runs nothing and says so, naming the setting; <c>allow</c> runs it as a child process with a cleared environment, and the run is recorded for the
/// audit. The folder's request decides what the test host runs; <paramref name="settings"/> are the server's.
/// Design: docs/integrations.md#running-the-tests-in-the-sandbox
/// </summary>
public sealed class TestHostRunner(TestHostSettings settings)
{
    /// <summary>The folder under the launcher's <c>shared</c> folder that holds the test host, one folder per hash of its files.</summary>
    public const string TestHostShares = "testhost";

    /// <summary>The platform the sandbox's containers run: Linux on x64, on Linux and in wslc on Windows alike.</summary>
    public const string SandboxPlatform = RuntimePlatforms.LinuxX64;

    /// <summary>
    /// The platform the test host will run on, so a package is built with the native libraries that load there: <see cref="SandboxPlatform"/> when the launcher answers, otherwise this machine's, where a run at
    /// <c>sandbox.missing: allow</c> starts the test host as a child process. A launcher that answers its question with a refusal is there, so the run goes to it.
    /// </summary>
    public async Task<string> PlatformAsync(CancellationToken cancellationToken)
    {
        if (settings.Launcher is not { } launcher) return RuntimePlatforms.Current;
        try
        {
            await launcher.LimitsAsync(cancellationToken).ConfigureAwait(false);
            return SandboxPlatform;
        }
        // recovery: a launcher that refuses the limits call still runs on its own platform
        catch (SandboxRefusedException)
        {
            return SandboxPlatform;
        }
        // recovery: with no sandbox launcher the tests run on this machine's platform
        catch (SandboxUnavailableException)
        {
            return RuntimePlatforms.Current;
        }
    }

    /// <summary>
    /// Runs the test host on <paramref name="stage"/> for at most <paramref name="timeout"/>; <paramref name="read"/> takes the answer from the run's folder once the host exited with 0 and
    /// <paramref name="resultFile"/> exists. <paramref name="unsandboxed"/> is what the audit records when the run goes ahead without the sandbox (its <c>Why</c> is filled in here). <paramref name="natives"/>, a folder of
    /// the stage, comes first where the system's loader looks for a native library's own dependencies (<see cref="NativeSearchPath"/>), as it does for a task on a Runner.
    /// </summary>
    public async Task<TestHostRun<T>> RunAsync<T>(string stage, TimeSpan timeout, string resultFile, Func<string, T> read, TestRunUnsandboxed unsandboxed, CancellationToken cancellationToken, string? natives = null) where T : class
    {
        var host = settings.TestHostPath;
        if (!File.Exists(host)) return new("not-run", null, $"The test host {host} is not installed beside the server; the tests were not run.");
        string why;
        if (settings.Launcher is { } launcher)
        {
            try
            {
                return await RunSandboxedAsync(launcher, host, stage, timeout, resultFile, read, natives, cancellationToken).ConfigureAwait(false);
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
        if (refusal is not null) return new("refused", null, refusal);
        settings.Unsandboxed?.Invoke(unsandboxed with { Why = why });
        return await RunUnsandboxedAsync(host, stage, timeout, resultFile, read, natives, cancellationToken).ConfigureAwait(false);
    }

    private async Task<TestHostRun<T>> RunSandboxedAsync<T>(ISandboxClient launcher, string host, string stage, TimeSpan timeout, string resultFile, Func<string, T> read, string? natives, CancellationToken cancellationToken) where T : class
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
            // the launcher did not say its ceilings: the run asks for its own limits, and the launcher lowers them if it must
        }

        var variables = new Dictionary<string, string>(StringComparer.Ordinal) { ["HOME"] = "/tmp", ["TMPDIR"] = "/tmp", ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1" };
        if (natives is not null) NativeSearchPath.Prepend(variables, "/work/" + natives.Replace('\\', '/'), SandboxPlatform);
        var request = new SandboxRequest("test-" + Guid.NewGuid().ToString("N"), settings.Runtime, ["dotnet", $"/input/{share}/{IntegrationTestRun.Program}.dll", "/work"], [share], variables,
            memory, cpus, processes, seconds);
        await using var run = await launcher.CreateRunAsync(request, cancellationToken).ConfigureAwait(false);
        // links where the run's folder is on the stage's volume, so the package's files (a large native library) are not written again for the run; the stage is this run's alone and is read
        // again only when the sandbox did not start the run, so a test that writes to a file of its folder changes nothing anyone reads
        Link(stage, run.Folder);
        var result = await run.StartAsync(cancellationToken).ConfigureAwait(false);
        if (result.Unavailable is { } gone) throw new SandboxUnavailableException(gone);
        return Read(run.Folder, result.ExitCode, result.TimedOut, (result.Refused ?? result.Failure) is { } why ? $"{launcher.Name} did not run the tests: {why}" : null, result.Stderr, "sandboxed", resultFile, read);
    }

    private static async Task<TestHostRun<T>> RunUnsandboxedAsync<T>(string host, string stage, TimeSpan timeout, string resultFile, Func<string, T> read, string? natives, CancellationToken cancellationToken) where T : class
    {
        var start = new ProcessStartInfo(DotnetHost(), [host, stage]) { RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = stage, UseShellExecute = false };
        // a cleared environment: the server's variables (its folders, its secrets' locations) are not the test's
        start.Environment.Clear();
        foreach (var name in new[] { "PATH", "DOTNET_ROOT", "SYSTEMROOT" })
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value) start.Environment[name] = value;
        start.Environment["HOME"] = stage;
        if (natives is not null)
        {
            var environment = new Dictionary<string, string>(start.Environment.Where(e => e.Value is not null).Select(e => KeyValuePair.Create(e.Key, e.Value!)), StringComparer.Ordinal);
            NativeSearchPath.Prepend(environment, Path.Combine(stage, natives), RuntimePlatforms.Current);
            start.Environment.Clear();
            foreach (var (name, value) in environment) start.Environment[name] = value;
        }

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
        return Read(stage, process.ExitCode, timedOut, null, await stderr.ConfigureAwait(false), "unsandboxed-allowed", resultFile, read);
    }

    private static TestHostRun<T> Read<T>(string folder, int exitCode, bool timedOut, string? refused, string stderr, string isolation, string resultFile, Func<string, T> read) where T : class
    {
        if (refused is not null) return new(isolation, null, refused);
        if (timedOut) return new(isolation, null, "The tests ran longer than their time limit and were stopped.");
        var result = Path.Combine(folder, resultFile);
        if (exitCode != IntegrationTestRun.Ran || !File.Exists(result))
            return new(isolation, null, $"The test host ended with code {exitCode.ToString(CultureInfo.InvariantCulture)} and no result: {Last(stderr)}");
        return new(isolation, read(result), null);
    }

    /// <summary>Copies the files of <paramref name="from"/> under <paramref name="to"/>, keeping their folders, those <paramref name="take"/> accepts by their path relative to <paramref name="from"/> (all, when null).</summary>
    public static void Copy(string from, string to, Func<string, bool>? take = null)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(from, file).Replace('\\', '/');
            if (take is not null && !take(relative)) continue;
            var target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    /// <summary>Moves the files of <paramref name="from"/> under <paramref name="to"/>, keeping their folders: a rename on one volume, a copy and a delete across volumes.</summary>
    public static void Move(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).ToList())
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(file, target);
        }
    }

    /// <summary>Puts the files of <paramref name="from"/> under <paramref name="to"/>, keeping their folders, each a hard link where the system makes one and a copy where it does not (another volume).</summary>
    public static void Link(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!FileLinks.TryCreateHardLink(target, file)) File.Copy(file, target);
        }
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
