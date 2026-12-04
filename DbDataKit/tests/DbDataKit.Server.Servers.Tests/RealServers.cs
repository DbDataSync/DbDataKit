using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>A program of the suite started from its built output (<c>dotnet exec &lt;dll&gt;</c>), with what it printed kept so a failure can show it.</summary>
internal sealed class RealProcess : IAsyncDisposable
{
    private readonly Process process;
    private readonly StringBuilder output = new();

    private RealProcess(Process process) => this.process = process;

    public int Id => process.Id;

    /// <summary>The program has ended.</summary>
    public bool HasExited => process.HasExited;

    /// <summary>The processes this program started (its task processes), found by walking the parent ids of <c>/proc</c> (Linux); each is a process of this test's own tree, never another one on the machine.</summary>
    public IReadOnlyList<(int Pid, string Command)> Descendants()
    {
        var parents = new Dictionary<int, int>();
        var commands = new Dictionary<int, string>();
        foreach (var directory in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(directory), out var pid)) continue;
            try
            {
                var stat = File.ReadAllText(Path.Combine(directory, "stat"));
                parents[pid] = int.Parse(stat[(stat.LastIndexOf(')') + 2)..].Split(' ')[1]);
                commands[pid] = File.ReadAllText(Path.Combine(directory, "cmdline")).Replace('\0', ' ');
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { /* gone while looked at */ }
        }

        var found = new List<(int, string)>();
        var queue = new Queue<int>([process.Id]);
        while (queue.Count > 0)
        {
            var parent = queue.Dequeue();
            foreach (var (pid, _) in parents.Where(p => p.Value == parent).ToList())
            {
                found.Add((pid, commands.GetValueOrDefault(pid, "")));
                queue.Enqueue(pid);
            }
        }

        return found;
    }

    public string Output { get { lock (output) return output.ToString(); } }

    public static RealProcess Start(string dll, IEnumerable<string> arguments, string? input = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = input is not null, UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add("exec");
        info.ArgumentList.Add(dll);
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        foreach (var (name, value) in environment ?? new Dictionary<string, string>()) info.Environment[name] = value;
        var process = new Process { StartInfo = info };
        var started = new RealProcess(process);
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (started.output) started.output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (started.output) started.output.AppendLine(e.Data); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (input is not null) { process.StandardInput.Write(input); process.StandardInput.Close(); }
        return started;
    }

    /// <summary>Runs a command of the program to its end and returns what it printed; a command that does not exit 0 fails the test with its output.</summary>
    public static async Task<string> RunAsync(string dll, params string[] arguments) => await RunWithInputAsync(dll, null, arguments);

    public static Task<string> RunWithInputAsync(string dll, string? input, params string[] arguments) => RunWithEnvironmentAsync(dll, input, null, arguments);

    /// <summary>As <see cref="RunAsync"/>, with variables added to the program's environment (a state database the program shares with another, say).</summary>
    public static async Task<string> RunWithEnvironmentAsync(string dll, string? input, IReadOnlyDictionary<string, string>? environment, params string[] arguments)
    {
        await using var run = Start(dll, arguments, input, environment);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        await run.process.WaitForExitAsync(timeout.Token);
        run.process.WaitForExit();   // lets the output readers finish
        Assert.True(run.process.ExitCode == 0, $"`{string.Join(' ', arguments)}` exited {run.process.ExitCode}:\n{run.Output}");
        return run.Output;
    }

    /// <summary>Waits for the program to end and returns its exit code; -1 when it still runs after <paramref name="timeout"/>.</summary>
    public async Task<int> WaitForExitAsync(TimeSpan timeout)
    {
        using var limit = new CancellationTokenSource(timeout);
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { return -1; }
        process.WaitForExit();   // lets the output readers finish
        return process.ExitCode;
    }

    /// <summary>Waits until the address answers (a server's health), or fails with what the program printed.</summary>
    public async Task WaitUntilAsync(Uri url, TimeSpan timeout)
    {
        using var http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true });
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            if (process.HasExited) Assert.Fail($"The server exited with {process.ExitCode} before it answered at {url}:\n{Output}");
            try { if ((await http.GetAsync(url)).IsSuccessStatusCode) return; }
            catch (HttpRequestException) { }
            await Task.Delay(250);
        }
        Assert.Fail($"The server did not answer at {url} within {timeout.TotalSeconds:0} s:\n{Output}");
    }

    /// <summary>Ends the program and what it started, and waits for it to be gone, so its ports are free again.</summary>
    public async Task KillAsync(TimeSpan timeout)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        await WaitForExitAsync(timeout);
    }

    public ValueTask DisposeAsync()
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        process.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>Where the programs are and what they need: found from this assembly's own place, so the same test runs from any folder.</summary>
internal static class Programs
{
    public static string RepositoryRoot { get; } = FindRoot();

    private static string Configuration => new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)).Parent!.Name;   // .../bin/<Configuration>/net10.0/

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "DbDataKit.slnx"))) return directory.FullName;
        throw new InvalidOperationException("The repository root (the folder with DbDataKit.slnx) was not found above the test's own folder.");
    }

    private static string Built(string project, string dll)
    {
        var path = Path.Combine(RepositoryRoot, project, "bin", Configuration, "net10.0", dll);
        // not a skip: the test needs the real program, and says which build makes it
        Assert.True(File.Exists(path), $"{path} is not built. Build it first: dotnet build {project} -c {Configuration}");
        return path;
    }

    public static string Gateway => Built("DbDataGateway/src/DbDataGateway.Server", "dbdatagateway.dll");

    public static string Sync => Built("DbDataSync/src/DbDataSync.Cli", "DbDataSync.Cli.dll");

    public static string Runner => Built("DbDataRunner/src/DbDataRunner.Server", "dbdatarunner.dll");

    /// <summary>The dbdatastore program as built, the files of the runtime package <c>dbdatastore-runtime</c> in the tests (plan 33 SC24).</summary>
    public static string StoreBuildOutput
    {
        get
        {
            Built("DbDataStore/src/DbDataStore.Server", "dbdatastore.dll");
            return Path.Combine(RepositoryRoot, "DbDataStore/src/DbDataStore.Server", "bin", Configuration, "net10.0");
        }
    }

    /// <summary>The Sync engine as built (the TaskRunner's output folder), the files of the runtime package <c>dbdatasync-runtime</c> in the tests.</summary>
    public static string EngineBuildOutput
    {
        get
        {
            Built("DbDataSync/src/DbDataSync.TaskRunner", "DbDataSync.TaskRunner.dll");
            return Path.Combine(RepositoryRoot, "DbDataSync/src/DbDataSync.TaskRunner", "bin", Configuration, "net10.0");
        }
    }

    /// <summary>
    /// The version of the test's <c>dbdatasync-runtime</c> package: the release line the Workspace's Sync packaging stamps into a package's runtime range (<c>0.1.0</c> for a library built as <c>0.1.0</c>, whose
    /// packages accept <c>0.1.x</c>), so a set a Workspace server builds runs on it.
    /// </summary>
    public static string SyncRuntimeVersion
    {
        get
        {
            var version = (typeof(DbDataSync.TaskRunner.Runner.ReplicationSetPackage).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "").Split('-', '+')[0].Split('.');
            return version.Length >= 2 && version.Take(2).All(p => p.Length > 0 && p.All(char.IsAsciiDigit)) ? $"{version[0]}.{version[1]}.0" : "1.0.0";
        }
    }

    /// <summary>The runner's sample package as built (its job <c>ok</c> speaks the Runner's protocol and succeeds), the files a test publishes to a real runner.</summary>
    public static string TestPackageBuildOutput
    {
        get
        {
            Built("Shared/tests/DbDataKit.Runner.TestPackage", "DbDataKit.Runner.TestPackage.dll");
            return Path.Combine(RepositoryRoot, "Shared/tests/DbDataKit.Runner.TestPackage", "bin", Configuration, "net10.0");
        }
    }

    private static readonly HashSet<int> Issued = [];

    /// <summary>
    /// A free port that no other test of this process was given. The program that is started on it binds it later, so two tests asking at the same moment
    /// could each be handed the port the operating system had just freed, and a test would then pair with another test's server (the pairing code is refused).
    /// </summary>
    public static int FreePort()
    {
        while (true)
        {
            int port;
            using (var listener = new TcpListener(IPAddress.Loopback, 0))
            {
                listener.Start();
                port = ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            lock (Issued) if (Issued.Add(port)) return port;
        }
    }

    /// <summary>The code a <c>server pair</c> command printed.</summary>
    public static string CodeIn(string output) => Regex.Match(output, @"Pairing code: (\S+)").Groups[1].Value is { Length: > 0 } code ? code : throw new InvalidOperationException($"No pairing code in:\n{output}");
}
