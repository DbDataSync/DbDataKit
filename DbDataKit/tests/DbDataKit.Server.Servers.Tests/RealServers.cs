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

    /// <remarks>
    /// A program run on a directory (<c>--repo</c>, or the Gateway's <c>--Gateway:DataDirectory=</c>) whose test names no state for it (no
    /// <c>DBDATAKIT_STATE_*</c> variable in <paramref name="environment"/>, no <c>--Gateway:State:</c> argument) is given the state variables of that
    /// directory's database on the run's engine (<see cref="TestFolderStates"/>), its password among them.
    /// </remarks>
    public static RealProcess Start(string dll, IEnumerable<string> arguments, string? input = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = input is not null, UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add("exec");
        info.ArgumentList.Add(dll);
        var listed = arguments.ToList();
        foreach (var argument in listed) info.ArgumentList.Add(argument);
        var variables = new Dictionary<string, string>(environment ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        if (DirectoryOf(listed) is { } directory && !variables.Keys.Any(k => k.StartsWith("DBDATAKIT_STATE_", StringComparison.Ordinal)) && !listed.Any(a => a.StartsWith("--Gateway:State:", StringComparison.Ordinal)))
            foreach (var (name, value) in TestFolderStates.ChildVariables(directory)) variables[name] = value;

        foreach (var (name, value) in variables) info.Environment[name] = value;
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

    /// <summary>The directory a program runs on: what <c>--repo</c> or the Gateway's <c>--Gateway:DataDirectory=</c> names; null when neither is given.</summary>
    private static string? DirectoryOf(IReadOnlyList<string> arguments)
    {
        var repo = arguments.ToList().IndexOf("--repo");
        if (repo >= 0 && repo + 1 < arguments.Count) return arguments[repo + 1];
        const string Gateway = "--Gateway:DataDirectory=";
        return arguments.FirstOrDefault(a => a.StartsWith(Gateway, StringComparison.Ordinal))?[Gateway.Length..];
    }

    /// <summary>
    /// A Runner server on a port of its own (<c>server run --repo &lt;directory&gt; --listen https://127.0.0.1:&lt;port&gt;</c> and <paramref name="more"/>),
    /// started through <see cref="StartOnFreePortsAsync"/> and answering at <c>/health</c>; returns it and its address.
    /// </summary>
    /// <summary>
    /// The channels a Runner of <paramref name="directory"/> serves: its group's <c>runner.yaml</c> in its copy of the console's configuration, which the
    /// Runner reads at its start (the volume is the directory in these tests).
    /// </summary>
    public static void RunnerChannels(string directory, params string[] channels)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "runner.yaml"), $"schema: runner/2\nchannels: [{string.Join(", ", channels)}]\n");
    }

    public static async Task<(RealProcess Process, Uri Url)> StartRunnerAsync(string dll, string directory, IEnumerable<string>? more = null, IReadOnlyDictionary<string, string>? environment = null, TimeSpan? timeout = null) =>
        await StartOnFreePortsAsync(
            () => new Uri($"https://127.0.0.1:{Programs.FreePort()}"),
            url => Start(dll, ["server", "run", "--repo", directory, "--listen", url.AbsoluteUri.TrimEnd('/'), .. more ?? []], environment: environment),
            url => new Uri(url, "/health"),
            timeout ?? TimeSpan.FromSeconds(90));

    /// <summary>
    /// A Gateway server of its own data folder with its three listeners on ports of their own and its management API on (<c>server run</c> with the
    /// listeners on the command line), started through <see cref="StartOnFreePortsAsync"/> and answering at <paramref name="health"/> on the
    /// management listener; returns it and the management listener's address.
    /// </summary>
    public static async Task<(RealProcess Process, Uri Management)> StartGatewayAsync(string directory, IReadOnlyDictionary<string, string>? environment = null, string health = "/health/live", TimeSpan? timeout = null)
    {
        var (process, management, _) = await StartGatewayWithPublicAsync(directory, environment: environment, health: health, timeout: timeout);
        return (process, management);
    }

    /// <summary>Starts a Gateway as <see cref="StartGatewayAsync"/> does, with <paramref name="more"/> after its own arguments (its modules, say), and gives the address of its public listener too, where its HTTP modules answer.</summary>
    public static async Task<(RealProcess Process, Uri Management, Uri Public)> StartGatewayWithPublicAsync(string directory, IEnumerable<string>? more = null, IReadOnlyDictionary<string, string>? environment = null,
        string health = "/health/live", TimeSpan? timeout = null)
    {
        var (process, ports) = await StartOnFreePortsAsync(
            () => (Flight: Programs.FreePort(), Public: Programs.FreePort(), Management: new Uri($"https://127.0.0.1:{Programs.FreePort()}")),
            ports => Start(Programs.Gateway, ["server", "run", $"--Gateway:DataDirectory={directory}", $"--Gateway:FlightSql:Listen=https://127.0.0.1:{ports.Flight}",
                $"--Gateway:Public:Listen=https://127.0.0.1:{ports.Public}", "--Gateway:Management:Enabled=true", $"--Gateway:Management:Listen={ports.Management.AbsoluteUri.TrimEnd('/')}",
                "--Gateway:Management:LocalChannel=false", .. more ?? []], environment: environment),
            ports => new Uri(ports.Management, health),
            timeout ?? TimeSpan.FromSeconds(90));
        return (process, ports.Management, new Uri($"https://127.0.0.1:{ports.Public}"));
    }

    /// <summary>
    /// Starts a server that the test expects to end (a start refused at its join step, say) and waits for its end; when it ended because a port it
    /// was given was held by another program (<see cref="LostAPort"/>), <paramref name="start"/> starts it again on new ports, up to
    /// <see cref="DbDataKit.Testing.TestPorts.Attempts"/> times. Returns the program and its exit code (-1 when it still runs after <paramref name="timeout"/>).
    /// </summary>
    public static async Task<(RealProcess Process, int Exit)> StartUntilItEndsAsync(Func<RealProcess> start, TimeSpan timeout)
    {
        for (var attempt = 1; ; attempt++)
        {
            var started = start();
            var exit = await started.WaitForExitAsync(timeout);
            if (exit == -1 || !started.LostAPort || attempt == DbDataKit.Testing.TestPorts.Attempts) return (started, exit);
            await started.DisposeAsync();
        }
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

    /// <summary>Runs a command of the program to its end and returns its exit code and what it printed, whatever the code (a command expected to refuse).</summary>
    public static async Task<(int Exit, string Output)> RunToEndAsync(string dll, params string[] arguments)
    {
        await using var run = Start(dll, arguments, null, null);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        await run.process.WaitForExitAsync(timeout.Token);
        run.process.WaitForExit();   // lets the output readers finish
        return (run.process.ExitCode, run.Output);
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
        if (!await AnswersAsync(url, timeout)) Assert.Fail($"The server exited with {process.ExitCode} before it answered at {url}:\n{Output}");
    }

    /// <summary>True once the address answers; false when the program ended first (its output read to the end). A program that neither answers nor ends within <paramref name="timeout"/> fails the test.</summary>
    private async Task<bool> AnswersAsync(Uri url, TimeSpan timeout)
    {
        // a request is given a few seconds: whatever holds the port may take the connection and never answer, and the program's end is seen between requests
        using var http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { Timeout = TimeSpan.FromSeconds(5) };
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            if (process.HasExited)
            {
                process.WaitForExit();   // lets the output readers finish
                return false;
            }

            try { if ((await http.GetAsync(url)).IsSuccessStatusCode) return true; }
            catch (HttpRequestException) { }
            catch (TaskCanceledException unanswered) when (unanswered.InnerException is TimeoutException) { }
            await Task.Delay(250);
        }
        Assert.Fail($"The server did not answer at {url} within {timeout.TotalSeconds:0} s:\n{Output}");
        return false;
    }

    /// <summary>
    /// What a program of the suite prints when a port it was given is held by another program: its startup sequence's summary of a failed ports step
    /// ("The start failed at the ports step: Port 21043 cannot be bound"), or the listener's own error where no startup sequence reports it (Kestrel's
    /// "address already in use", the socket's message on Windows).
    /// </summary>
    private static readonly Regex PortTaken = new(@"start failed at the ports step|address already in use|Only one usage of each socket address", RegexOptions.IgnoreCase);

    /// <summary>The program ended because a port it was given was held by another program (<see cref="PortTaken"/>).</summary>
    public bool LostAPort => process.HasExited && PortTaken.IsMatch(Output);

    /// <summary>
    /// Starts a server on ports from <see cref="Programs.FreePort"/> and waits until it answers. A port is free only when it is handed out, so another
    /// program can bind it before the server does; the server then ends at its ports step, and this starts it again on new ports, up to
    /// <see cref="DbDataKit.Testing.TestPorts.Attempts"/> times. <paramref name="ports"/> takes the ports each time it is called (and writes again
    /// anything that names them, such as a settings file), <paramref name="start"/> starts the program on them and <paramref name="answersAt"/> is the
    /// address that answers once it is up. Any other end, and the last lost port, fails the test with what the program printed.
    /// </summary>
    public static async Task<(RealProcess Process, T Ports)> StartOnFreePortsAsync<T>(Func<T> ports, Func<T, RealProcess> start, Func<T, Uri> answersAt, TimeSpan timeout)
    {
        for (var attempt = 1; ; attempt++)
        {
            var chosen = ports();
            var started = start(chosen);
            var url = answersAt(chosen);
            bool answered;
            try { answered = await started.AnswersAsync(url, timeout); }
            catch (Exception)
            {
                await started.DisposeAsync();
                throw;
            }

            if (answered) return (started, chosen);
            var (code, output, lost) = (started.process.ExitCode, started.Output, started.LostAPort);
            await started.DisposeAsync();
            if (lost && attempt < DbDataKit.Testing.TestPorts.Attempts) continue;
            Assert.Fail($"The server exited with {code} before it answered at {url}{(lost ? $", on new ports {attempt} times" : "")}:\n{output}");
        }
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

    public static string Gateway => Built("DbDataGateway/src/DbDataGateway.Server", "dbdatakit-gateway.dll");

    public static string Sync => Built("DbDataSync/src/DbDataSync.Cli", "DbDataSync.Cli.dll");

    public static string Runner => Built("DbDataRunner/src/DbDataRunner.Server", "dbdatakit-runner.dll");

    /// <summary>The dbdatastore-runtime program as built, the files of the runtime package <c>dbdatastore-runtime</c> in the tests.</summary>
    public static string StoreBuildOutput
    {
        get
        {
            Built("DbDataStore/src/DbDataStore.Runtime", "dbdatastore-runtime.dll");
            return Path.Combine(RepositoryRoot, "DbDataStore/src/DbDataStore.Runtime", "bin", Configuration, "net10.0");
        }
    }

    /// <summary>The dbdatabuild-runtime program as built, the files of the runtime package <c>dbdatabuild-runtime</c> in the tests.</summary>
    public static string BuildRuntimeOutput
    {
        get
        {
            Built("DbDataBuild/src/DbDataBuild.Runtime", "dbdatabuild-runtime.dll");
            return Path.Combine(RepositoryRoot, "DbDataBuild/src/DbDataBuild.Runtime", "bin", Configuration, "net10.0");
        }
    }

    /// <summary>The Sync engine as built (the TaskRunner's output folder), the files of the runtime package <c>dbdatasync-runtime</c> in the tests.</summary>
    public static string EngineBuildOutput
    {
        get
        {
            Built("DbDataSync/src/DbDataSync.TaskRunner", "dbdatasync-runtime.dll");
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
            var version = (typeof(DbDataKit.Sync.Packaging.ReplicationSetPackage).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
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

    /// <summary>
    /// A free port that no other test of this process was given (<see cref="DbDataKit.Testing.TestPorts.Free"/>): it is below the range the system
    /// takes the local ports of outgoing connections from, so a client connection never holds it before the program started on it binds it. Another
    /// program can still bind it first, so a server started on it starts through <see cref="RealProcess.StartOnFreePortsAsync"/>.
    /// </summary>
    public static int FreePort() => DbDataKit.Testing.TestPorts.Free();

    /// <summary>
    /// Makes a join token for <paramref name="product"/> (<c>gateway</c>, <c>runner</c>, <c>workspace</c>) on <paramref name="console"/> and runs the
    /// <c>pair</c> command it prints with <paramref name="program"/> on <paramref name="directory"/>, so the server joins the console at its next start
    /// as a server of <paramref name="group"/> that the console may grant <paramref name="ceiling"/> on.
    /// </summary>
    public static async Task PairAsync(Microsoft.AspNetCore.Builder.WebApplication console, string program, string product, string directory, DbDataKit.Web.Trust.ServerRole ceiling,
        string? group = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        var services = console.Services;
        var joins = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<ConsoleJoins>(services);
        var token = await joins.MintAsync(new DbDataKit.Web.Trust.JoinScope(product, DbDataKit.Web.Trust.ServerRoles.Close(ceiling), group), "test", "Test");
        var consoleUrl = new Uri(new Uri(console.Urls.First()).GetLeftPart(UriPartial.Authority).Replace("localhost", "127.0.0.1", StringComparison.Ordinal));
        var command = ConsoleJoins.Command(product, new Uri(JoinByTokenTests.PeersUrl(consoleUrl, JoinByTokenTests.PeersPort(console))), token.Token, joins.RootFingerprint!);
        var said = await RealProcess.RunWithEnvironmentAsync(program, null, environment, [.. command.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..], "--repo", directory]);
        Assert.Contains("Start the server to join", said);
    }

    /// <summary>
    /// The value of the secret <paramref name="name"/> as the Runner in <paramref name="directory"/> resolves it: the group's store first (a Runner joined
    /// by a token holds its group's key, and a login sent to it is kept there), then its own; null when neither holds it.
    /// </summary>
    public static async Task<string?> RunnerSecretAsync(string directory, string name)
    {
        var state = TestFolderStates.For(directory).Open([.. DbDataKit.Runner.RunnerNames.EngineModules, DbDataKit.Web.Trust.TrustModule.Module],
            new DbDataKit.State.StateScope(Group: "main", Service: DbDataKit.Runner.RunnerNames.ServiceId));
        var own = new DbDataKit.Secrets.Store.EncryptedFileSecretStore(DbDataKit.Secrets.Store.SecretKeys.StoreDirectory(directory),
            DbDataKit.Secrets.Store.SecretKeys.Open(directory, new DbDataKit.Secrets.Store.SecretKeyOptions()));
        var secrets = new DbDataKit.Runner.Api.RunnerGroupSecrets(state, () => own, own, () => true);
        using var held = await secrets.Provider.TryResolveAsync(new DbDataKit.Secrets.SecretRef(DbDataKit.Secrets.SecretRefKind.Secret, name));
        return held?.RevealString();
    }

    /// <summary>
    /// The server the console lists at <paramref name="url"/>'s port, once the server that started there has joined; with <paramref name="name"/>, the
    /// entry is given that name (tools and screens are named after it), as an administrator renames it.
    /// </summary>
    public static async Task<DbDataKit.Web.Trust.RegisteredInstance> JoinedAsync(Microsoft.AspNetCore.Builder.WebApplication console, Uri url, RealProcess process, string? name = null)
    {
        var registry = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<DbDataKit.Web.Trust.InstanceRegistry>(console.Services);
        var listed = await JoinByTokenTests.ListedAsync(registry, i => i.Url.Port == url.Port, process);
        return name is null ? listed : registry.Add(new DbDataKit.Web.Trust.JoinedServer(listed.InstanceId, name, listed.Kind, listed.Url, "", [], listed.Ceiling, listed.Group, "test", "test",
            listed.JoinedAt ?? DateTimeOffset.UtcNow, listed.Generation) { TrustDomain = listed.TrustDomain });
    }
}
