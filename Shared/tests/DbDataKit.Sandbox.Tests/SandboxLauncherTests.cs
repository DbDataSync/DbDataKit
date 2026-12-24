using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace DbDataKit.Sandbox.Tests;

/// <summary>
/// The sandbox launcher on Linux with the Docker engine: a caller asks it over a Unix socket to run a command, and the container it
/// starts has no network, sees only its own folder and the shared folders the request names, runs as an account that is not root with no
/// capabilities, and is held to its limits. A request that names any other option is refused before the engine is called. The tests that start
/// containers skip where no Docker engine answers on <c>/var/run/docker.sock</c> (or on <c>DBDATAKIT_TEST_CONTAINER_SOCKET</c>), and fail there with <c>DBDATAKIT_TEST_REQUIRE_DOCKER=true</c>
/// (the Linux CI job sets it). With <c>DBDATAKIT_TEST_CONTAINER_RUNTIME=runsc</c> the launcher runs every container under gVisor.
/// </summary>
public sealed class SandboxLauncherTests : IClassFixture<SandboxLauncherTests.Engine>, IDisposable
{
    private const string ShellImage = "mcr.microsoft.com/dotnet/runtime-deps:10.0-alpine";
    // Podman's service answers the same calls: DBDATAKIT_TEST_CONTAINER_SOCKET=$XDG_RUNTIME_DIR/podman/podman.sock runs the tests on it
    private static readonly string DockerSocket = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_CONTAINER_SOCKET") is { Length: > 0 } socket ? socket : DockerApi.DockerSocket;
    private static readonly string ContainerRuntime = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_CONTAINER_RUNTIME") is { Length: > 0 } runtime ? runtime : SandboxLauncherSettings.RuncRuntime;
    private static bool UnderGvisor => ContainerRuntime == SandboxLauncherSettings.GvisorRuntime;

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
        // kept listening for the whole test: the service the run must not reach
        using var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var host = HostAddress();
        var script = $"""
            echo "interfaces: $(ls /sys/class/net | tr '\n' ' ')"
            wget -T 3 -q -O /dev/null http://127.0.0.1:{port}/ 2>&1
            wget -T 3 -q -O /dev/null http://{host}:{port}/ 2>&1
            wget -T 3 -q -O /dev/null http://192.0.2.1/ 2>&1
            true
            """;

        var result = await ThroughTheSocketAsync(Request("net", ["sh", "-c", script]));

        Ended(result);
        var lines = result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        // gVisor with its network off lists no interface at all in /sys/class/net; the host's kernel lists the loopback
        Assert.Contains(lines[0], (string[])(UnderGvisor ? ["interfaces: lo ", "interfaces: "] : ["interfaces: lo "]));
        Assert.Contains("Connection refused", lines[1], StringComparison.Ordinal);
        // gVisor's network stack said "Host is unreachable" up to its 2023 releases, where the host's kernel says "Network unreachable"
        foreach (var line in lines[2..4])
            Assert.True(line.Contains("Network unreachable", StringComparison.Ordinal) || (UnderGvisor && line.Contains("Host is unreachable", StringComparison.Ordinal)), line);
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

        var (run, answer) = await engine.Launcher(root).OpenAsync(Request("files", ["sh", "-c", script], readOnly: ["packages/orders"]), OwnGid(), Cancel);
        Assert.Null(answer);
        var result = await run!.StartAsync(Cancel);
        var written = File.ReadAllText(Path.Combine(run.Folder, "out.txt"));
        await run.DisposeAsync();

        Ended(result);
        var lines = result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("work-writable", lines[0]);
        Assert.Equal("the package", lines[1]);
        // both writes fail: on runc with "Read-only file system"; gVisor checks the account's permission first and says "Permission denied"
        Assert.Equal(2, lines.Count(l => l.Contains("can't create", StringComparison.Ordinal)));
        if (!UnderGvisor) Assert.Contains("Read-only file system", result.Stdout, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(root, "shared", "packages", "orders", "x")));
        Assert.Equal("written\n", written);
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

        Ended(result);
        var lines = result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => string.Join(' ', l.Split((char[])['\t', ' '], StringSplitOptions.RemoveEmptyEntries)));
        // gVisor's /proc shows seccomp 0 (the run's system calls go to gVisor's kernel, which filters its own calls to the host's kernel), and its
        // 2023 releases no NoNewPrivs line
        var seen = lines.ToList();
        Assert.Equal(["65534", $"{OwnGid()}", "CapEff: 0000000000000000", "CapBnd: 0000000000000000"], seen.Take(4));
        if (UnderGvisor) Assert.Subset(new HashSet<string> { "NoNewPrivs: 1", "Seccomp: 0", "Seccomp: 2" }, seen.Skip(4).ToHashSet());
        else Assert.Equal(["NoNewPrivs: 1", "Seccomp: 2"], seen.Skip(4));
    }

    [Fact]
    public async Task A_run_is_held_to_its_process_memory_and_time_limits()
    {
        engine.Need();
        var launcher = engine.Launcher(root);

        if (UnderGvisor)
        {
            // under gVisor (ptrace) the container's process limit also counts gVisor's own processes, and passing it ends the whole run
            var many = await launcher.RunAsync(Request("pids", ["sh", "-c", "for i in $(seq 1 400); do sleep 5 & done; echo started"], processes: 256), Cancel);
            Assert.NotEqual(0, many.ExitCode);
            Assert.DoesNotContain("started", many.Stdout, StringComparison.Ordinal);
        }
        else
        {
            var processes = await launcher.RunAsync(Request("pids", ["sh", "-c", "for i in $(seq 1 40); do sleep 5 & done; echo started"], processes: 16), Cancel);
            Assert.Contains("can't fork", processes.Stderr, StringComparison.Ordinal);
        }

        // the shell keeps 200 MB in a variable under a 64 MB limit; the kernel ends it (137: killed)
        var memory = await launcher.RunAsync(Request("memory", ["sh", "-c", "x=$(head -c 200000000 /dev/zero | tr '\\0' a); echo survived"], memoryMb: 64), Cancel);
        Ended(memory, 137);
        Assert.DoesNotContain("survived", memory.Stdout, StringComparison.Ordinal);

        var watch = Stopwatch.StartNew();
        var time = await launcher.RunAsync(Request("time", ["sleep", "60"], timeoutSeconds: 2), Cancel);
        Assert.True(time.TimedOut);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"the run was stopped after {watch.Elapsed}");
        Assert.Empty(await engine.Docker.ListAsync($"{SandboxLauncher.RunLabel}=time", Cancel));
    }

    public static TheoryData<string, string> Refusals => new()
    {
        { """{"network":"bridge"}""", "does not take the field 'network'" },
        { """{"privileged":true}""", "does not take the field 'privileged'" },
        { """{"image":"alpine:latest"}""", "does not take the field 'image'" },
        { """{"binds":["/:/host"]}""", "does not take the field 'binds'" },
        { """{"capAdd":["SYS_ADMIN"]}""", "does not take the field 'capAdd'" },
        { """{"user":"0"}""", "does not take the field 'user'" },
        { """{"env":["DBDATAKIT_SECRET=x"]}""", "does not take the field 'env'" },
        { """{"Run":"other"}""", "does not take the field 'Run'" },
        { """{"variables":{"A":"1","A":"2"}}""", "variable 'A' is given twice" },
        { """{"variables":{"LD_PRELOAD=x":"1"}}""", "must be a plain name" },
        { """{"variables":{"1A":"1"}}""", "must be a plain name" },
        { """{"variables":{"A":"a\u0000b"}}""", "NUL character" },
        { """{"variables":{"A":1}}""", "wrong type at $.variables" },
        { """{"variables":["A=1"]}""", "wrong type" },
        { """{"command":[]}""", "must name a program" },
        { """{"memoryMb":8}""", "'memoryMb'" },
        { """{"cpus":0}""", "'cpus'" },
        { """{"securityOpt":["seccomp=unconfined"]}""", "does not take the field 'securityOpt'" },
        { """{"runtime":"shell","runtime":"other"}""", "is given twice" },
        { """{"runtime":"python"}""", "runtime 'python' is not one of" },
        { """{"run":"../other"}""", "'run'" },
        { """{"readOnly":["/etc"]}""", "plain path relative" },
        { """{"readOnly":["../secret.txt"]}""", "must not hold '.', '..'" },
        { """{"readOnly":["packages/../../runs"]}""", "must not hold '.', '..'" },
        { """{"readOnly":["packages/orders:/etc"]}""", "plain path relative" },
        { """{"readOnly":["packages/escape"]}""", "goes through a link" },
        { """{"readOnly":["packages/missing"]}""", "does not exist" },
        { """{"memoryMb":65536}""", "'memoryMb'" },
        { """{"cpus":64}""", "'cpus'" },
        { """{"processes":100000}""", "'processes'" },
        { """{"timeoutSeconds":86400}""", "'timeoutSeconds'" },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task A_request_for_any_other_option_is_refused_before_the_engine_is_called(string change, string refusal)
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the launcher is for Linux");
        Directory.CreateSymbolicLink(Path.Combine(root, "shared", "packages", "escape"), "/etc");
        // an engine that is not there: a request that reached it would fail with a connection error, not a refusal
        using var nowhere = new DockerApi(Path.Combine(root, "no-engine.sock"));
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
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root, "runs")));
    }

    [Fact]
    public async Task Starting_a_container_through_the_launcher_and_cleaning_a_warm_one_take_this_long()
    {
        engine.Need();
        var launcher = engine.Launcher(root);
        const int runs = 10;
        var cold = Stopwatch.StartNew();
        for (var i = 0; i < runs; i++)
            Ended(await launcher.RunAsync(Request($"cold-{i}", ["true"]), Cancel));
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

    [Fact]
    public async Task A_caller_in_a_container_gets_the_same_results_through_the_mounted_socket_and_folders()
    {
        engine.Need();
        const string callerImage = "mcr.microsoft.com/dotnet/runtime:10.0";
        if (!await engine.Docker.ImageExistsAsync(callerImage, Cancel)) await engine.Docker.PullAsync(callerImage, Cancel);
        var socket = Path.Combine(root, "launcher.sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(socket));
        listener.Listen();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var serving = engine.Launcher(root).ServeAsync(listener, stop.Token);
        // the same request a caller on the host sends: a run's name and folders relative to the launcher's shared folder, never a host path
        File.WriteAllText(Path.Combine(root, "request.json"),
            Request("from-container", ["sh", "-c", "cat /input/packages/orders/job.txt in.txt > out.txt; id -u"], readOnly: ["packages/orders"]));
        // the caller runs as this test's account, as the Runner's container runs as the Runner's, with the launcher's folder mounted at /sandbox
        var id = await engine.Docker.CreateAsync(new System.Text.Json.Nodes.JsonObject
        {
            ["Image"] = callerImage,
            ["Cmd"] = new System.Text.Json.Nodes.JsonArray("sh", "-c",
                "dotnet /caller/DbDataKit.Sandbox.TestCaller.dll /sandbox/launcher.sock /sandbox < /sandbox/request.json"),
            ["User"] = $"{OwnUid()}:{OwnGid()}",
            ["Env"] = new System.Text.Json.Nodes.JsonArray("HOME=/tmp", "DOTNET_CLI_TELEMETRY_OPTOUT=1"),
            ["HostConfig"] = new System.Text.Json.Nodes.JsonObject
            {
                ["NetworkMode"] = "none",
                ["Binds"] = new System.Text.Json.Nodes.JsonArray($"{root}:/sandbox:rw", $"{AppContext.BaseDirectory}:/caller:ro"),
            },
        }, Cancel);
        try
        {
            await engine.Docker.StartAsync(id, Cancel);
            Assert.Equal(0, await engine.Docker.WaitAsync(id, Cancel));
            var (stdout, stderr, _) = await engine.Docker.LogsAsync(id, 1 << 20, Cancel);
            var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.True(lines.Length == 3, $"the caller printed: {stdout}{stderr}");
            var result = JsonSerializer.Deserialize<SandboxResult>(lines[0], new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            Assert.Null(result.Refused);
            Assert.Null(result.Unavailable);
            Assert.Null(result.Failure);
            Ended(result);
            Assert.Equal("65534\n", result.Stdout);
            // the caller wrote the input and read the output in the run's folder under the mounted runs folder, and closing the run deleted it
            Assert.Equal("the package and the input", lines[1]);
            Assert.Equal("deleted", lines[2]);
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root, "runs")));
        }
        finally
        {
            await engine.Docker.RemoveAsync(id, CancellationToken.None);
            await stop.CancelAsync();
            await serving;
        }
    }

    [Fact]
    public async Task A_run_sees_only_the_variables_its_request_names()
    {
        engine.Need();
        var launcher = engine.Launcher(root);

        var without = await launcher.RunAsync(Request("env-none", ["env"]), Cancel);
        var with = await launcher.RunAsync(Request("env-some", ["env"], variables: new() { ["ORDER"] = "42", ["GREETING"] = "a b=c" }), Cancel);

        Ended(without);
        Ended(with);
        static HashSet<string> Lines(string output) =>
            [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith("HOSTNAME=", StringComparison.Ordinal))];
        // what a run sees without variables is the image's own environment and the container's HOME and HOSTNAME, nothing of this process
        Assert.DoesNotContain(Lines(without.Stdout), l => l.StartsWith("DBDATAKIT_", StringComparison.Ordinal));
        Assert.DoesNotContain(Lines(without.Stdout), l => Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } home && l == "HOME=" + home && home != "/");
        Assert.Equal(["GREETING=a b=c", "ORDER=42"], Lines(with.Stdout).Except(Lines(without.Stdout)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_run_runs_on_the_container_runtime_the_launcher_is_set_to()
    {
        engine.Need();
        var result = await engine.Launcher(root).RunAsync(Request("kernel", ["uname", "-r"]), Cancel);

        Ended(result);
        // gVisor reports a kernel of its own, whatever the host runs: 4.4.0 up to its 2023 releases, 4.19.0-gvisor in later ones
        if (UnderGvisor) Assert.Contains(result.Stdout.Trim(), (string[])["4.4.0", "4.19.0-gvisor"]);
        else Assert.Equal(File.ReadAllText("/proc/sys/kernel/osrelease").Trim(), result.Stdout.Trim());
    }

    [Fact]
    public async Task Output_past_the_launchers_limit_is_cut_and_the_result_says_so()
    {
        engine.Need();
        var settings = Settings(root) with { MaxOutputBytes = 1000 };
        var launcher = new SandboxLauncher(settings, engine.Docker);

        var result = await launcher.RunAsync(Request("long", ["sh", "-c", "head -c 5000 /dev/zero | tr '\\0' a; echo; echo err >&2"]), Cancel);

        Ended(result);
        Assert.True(result.OutputTruncated);
        Assert.Equal(new string('a', 1000), result.Stdout);
        Assert.Equal("err\n", result.Stderr);
    }

    [Fact]
    public async Task A_run_is_a_handle_its_folder_is_the_launchers_and_closing_it_deletes_the_folder()
    {
        engine.Need();
        var launcher = engine.Launcher(root);

        var (first, _) = await launcher.OpenAsync(Request("same-name", ["sh", "-c", "cat in.txt > out.txt"]), OwnGid(), Cancel);
        var (second, _) = await launcher.OpenAsync(Request("same-name", ["true"]), OwnGid(), Cancel);

        // the caller's name is a label; each run has a folder of its own, named by the launcher, of the caller's group and no one else's
        Assert.NotEqual(first!.Id, second!.Id);
        Assert.Equal(Path.Combine(root, "runs", first.Id), first.Folder);
        if (!OperatingSystem.IsWindows()) Assert.Equal((UnixFileMode)0x5F8, File.GetUnixFileMode(first.Folder));
        File.WriteAllText(Path.Combine(first.Folder, "in.txt"), "the input");
        Ended(await first.StartAsync(Cancel));
        Assert.Equal("the input", File.ReadAllText(Path.Combine(first.Folder, "out.txt")));
        Assert.Contains("starts once", (await first.StartAsync(Cancel)).Refused, StringComparison.Ordinal);

        await first.DisposeAsync();
        await second.DisposeAsync();

        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root, "runs")));
    }

    [Fact]
    public async Task A_caller_that_goes_away_during_its_run_leaves_no_container_and_no_folder()
    {
        engine.Need();
        var socket = Path.Combine(root, "launcher.sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(socket));
        listener.Listen();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var serving = engine.Launcher(root).ServeAsync(listener, stop.Token);
        try
        {
            var run = await new SandboxClient(socket, root).CreateRunAsync(Parse(Request("abandoned", ["sleep", "60"])), Cancel);
            var starting = run.StartAsync(Cancel);
            await WaitUntil(async () => (await engine.Docker.ListAsync($"{SandboxLauncher.RunLabel}={run.Id}", Cancel)).Count == 1);

            // the caller's connection closes as it would when its process dies
            await run.DisposeAsync();

            await WaitUntil(async () => (await engine.Docker.ListAsync($"{SandboxLauncher.RunLabel}={run.Id}", Cancel)).Count == 0 && !Directory.Exists(run.Folder));
            await Assert.ThrowsAnyAsync<Exception>(() => starting);
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
        }
    }

    [Fact]
    public async Task At_its_start_the_launcher_removes_what_a_crash_left_and_checks_its_runtime_with_a_probe_run()
    {
        engine.Need();
        var leftover = Path.Combine(root, "runs", "0123456789abcdef01234567");
        Directory.CreateDirectory(leftover);
        File.WriteAllText(Path.Combine(leftover, "out.txt"), "an earlier run's");
        // a container this launcher's folders left, and one of another launcher on the same platform, whose run is going on
        var own = await Container($"{root.TrimEnd('/')}/runs");
        var others = await Container($"{root.TrimEnd('/')}-another/runs");
        try
        {
            await engine.Launcher(root).PrepareAsync(Cancel);

            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root, "runs")));
            var left = await engine.Docker.ListAsync(SandboxLauncher.RunLabel, Cancel);
            Assert.DoesNotContain(own, left);
            Assert.Contains(others, left);
        }
        finally
        {
            await engine.Docker.RemoveAsync(others, CancellationToken.None);
        }

        Task<string> Container(string runsFolder) => engine.Docker.CreateAsync(new System.Text.Json.Nodes.JsonObject
        {
            ["Image"] = ShellImage,
            ["Cmd"] = new System.Text.Json.Nodes.JsonArray("true"),
            ["Labels"] = new System.Text.Json.Nodes.JsonObject { [SandboxLauncher.RunLabel] = "0123456789abcdef01234567", [SandboxLauncher.LauncherLabel] = runsFolder },
        }, Cancel);
        var broken = new SandboxLauncher(Settings(root) with { ContainerRuntime = "no-such-runtime" }, engine.Docker);
        var e = await Assert.ThrowsAsync<SandboxLauncherStartException>(() => broken.PrepareAsync(Cancel));
        Assert.Contains("probe run on the container runtime 'no-such-runtime'", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_caller_asks_for_the_ceilings_of_a_request_and_gets_them_without_a_run()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the launcher is for Linux");
        await using var served = await ServeAsync();

        var limits = await new SandboxClient(served.Socket, root).LimitsAsync(Cancel);

        // the defaults of the settings file; under gVisor, what a request may ask for leaves out the allowance for gVisor's own processes
        Assert.Equal(new SandboxLimits(2048, 2, UnderGvisor ? 256 : 512, 3600, Environment.MachineName), limits);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root, "runs")));
        await Assert.ThrowsAsync<SandboxUnavailableException>(() => new SandboxClient(Path.Combine(root, "none.sock"), root).LimitsAsync(Cancel));
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    public async Task A_caller_shares_a_folder_runs_read_it_and_the_caller_can_no_longer_change_it()
    {
        engine.Need();
        await using var served = await ServeAsync();
        var client = new SandboxClient(served.Socket, root);

        await using (var share = await client.CreateShareAsync("packages/orders/2.0", Cancel))
        {
            Directory.CreateDirectory(Path.Combine(share.Folder, "bin"));
            File.WriteAllText(Path.Combine(share.Folder, "job.txt"), "version 2");
            File.WriteAllText(Path.Combine(share.Folder, "bin", "job.sh"), "echo from the job");
            File.SetUnixFileMode(Path.Combine(share.Folder, "bin", "job.sh"), (UnixFileMode)0x1ED);
            await share.SealAsync(Cancel);
        }

        var shared = Path.Combine(root, "shared", "packages", "orders", "2.0");
        Assert.Equal((UnixFileMode)0x1ED, File.GetUnixFileMode(shared));
        Assert.Equal((UnixFileMode)0x1A4, File.GetUnixFileMode(Path.Combine(shared, "job.txt")));
        Assert.Equal((UnixFileMode)0x1ED, File.GetUnixFileMode(Path.Combine(shared, "bin", "job.sh")));
        await WaitUntil(() => Task.FromResult(!Directory.EnumerateFileSystemEntries(Path.Combine(root, "runs")).Any()));
        var result = await client.RunAsync(Parse(Request("reads-shared", ["sh", "-c", "cat job.txt; echo; sh bin/job.sh"], readOnly: ["packages/orders/2.0"]))
            with { Command = ["sh", "-c", "cd /input/packages/orders/2.0 && cat job.txt && echo && sh bin/job.sh"] }, Cancel);
        Ended(result);
        Assert.Equal("version 2\nfrom the job\n", result.Stdout);

        var again = await Assert.ThrowsAsync<SandboxRefusedException>(() => client.CreateShareAsync("packages/orders/2.0", Cancel));
        Assert.Contains("is shared already", again.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_share_that_holds_a_link_is_refused_and_nothing_is_shared()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the launcher is for Linux");
        await using var served = await ServeAsync();
        var client = new SandboxClient(served.Socket, root);

        await using (var share = await client.CreateShareAsync("packages/linked/1.0", Cancel))
        {
            File.CreateSymbolicLink(Path.Combine(share.Folder, "secret"), Path.Combine(root, "secret.txt"));
            var refused = await Assert.ThrowsAsync<SandboxRefusedException>(() => share.SealAsync(Cancel));
            Assert.Contains("holds secret, which is a link or not a file or a folder", refused.Message, StringComparison.Ordinal);
        }

        Assert.False(Directory.Exists(Path.Combine(root, "shared", "packages", "linked")));
        await WaitUntil(() => Task.FromResult(!Directory.EnumerateFileSystemEntries(Path.Combine(root, "runs")).Any()));
        foreach (var path in new[] { "../escape", "packages/.hidden", "/etc" })
            await Assert.ThrowsAsync<SandboxRefusedException>(() => client.CreateShareAsync(path, Cancel));
    }

    [Fact]
    public async Task A_caller_whose_account_the_launcher_does_not_serve_is_refused()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the launcher is for Linux");
        var settings = Settings(root) with { ServedAccounts = new HashSet<long> { 4242 } };

        var result = await ThroughTheSocketAsync(Parse(Request("other", ["true"])), settings);

        Assert.Equal($"The launcher does not serve the account {OwnUid()}; it serves 4242.", result.Refused);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root, "runs")));
    }

    [Fact]
    public async Task Where_no_container_platform_answers_the_run_says_so_and_the_setting_decides()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the launcher is for Linux");
        using var nowhere = new DockerApi(Path.Combine(root, "no-engine.sock"));
        File.WriteAllText(nowhere.SocketPath, "");

        var result = await new SandboxLauncher(Settings(root), nowhere).RunAsync(Request("lonely", ["true"]), Cancel);

        Assert.Null(result.Refused);
        Assert.StartsWith($"No container platform answers on {nowhere.SocketPath}", result.Unavailable, StringComparison.Ordinal);
        Assert.False(await nowhere.PingAsync(Cancel));
        var (label, refusal) = SandboxMissingSetting.Decide(result, SandboxMissing.Refuse, "Runner");
        Assert.Null(label);
        Assert.StartsWith("This Runner has no container platform for its sandbox (neither Docker nor Podman answers). To run author code without a sandbox, set `sandbox.missing: allow`.", refusal, StringComparison.Ordinal);
        Assert.Equal((SandboxRunLabel.UnsandboxedAllowed, null), SandboxMissingSetting.Decide(result, SandboxMissing.Allow, "Runner"));
    }

    [Fact]
    public async Task Where_no_launcher_answers_the_client_says_so_as_for_a_missing_platform()
    {
        var client = new SandboxClient(Path.Combine(root, "no-launcher.sock"), root);

        var result = await client.RunAsync(Parse(Request("x", ["true"])), Cancel);
        await Assert.ThrowsAsync<SandboxUnavailableException>(() => client.CreateRunAsync(Parse(Request("x", ["true"])), Cancel));

        Assert.Contains("No sandbox launcher answers on", result.Unavailable, StringComparison.Ordinal);
        Assert.Equal((SandboxRunLabel.Sandboxed, null), SandboxMissingSetting.Decide(new SandboxResult(0, "", "", false), SandboxMissing.Refuse, "Workspace"));
    }

    // the run ended with the code, and the message of a failure says why it did not
    private static void Ended(SandboxResult result, int exitCode = 0) =>
        Assert.True(result.ExitCode == exitCode && result.Refused is null && result.Failure is null && result.Unavailable is null,
            $"expected exit {exitCode}, got {result.ExitCode}; refused: {result.Refused}; failure: {result.Failure}; unavailable: {result.Unavailable}; " +
            $"output: {result.Stdout}{result.Stderr}");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private Task<SandboxResult> ThroughTheSocketAsync(string request) => ThroughTheSocketAsync(Parse(request), Settings(root));

    private sealed record Served(string Socket, CancellationTokenSource Stop, Task Serving, Socket Listener) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Stop.CancelAsync();
            await Serving;
            Listener.Dispose();
            Stop.Dispose();
        }
    }

    // the launcher on a socket in the test's folder, until the returned value is disposed
    private Task<Served> ServeAsync()
    {
        var path = Path.Combine(root, "launcher.sock");
        File.Delete(path);
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen();
        var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        return Task.FromResult(new Served(path, stop, engine.Launcher(root).ServeAsync(listener, stop.Token), listener));
    }

    private static SandboxRequest Parse(string request) => JsonSerializer.Deserialize<SandboxRequest>(request, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private static async Task WaitUntil(Func<Task<bool>> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < until, "the condition did not hold within 30 seconds");
            await Task.Delay(100, Cancel);
        }
    }

    // the launcher serves a socket in the test's folder, and the service's client calls it
    private async Task<SandboxResult> ThroughTheSocketAsync(SandboxRequest request, SandboxLauncherSettings settings)
    {
        var path = Path.Combine(root, "launcher.sock");
        File.Delete(path);
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var serving = new SandboxLauncher(settings, engine.Docker).ServeAsync(listener, stop.Token);
        try
        {
            return await new SandboxClient(path, root).RunAsync(request, Cancel);
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
        }
    }

    private static string Request(string run, string[] command, string[]? readOnly = null, int memoryMb = 256, int? processes = null, int timeoutSeconds = 30,
        Dictionary<string, string>? variables = null) =>
        new SandboxRequest(run, "shell", command, readOnly, variables, memoryMb, 1.0, processes ?? DefaultProcesses, timeoutSeconds).ToJson();

    // the same under gVisor: the launcher adds an allowance for gVisor's own processes
    private static int DefaultProcesses => 64;

    private static SandboxLauncherSettings Settings(string root) =>
        new(root, new Dictionary<string, string> { ["shell"] = ShellImage, ["dotnet"] = "mcr.microsoft.com/dotnet/runtime:10.0" })
        {
            ServedAccounts = new HashSet<long> { OwnUid() },
            ContainerRuntime = ContainerRuntime,
        };

    private static int OwnGid() => SandboxFolders.OwnGid();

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

        internal DockerApi Docker { get; } = new(DockerSocket);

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
            if (!OperatingSystem.IsLinux()) { missing = "the launcher is for Linux"; return; }
            if (!File.Exists(DockerSocket)) { missing = $"no Docker engine socket at {DockerSocket}"; return; }
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                if (!await Docker.ImageExistsAsync(ShellImage, timeout.Token)) await Docker.PullAsync(ShellImage, timeout.Token);
            }
            catch (Exception e) when (e is HttpRequestException or SocketException or InvalidOperationException or OperationCanceledException or ContainerPlatformUnavailableException)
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
