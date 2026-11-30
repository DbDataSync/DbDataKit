using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using DbDataKit.Sandbox.Tests.Launcher;

namespace DbDataKit.Sandbox.Tests;

/// <summary>
/// The sandbox launcher prototype on Linux with the Docker engine: a caller asks it over a Unix socket to run a command, and the container it
/// starts has no network, sees only its own folder and the shared folders the request names, runs as an account that is not root with no
/// capabilities, and is held to its limits. A request that names any other option is refused before the engine is called. The tests that start
/// containers skip where no Docker engine answers on <c>/var/run/docker.sock</c> (or on <c>DBDATAKIT_TEST_CONTAINER_SOCKET</c>), and fail there with <c>DBDATAKIT_TEST_REQUIRE_DOCKER=true</c>
/// (the Linux CI job sets it).
/// </summary>
public sealed class SandboxLauncherTests : IClassFixture<SandboxLauncherTests.Engine>, IDisposable
{
    private const string ShellImage = "mcr.microsoft.com/dotnet/runtime-deps:10.0-alpine";
    // Podman's service answers the same calls: DBDATAKIT_TEST_CONTAINER_SOCKET=$XDG_RUNTIME_DIR/podman/podman.sock runs the tests on it
    private static readonly string DockerSocket = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_CONTAINER_SOCKET") is { Length: > 0 } socket ? socket : "/var/run/docker.sock";

    private readonly Engine engine;
    private readonly string root = Directory.CreateTempSubdirectory("launcher-").FullName;

    public SandboxLauncherTests(Engine engine)
    {
        this.engine = engine;
        Directory.CreateDirectory(Path.Combine(root, "runs"));
        Directory.CreateDirectory(Path.Combine(root, "shared", "packages", "orders"));
        File.WriteAllText(Path.Combine(root, "shared", "packages", "orders", "job.txt"), "the package");
        File.WriteAllText(Path.Combine(root, "secret.txt"), "not for the sandbox");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a file the container wrote as its own account can be left behind on a machine where the test is not root; the temp folder keeps it
            TestContext.Current.TestOutputHelper?.WriteLine($"could not delete {root}: {e.Message}");
        }
    }

    [Fact]
    public async Task A_run_has_no_network_and_its_connection_attempts_fail()
    {
        engine.Need();
        using var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var host = HostAddress();
        var script = $"""
            ls /sys/class/net
            wget -T 3 -q -O /dev/null http://127.0.0.1:{port}/ 2>&1
            wget -T 3 -q -O /dev/null http://{host}:{port}/ 2>&1
            wget -T 3 -q -O /dev/null http://192.0.2.1/ 2>&1
            true
            """;

        var result = await ThroughTheSocketAsync(Request("net", ["sh", "-c", script]));

        Assert.Null(result.Refused);
        Assert.Null(result.Failure);
        var lines = result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("lo", lines[0]);
        Assert.Contains("Connection refused", lines[1], StringComparison.Ordinal);
        Assert.Contains("Network unreachable", lines[2], StringComparison.Ordinal);
        Assert.Contains("Network unreachable", lines[3], StringComparison.Ordinal);
        Assert.False(listener.Pending(), "the listener saw a connection from inside the container");
    }

    [Fact]
    public async Task A_run_sees_only_its_own_folder_and_the_shared_folders_it_names()
    {
        engine.Need();
        const string script = """
            echo written > /work/out.txt && echo work-writable
            cat /input/packages/orders/job.txt; echo
            { echo x > /etc/x; } 2>&1
            { echo x > /input/packages/orders/x; } 2>&1
            awk '{print $5}' /proc/self/mountinfo
            """;

        var result = await engine.Launcher(root).RunAsync(Request("files", ["sh", "-c", script], readOnly: ["packages/orders"]), Cancel);

        Assert.Equal(0, result.ExitCode);
        var lines = result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("work-writable", lines[0]);
        Assert.Equal("the package", lines[1]);
        Assert.Contains("Read-only file system", result.Stdout, StringComparison.Ordinal);
        Assert.Equal("written\n", File.ReadAllText(Path.Combine(root, "runs", "files", "out.txt")));
        // every mount point but the engine's own: the image's root, /proc, /dev, /sys, /tmp, the files under /etc it writes and its init; Podman
        // adds empty in-memory folders at /run and /var/tmp to a read-only root, and its own init and marker file under /run
        string[] engineMounts = ["/", "/tmp", "/etc/hostname", "/etc/hosts", "/etc/resolv.conf", "/sbin/docker-init",
            "/run", "/var/tmp", "/run/podman-init", "/run/.containerenv"];
        var binds = lines.Skip(4).Where(m => m.StartsWith('/') && !engineMounts.Contains(m)
            && !m.StartsWith("/proc", StringComparison.Ordinal) && !m.StartsWith("/dev", StringComparison.Ordinal) && !m.StartsWith("/sys", StringComparison.Ordinal));
        Assert.Equal(["/input/packages/orders", "/work"], binds.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_run_is_an_account_that_is_not_root_with_no_capabilities_and_the_default_seccomp_profile()
    {
        engine.Need();
        var result = await engine.Launcher(root).RunAsync(
            Request("account", ["sh", "-c", "id -u; id -g; grep -E '^(CapEff|CapBnd|NoNewPrivs|Seccomp):' /proc/self/status"]), Cancel);

        Assert.Equal(0, result.ExitCode);
        var lines = result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => string.Join(' ', l.Split((char[])['\t', ' '], StringSplitOptions.RemoveEmptyEntries)));
        Assert.Equal(["65534", "65534", "CapEff: 0000000000000000", "CapBnd: 0000000000000000", "NoNewPrivs: 1", "Seccomp: 2"], lines);
    }

    [Fact]
    public async Task A_run_is_held_to_its_process_memory_and_time_limits()
    {
        engine.Need();
        var launcher = engine.Launcher(root);

        var processes = await launcher.RunAsync(Request("pids", ["sh", "-c", "for i in $(seq 1 40); do sleep 5 & done; echo started"], processes: 16), Cancel);
        Assert.Contains("can't fork", processes.Stderr, StringComparison.Ordinal);

        // the shell keeps 200 MB in a variable under a 64 MB limit; the kernel ends it (137: killed)
        var memory = await launcher.RunAsync(Request("memory", ["sh", "-c", "x=$(head -c 200000000 /dev/zero | tr '\\0' a); echo survived"], memoryMb: 64), Cancel);
        Assert.Equal(137, memory.ExitCode);
        Assert.DoesNotContain("survived", memory.Stdout, StringComparison.Ordinal);

        var watch = Stopwatch.StartNew();
        var time = await launcher.RunAsync(Request("time", ["sleep", "60"], timeoutSeconds: 2), Cancel);
        Assert.True(time.TimedOut);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"the run was stopped after {watch.Elapsed}");
        Assert.Empty(await engine.Docker.ListAsync($"{SandboxLauncher.RunLabel}=time", Cancel));
    }

    public static TheoryData<string, string> Refusals => new()
    {
        { """{"network":"bridge"}""", "does not take the option 'network'" },
        { """{"privileged":true}""", "does not take the option 'privileged'" },
        { """{"image":"alpine:latest"}""", "does not take the option 'image'" },
        { """{"binds":["/:/host"]}""", "does not take the option 'binds'" },
        { """{"capAdd":["SYS_ADMIN"]}""", "does not take the option 'capAdd'" },
        { """{"user":"0"}""", "does not take the option 'user'" },
        { """{"env":["DBDATAKIT_SECRET=x"]}""", "does not take the option 'env'" },
        { """{"securityOpt":["seccomp=unconfined"]}""", "does not take the option 'securityOpt'" },
        { """{"runtime":"shell","runtime":"other"}""", "given twice" },
        { """{"runtime":"python"}""", "runtime 'python' is not one of" },
        { """{"run":"../other"}""", "run's name" },
        { """{"readOnly":["/etc"]}""", "plain path relative" },
        { """{"readOnly":["../secret.txt"]}""", "must not hold '.', '..'" },
        { """{"readOnly":["packages/../../runs"]}""", "must not hold '.', '..'" },
        { """{"readOnly":["packages/orders:/etc"]}""", "plain path relative" },
        { """{"readOnly":["packages/escape"]}""", "goes through a link" },
        { """{"readOnly":["packages/missing"]}""", "does not exist" },
        { """{"memoryMb":65536}""", "memory limit" },
        { """{"cpus":64}""", "CPU limit" },
        { """{"processes":100000}""", "process limit" },
        { """{"timeoutSeconds":86400}""", "time limit" },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task A_request_for_any_other_option_is_refused_before_the_engine_is_called(string change, string refusal)
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the launcher prototype is for Linux");
        Directory.CreateSymbolicLink(Path.Combine(root, "shared", "packages", "escape"), "/etc");
        // an engine that is not there: a request that reached it would fail with a connection error, not a refusal
        using var nowhere = new DockerEngine(Path.Combine(root, "no-engine.sock"));
        var launcher = new SandboxLauncher(Settings(root), nowhere);
        var request = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Request("refused", ["true"]))!;
        using var changes = JsonDocument.Parse(change);
        var json = new StringBuilder("{");
        foreach (var (name, value) in request.Where(r => !changes.RootElement.TryGetProperty(r.Key, out _)))
            json.Append(JsonSerializer.Serialize(name)).Append(':').Append(value.GetRawText()).Append(',');
        json.Append(change[1..]);

        var result = await launcher.RunAsync(json.ToString(), Cancel);

        Assert.NotNull(result.Refused);
        Assert.Contains(refusal, result.Refused, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(root, "runs", "refused")));
    }

    [Fact]
    public async Task Starting_a_container_through_the_launcher_and_cleaning_a_warm_one_take_this_long()
    {
        engine.Need();
        var launcher = engine.Launcher(root);
        const int runs = 10;
        var cold = Stopwatch.StartNew();
        for (var i = 0; i < runs; i++)
            Assert.Equal(0, (await launcher.RunAsync(Request($"cold-{i}", ["true"]), Cancel)).ExitCode);
        cold.Stop();

        // a warm container: started once with the same options, then each run is an exec into it and a cleaning between runs
        var warmRoot = Path.Combine(root, "runs", "warm");
        Directory.CreateDirectory(warmRoot);
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(warmRoot, (UnixFileMode)0x1FF);
        var id = await engine.Docker.CreateAsync(new System.Text.Json.Nodes.JsonObject
        {
            ["Image"] = ShellImage,
            ["Cmd"] = new System.Text.Json.Nodes.JsonArray("sleep", "3600"),
            ["User"] = "65534:65534",
            ["Labels"] = new System.Text.Json.Nodes.JsonObject { [SandboxLauncher.RunLabel] = "warm" },
            ["HostConfig"] = new System.Text.Json.Nodes.JsonObject
            {
                ["NetworkMode"] = "none", ["ReadonlyRootfs"] = true, ["CapDrop"] = new System.Text.Json.Nodes.JsonArray("ALL"), ["Init"] = true,
                ["Binds"] = new System.Text.Json.Nodes.JsonArray($"{warmRoot}:/work:rw"),
            },
        }, Cancel);
        try
        {
            await engine.Docker.StartAsync(id, Cancel);
            var exec = Stopwatch.StartNew();
            for (var i = 0; i < runs; i++)
                Assert.Equal(0, (await engine.Docker.ExecAsync(id, ["true"], Cancel)).ExitCode);
            exec.Stop();
            await engine.Docker.ExecAsync(id, ["sh", "-c", "for i in $(seq 1 2000); do echo x > /work/f$i; done; sleep 600 &"], Cancel);
            var clean = Stopwatch.StartNew();
            // every process but the init, the container's own command (the oldest child of the init) and the cleaning shell, then the folders
            const string cleaning = """
                main=$(ps -o pid=,ppid= | awk '$2 == 1 {print $1}' | sort -n | head -n 1)
                for p in $(ps -o pid=); do case $p in 1|$main|$$) ;; *) kill -9 $p 2>/dev/null ;; esac; done
                rm -rf /work/* /work/.[!.]* /tmp/*
                true
                """;
            await engine.Docker.ExecAsync(id, ["sh", "-c", cleaning], Cancel);
            clean.Stop();
            var left = await engine.Docker.ExecAsync(id, ["sh", "-c", "ls -A /work | wc -l; ps -o args= | grep -c '^sleep 600$'"], Cancel);
            Assert.Equal(["0", "0"], left.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            // reported, not asserted: the figures depend on the machine
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"mean of {runs}: a fresh container through the launcher (create, start, wait, logs, remove) {cold.Elapsed.TotalMilliseconds / runs:F0} ms; " +
                $"an exec into a warm one {exec.Elapsed.TotalMilliseconds / runs:F0} ms; cleaning 2,000 files and a process {clean.Elapsed.TotalMilliseconds:F0} ms; " +
                $"nothing of the earlier run left");
        }
        finally
        {
            await engine.Docker.RemoveAsync(id, CancellationToken.None);
        }
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<LaunchResult> ThroughTheSocketAsync(string request)
    {
        var path = Path.Combine(root, "launcher.sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var serving = engine.Launcher(root).ServeAsync(listener, stop.Token);
        try
        {
            using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await client.ConnectAsync(new UnixDomainSocketEndPoint(path), Cancel);
            await client.SendAsync(Encoding.UTF8.GetBytes(request), Cancel);
            await using var stream = new NetworkStream(client);
            client.Shutdown(SocketShutdown.Send);
            return (await JsonSerializer.DeserializeAsync<LaunchResult>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web), Cancel))!;
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
        }
    }

    private static string Request(string run, string[] command, string[]? readOnly = null, int memoryMb = 256, int processes = 64, int timeoutSeconds = 30) =>
        JsonSerializer.Serialize(new { run, runtime = "shell", command, readOnly, memoryMb, cpus = 1.0, processes, timeoutSeconds });

    private static LauncherSettings Settings(string root) =>
        new(root, new Dictionary<string, string> { ["shell"] = ShellImage, ["dotnet"] = "mcr.microsoft.com/dotnet/runtime:10.0" }) { CallerUid = OwnUid() };

    private static long OwnUid()
    {
        if (!OperatingSystem.IsLinux()) return -1;
        var line = File.ReadLines("/proc/self/status").First(l => l.StartsWith("Uid:", StringComparison.Ordinal));
        return long.Parse(line.Split('\t', StringSplitOptions.RemoveEmptyEntries)[1], System.Globalization.CultureInfo.InvariantCulture);
    }

    // an address of this machine that is not the loopback, which a process with a network would reach
    private static string HostAddress() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .First(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
            .ToString();

    /// <summary>The Docker engine on this machine, with the shell image pulled once for the class; or why there is none.</summary>
    public sealed class Engine : IAsyncLifetime
    {
        private string? missing;

        internal DockerEngine Docker { get; } = new(DockerSocket);

        internal SandboxLauncher Launcher(string root) => new(Settings(root), Docker);

        public void Need()
        {
            if (missing is null) return;
            Assert.False(string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_REQUIRE_DOCKER"), "true", StringComparison.OrdinalIgnoreCase),
                "Docker is required but " + missing);
            Assert.Skip(missing);
        }

        public async ValueTask InitializeAsync()
        {
            if (!OperatingSystem.IsLinux()) { missing = "the launcher prototype is for Linux"; return; }
            if (!File.Exists(DockerSocket)) { missing = $"no Docker engine socket at {DockerSocket}"; return; }
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                if (!await Docker.ImageExistsAsync(ShellImage, timeout.Token)) await Docker.PullAsync(ShellImage, timeout.Token);
            }
            catch (Exception e) when (e is HttpRequestException or SocketException or InvalidOperationException or OperationCanceledException)
            {
                missing = $"the Docker engine at {DockerSocket} did not answer or could not pull {ShellImage}: {e}";
            }
        }

        public ValueTask DisposeAsync()
        {
            Docker.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
