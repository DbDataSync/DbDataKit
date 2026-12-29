using System.Formats.Tar;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Host;
using DbDataKit.Hosting.Startup;
using DbDataKit.Sandbox;
using Microsoft.Extensions.Logging;

namespace DbDataHost.Tests;

/// <summary>
/// The endpoint and the key of each service container, on Docker: the host starts a Runner and a Gateway from a stand-in image whose process
/// (<c>host-test-service</c>) opens a secret store in its volume as every service does, starts the relay of each container's endpoint from the
/// relay folder this build put beside the tests, and answers each container's calls as that container's service. The image is the .NET runtime with
/// the stand-in copied in, made by the test. The tests skip where no Docker engine answers on <c>/var/run/docker.sock</c>, and fail there with
/// <c>DBDATAKIT_TEST_REQUIRE_DOCKER=true</c>.
/// </summary>
public sealed class HostEndpointDockerTests : IClassFixture<HostEndpointDockerTests.Engine>, IAsyncLifetime
{
    private const string Stand = "dotnet /opt/service/host-test-service.dll";
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly Engine engine;
    private readonly string root = Directory.CreateTempSubdirectory("host-endpoint-").FullName;
    private readonly string prefix = "dbdatakit-test-" + Guid.NewGuid().ToString("N")[..8];
    private readonly LogLines log = new();

    public HostEndpointDockerTests(Engine engine) => this.engine = engine;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (engine.Docker is { } docker)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            // a run's container the host is still removing answers 409; the volumes below wait for it
            foreach (var id in await docker.ListAsync($"{ServiceContainerSpec.HostLabel}={prefix}", timeout.Token))
                try { await docker.RemoveAsync(id, timeout.Token); } catch (InvalidOperationException e) when (e.Message.Contains("(409)", StringComparison.Ordinal)) { }
            await Until(async () => (await docker.ListAsync($"{ServiceContainerSpec.HostLabel}={prefix}", timeout.Token)).Count == 0, "the test's containers to go");
            // the networks of every set of services the tests start: the Gateway with the Runner, the Runner alone, the Runner with the Workspace
            var sets = new SuiteService[][] { [SuiteServices.Gateway, SuiteServices.Runner], [SuiteServices.Runner], [SuiteServices.Runner, SuiteServices.Workspace] };
            foreach (var network in sets.SelectMany(set => set.SelectMany(service => ServicePairs.NetworksOf(prefix, service, set))).Distinct())
                await docker.RemoveNetworkAsync(network, timeout.Token);
            foreach (var volume in await docker.ListVolumesAsync($"{ServiceContainerSpec.HostLabel}={prefix}", timeout.Token)) await docker.RemoveVolumeAsync(volume, timeout.Token);
            foreach (var service in new[] { "gateway", "runner" }) await docker.RemoveVolumeAsync($"{prefix}-{service}", timeout.Token);
        }
        // the services wrote into their host folders as their own account; the test's account may not delete what root's stand-in account made
        try { Directory.Delete(root, recursive: true); } catch (UnauthorizedAccessException) { } catch (IOException) { }
    }

    [Fact]
    public async Task A_service_opens_its_store_with_its_own_key_which_is_in_no_file_or_variable_and_the_gateway_is_refused_the_runner_s()
    {
        engine.Need();
        var docker = engine.Docker!;
        var image = await engine.ImageAsync(root, Cancel);
        var settings = new HostSettings(DockerApi.DockerSocket, root,
            [new HostedService(SuiteServices.Gateway, image, []), new HostedService(SuiteServices.Runner, image, [])]) { Prefix = prefix, WatchSeconds = 1 };
        var master = new HostMasterKey(settings.KeyFolder);
        master.Ensure();
        await using var endpoints = new HostEndpoints(Path.Combine(AppContext.BaseDirectory, "relay"), new HostApi(master.ServiceKey, log),
            new DockerContainerProcesses(DockerApi.DockerSocket), log);
        Assert.Null(endpoints.Check());
        var host = new ServiceHost(settings, new DockerServiceContainers(docker), log) { Endpoints = endpoints };

        var started = await host.StartAsync(Cancel);

        Assert.All(started, s => Assert.Null(s.Problem));
        var gateway = host.ContainerName(settings.Services[0]);
        var runner = host.ContainerName(settings.Services[1]);
        Assert.True(endpoints.IsOpen("runner", started[1].Container!), $"the runner's endpoint is not served. {log}");

        // the Runner opened its secret store with the key its endpoint gave it, and wrote a secret into it
        var stored = await ResultAsync(docker, runner);
        Assert.StartsWith("ok stored-", stored);
        // its key file is DBKEY, format 1, kind 4: wrapped with the key the host gave the container
        var (code, listing, _) = await docker.ExecAsync(runner, ["sh", "-c", "head -c 7 /volume/secrets/keys/*.key | od -An -tu1"], Cancel);
        Assert.True(code == 0, listing);
        Assert.Equal("68 66 75 69 89 1 4", string.Join(' ', listing.Split((char[])[' ', '\n'], StringSplitOptions.RemoveEmptyEntries)));

        // the key is in no file the container can write (its volume, its host folder, its /tmp) and in no process's variables
        var key = master.ServiceKey("runner");
        var (_, dump, dumpErrors) = await docker.ExecAsync(runner,
            ["sh", "-c", "find /volume /data /tmp -type f -exec od -An -v -tx1 {} + ; for e in /proc/[0-9]*/environ; do od -An -v -tx1 \"$e\"; done"], Cancel);
        var bytes = string.Concat(dump.Where(char.IsAsciiHexDigit));
        Assert.True(bytes.Length > 1000, $"the dump of the container's files is too short to mean anything: {dumpErrors}");
        foreach (var (form, text) in Forms(key))
            Assert.False(bytes.Contains(text, StringComparison.Ordinal), $"the runner's key is in the container, {form}");
        var variables = (await docker.InspectAsync(runner, Cancel))["Config"]!["Env"]!.AsArray().Select(v => v!.GetValue<string>()).ToList();
        Assert.Contains("DBDATAKIT_HOST_ENDPOINT=unix:/tmp/dbdatakit-host/host.sock", variables);
        Assert.Contains($"DBDATAKIT_HOST_MACHINE={Environment.MachineName.ToLowerInvariant()}", variables);
        Assert.DoesNotContain(variables, v => v.Contains(Convert.ToBase64String(key), StringComparison.Ordinal) || v.Contains(Convert.ToHexString(key), StringComparison.OrdinalIgnoreCase));

        // the Gateway's endpoint gives the Gateway's key and refuses the Runner's, whatever the call claims
        var own = await docker.ExecAsync(gateway, ["sh", "-c", $"{Stand} key"], Cancel);
        Assert.Equal((0, "key 32"), (own.ExitCode, own.Stdout.Trim()));
        var other = await docker.ExecAsync(gateway, ["sh", "-c", $"{Stand} key runner"], Cancel);
        Assert.Equal(1, other.ExitCode);
        Assert.Equal("The host service refused this container its key: the endpoint of the gateway's container gives the gateway's key only, never the runner's", other.Stdout.Trim());

        // the Runner's key ring, copied into the Gateway's volume, does not open there
        await engine.CopyAsync(runner, "/volume/secrets", gateway, "/volume/stolen", Cancel);
        var stolen = await docker.ExecAsync(gateway, ["sh", "-c", $"{Stand} open /volume/stolen"], Cancel);
        Assert.Equal(1, stolen.ExitCode);
        Assert.Contains("comes from another service's volume, or from a host with another master key", stolen.Stdout);

        // the Runner's container restarts: the host starts it and its relay again, and the store opens with the same key
        await docker.ExecAsync(runner, ["rm", "/volume/probe.result"], Cancel);
        await docker.KillAsync(runner, Cancel);
        await Until(async () => (await docker.InspectAsync(runner, Cancel))["State"]!["Running"]!.GetValue<bool>() == false, "the runner stopped");
        using (var watching = CancellationTokenSource.CreateLinkedTokenSource(Cancel))
        {
            var watch = host.WatchAsync(watching.Token);
            Assert.Equal(stored, await ResultAsync(docker, runner));
            await watching.CancelAsync();
            await watch;
        }
        Assert.Equal(2, log.Count("The host serves the runner's endpoint in its container."));
    }

    [Fact]
    public async Task The_runner_s_container_asks_the_host_for_a_run_that_sees_only_its_own_files_no_network_and_no_kerberos_and_reaches_the_runner_through_the_relay()
    {
        engine.Need();
        var docker = engine.Docker!;
        var image = await engine.ImageAsync(root, Cancel);
        var runtime = await engine.RuntimeImageAsync(Cancel);
        var settings = new HostSettings(DockerApi.DockerSocket, root,
            [new HostedService(SuiteServices.Gateway, image, []), new HostedService(SuiteServices.Runner, image, [])]) { Prefix = prefix, WatchSeconds = 1, Runtime = runtime };
        var master = new HostMasterKey(settings.KeyFolder);
        master.Ensure();
        var api = new HostApi(master.ServiceKey, log);
        var processes = new DockerContainerProcesses(DockerApi.DockerSocket);
        var relayFolder = Path.Combine(AppContext.BaseDirectory, "relay");
        await using var endpoints = new HostEndpoints(relayFolder, api, processes, log);
        api.Runs = new HostRuns(prefix, runtime, relayFolder, docker, processes, endpoints.OpenAsync, log);
        var host = new ServiceHost(settings, new DockerServiceContainers(docker), log) { Endpoints = endpoints };
        var started = await host.StartAsync(Cancel);
        Assert.All(started, s => Assert.Null(s.Problem));
        var runner = host.ContainerName(settings.Services[1]);
        var gateway = host.ContainerName(settings.Services[0]);
        await ResultAsync(docker, runner);

        // the Runner has a ticket cache and a keytab of its own, and the variable that names the cache; none of it reaches the run
        var (made, _, madeErrors) = await docker.ExecAsync(runner, ["sh", "-c", "echo cache > /volume/krb5cc_10103 && echo key > /volume/runner.keytab"], Cancel);
        Assert.True(made == 0, madeErrors);
        var (code, text, errors) = await docker.ExecAsync(runner, ["sh", "-c", $"KRB5CCNAME=FILE:/volume/krb5cc_10103 KRB5_KTNAME=/volume/runner.keytab {Stand} run"], Cancel);

        Assert.True(code == 0, $"{text}\n{errors}\n{log}");
        Assert.Contains("limits: ", text);
        Assert.Contains("uid: 65534", text);
        var variables = text.Split('\n').Single(l => l.StartsWith("variables: ", StringComparison.Ordinal));
        Assert.Contains("PROBE", variables);
        Assert.DoesNotContain("KRB5", variables);
        Assert.DoesNotContain("DBDATAKIT_HOST_ENDPOINT", variables);
        Assert.Contains("kerberos files: none", text);
        // its own volume and the share, and neither the Runner's host folder nor its volume
        Assert.Contains("mounts: /input/test/host-test-service,/work", text);
        Assert.Contains("input: hello from the caller", text);
        Assert.Contains("network: failed", text);
        Assert.Contains("caller: pong ping", text);
        Assert.Contains("out: made in the run", text);

        // the host removes the run's container and volume once the run closed; the share stays for the Runner's next run
        IReadOnlyList<string> volumes = [];
        await Until(async () =>
        {
            volumes = await docker.ListVolumesAsync($"{ServiceContainerSpec.HostLabel}={prefix}", Cancel);
            return (await docker.ListAsync($"{ServiceContainerSpec.HostLabel}={prefix}", Cancel)).Count == 2
                && !volumes.Any(v => v.StartsWith(prefix + "-run-", StringComparison.Ordinal));
        }, $"the host removed the run's container and volume. {log}");
        Assert.Empty(await docker.ListAsync(HostRuns.RunLabel, Cancel));
        Assert.Single(volumes, v => v.StartsWith(prefix + "-share-runner-", StringComparison.Ordinal));

        // the Gateway may not ask for runs
        var refused = await docker.ExecAsync(gateway, ["sh", "-c", $"{Stand} run"], Cancel);
        Assert.Equal(1, refused.ExitCode);
        Assert.Contains("the gateway's container may not ask for sandboxed runs", refused.Stdout);
    }

    [Fact]
    public async Task An_image_of_this_release_runs_against_a_host_of_the_previous_version_of_the_host_api()
    {
        engine.Need();
        var docker = engine.Docker!;
        var image = await engine.ImageAsync(root, Cancel);
        var settings = new HostSettings(DockerApi.DockerSocket, root, [new HostedService(SuiteServices.Runner, image, [])]) { Prefix = prefix, WatchSeconds = 1 };
        var master = new HostMasterKey(settings.KeyFolder);
        master.Ensure();
        // the host of the release before: it answers version 1 only, as that host did
        var previous = new HostApi(master.ServiceKey, log) { Versions = [DbDataKit.Secrets.Store.HostApiProtocol.PreviousVersion] };
        await using var endpoints = new HostEndpoints(Path.Combine(AppContext.BaseDirectory, "relay"), previous, new DockerContainerProcesses(DockerApi.DockerSocket), log);
        var host = new ServiceHost(settings, new DockerServiceContainers(docker), log) { Endpoints = endpoints };

        var started = await host.StartAsync(Cancel);

        Assert.All(started, s => Assert.Null(s.Problem));
        var runner = host.ContainerName(settings.Services[0]);
        // the image asks in version 2, is refused, and asks again in version 1: its store opens with the key the host gives it
        Assert.StartsWith("ok stored-", await ResultAsync(docker, runner));
        var key = await docker.ExecAsync(runner, ["sh", "-c", $"{Stand} key"], Cancel);
        Assert.Equal((0, "key 32"), (key.ExitCode, key.Stdout.Trim()));
        // a call of version 2 is one that host does not have
        var health = await docker.ExecAsync(runner, ["sh", "-c", $"{Stand} health"], Cancel);
        Assert.Equal((1, "The host service refused this container the health of its services: the host API has no call 'health'"), (health.ExitCode, health.Stdout.Trim()));
    }

    [Fact]
    public async Task A_container_reads_its_own_health_and_output_and_the_gateway_s_is_refused_the_runner_s_output()
    {
        engine.Need();
        var docker = engine.Docker!;
        var image = await engine.ImageAsync(root, Cancel);
        var settings = new HostSettings(DockerApi.DockerSocket, root,
            [new HostedService(SuiteServices.Gateway, image, []), new HostedService(SuiteServices.Runner, image, [])]) { Prefix = prefix, WatchSeconds = 1 };
        var master = new HostMasterKey(settings.KeyFolder);
        master.Ensure();
        var api = new HostApi(master.ServiceKey, log);
        await using var endpoints = new HostEndpoints(Path.Combine(AppContext.BaseDirectory, "relay"), api, new DockerContainerProcesses(DockerApi.DockerSocket), log);
        var host = new ServiceHost(settings, new DockerServiceContainers(docker), log) { Endpoints = endpoints };
        api.Statuses = host.StatusAsync;
        api.Logs = host.LogsAsync;
        var started = await host.StartAsync(Cancel);
        Assert.All(started, s => Assert.Null(s.Problem));
        var gateway = host.ContainerName(settings.Services[0]);
        await ResultAsync(docker, gateway);

        var health = await docker.ExecAsync(gateway, ["sh", "-c", $"{Stand} health"], Cancel);
        Assert.Equal((0, $"gateway running {image}"), (health.ExitCode, health.Stdout.Trim()));
        var own = await docker.ExecAsync(gateway, ["sh", "-c", $"{Stand} logs"], Cancel);
        Assert.Equal((0, "host-test-service serves"), (own.ExitCode, own.Stdout.Trim()));
        var other = await docker.ExecAsync(gateway, ["sh", "-c", $"{Stand} logs runner"], Cancel);
        Assert.Equal((1, "The host service refused this container its output: the endpoint of the gateway's container gives the gateway's own output only, never the runner's"),
            (other.ExitCode, other.Stdout.Trim()));
    }

    [Fact]
    public async Task Two_runs_at_once_are_kept_apart_and_a_run_sees_no_service_s_socket_and_a_share_holds_only_files_of_its_own_service()
    {
        engine.Need();
        var docker = engine.Docker!;
        var image = await engine.ImageAsync(root, Cancel);
        var runtime = await engine.RuntimeImageAsync(Cancel);
        var settings = new HostSettings(DockerApi.DockerSocket, root,
            [new HostedService(SuiteServices.Runner, image, []), new HostedService(SuiteServices.Workspace, image, [])]) { Prefix = prefix, WatchSeconds = 1, Runtime = runtime };
        var master = new HostMasterKey(settings.KeyFolder);
        master.Ensure();
        var api = new HostApi(master.ServiceKey, log);
        var processes = new DockerContainerProcesses(DockerApi.DockerSocket);
        var relayFolder = Path.Combine(AppContext.BaseDirectory, "relay");
        await using var endpoints = new HostEndpoints(relayFolder, api, processes, log);
        api.Runs = new HostRuns(prefix, runtime, relayFolder, docker, processes, endpoints.OpenAsync, log);
        var host = new ServiceHost(settings, new DockerServiceContainers(docker), log) { Endpoints = endpoints };
        var started = await host.StartAsync(Cancel);
        Assert.All(started, s => Assert.Null(s.Problem));
        var runner = host.ContainerName(settings.Services[0]);
        var workspace = host.ContainerName(settings.Services[1]);
        await ResultAsync(docker, runner);
        await ResultAsync(docker, workspace);

        // run B leaves a file, a socket and a process named after a mark and holds on; run A, at the same time, looks for them
        var (code, text, errors) = await docker.ExecAsync(runner, ["sh", "-c", $"{Stand} pair"], Cancel);

        Assert.True(code == 0, $"{text}\n{errors}\n{log}");
        TestContext.Current.TestOutputHelper?.WriteLine(text);
        Assert.Matches("(?m)^b: held [0-9a-f]{32}$", text);
        Assert.Contains("named after b's mark: none", text);
        Assert.Contains("processes naming b's mark: 0 of ", text);
        Assert.Contains("755 /input/test/host-test-service,", text);
        // the only socket run A finds is its own relay's: neither run B's nor the services' host.sock and runs.sock
        Assert.Contains("\nsockets: /tmp/dbdatakit-relay/probe.sock\n", text);
        Assert.Contains("\nunix sockets bound: /tmp/dbdatakit-relay/probe.sock\n", text);
        // its own volume, its share and the relay's folder, read only; no volume, folder or socket of a service or of run B
        Assert.Contains("\nmounts: /host/relay,/input/test/host-test-service,/work\n", text);
        Assert.Contains("\nwork: \n", text);
        Assert.Contains("644 /input/test/host-test-service/host-test-service.dll", text);
        Assert.Contains("share writable: no", text);
        // run A's relay reaches run A's caller, though run B's caller listens on a socket of the same name
        Assert.Contains("relay: run a's caller got ping from a", text);
        Assert.Contains("a exit: 0", text);
        Assert.Contains("b exit: 0", text);
        Assert.Contains("a's folder: a.txt,probe.sock", text);
        Assert.Matches("(?m)^b's folder: b-[0-9a-f]{32}\\.txt,probe.sock$", text);

        // a share that holds a link is refused, as the launcher refuses one, and leaves no volume
        var linked = await docker.ExecAsync(runner, ["sh", "-c", $"{Stand} share-link"], Cancel);
        Assert.Equal("refused: The folder to share holds passwd, which is a link or not a file or a folder; a shared folder holds only files and folders.", linked.Stdout.Trim());

        // the Workspace's runs never read the Runner's shares
        var unshared = await docker.ExecAsync(workspace, ["sh", "-c", $"{Stand} unshared"], Cancel);
        Assert.Equal("refused: The folder 'test/host-test-service' is not shared for the workspace's runs; share it first.", unshared.Stdout.Trim());

        IReadOnlyList<string> volumes = [];
        await Until(async () =>
        {
            volumes = await docker.ListVolumesAsync($"{ServiceContainerSpec.HostLabel}={prefix}", Cancel);
            return !volumes.Any(v => v.StartsWith(prefix + "-run-", StringComparison.Ordinal));
        }, $"the host removed both runs' volumes. {log}");
        // the Runner's one share; neither the refused share nor any share of the Workspace's has a volume
        Assert.Single(volumes, v => v.StartsWith(prefix + "-share-", StringComparison.Ordinal));
        Assert.Single(volumes, v => v.StartsWith(prefix + "-share-runner-", StringComparison.Ordinal));
    }

    // what the stand-in wrote at its start, once it is there
    private async Task<string> ResultAsync(DockerApi docker, string container)
    {
        string result = "";
        await Until(async () =>
        {
            try
            {
                var (code, text, _) = await docker.ExecAsync(container, ["cat", "/volume/probe.result"], Cancel);
                result = text.Trim();
                return code == 0 && result.Length > 0;
            }
            catch (InvalidOperationException)
            {
                // the container is not running yet: the host starts it on its next look
                return false;
            }
        }, $"the {container}'s stand-in wrote its result. {log}");
        return result;
    }

    // the key as raw bytes, base64 and hex, each as the hex of the bytes a file would hold
    private static IEnumerable<(string Form, string Hex)> Forms(byte[] key)
    {
        yield return ("as raw bytes", Convert.ToHexStringLower(key));
        yield return ("in base64", Convert.ToHexStringLower(Encoding.ASCII.GetBytes(Convert.ToBase64String(key))));
        yield return ("in lower-case hex", Convert.ToHexStringLower(Encoding.ASCII.GetBytes(Convert.ToHexStringLower(key))));
        yield return ("in upper-case hex", Convert.ToHexStringLower(Encoding.ASCII.GetBytes(Convert.ToHexString(key))));
    }

    private static async Task Until(Func<Task<bool>> condition, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(90);
        while (!await condition())
        {
            if (DateTime.UtcNow > until) Assert.Fail($"Waited 90 seconds for {what}.");
            await Task.Delay(250, Cancel);
        }
    }

    /// <summary>The host's log lines, kept for the test's messages and counts.</summary>
    private sealed class LogLines : ILogger
    {
        private readonly List<string> lines = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (lines) lines.Add($"{logLevel}: {formatter(state, exception)} {exception?.Message}".Trim());
        }

        public int Count(string line)
        {
            lock (lines) return lines.Count(l => l == "Information: " + line);
        }

        public override string ToString()
        {
            lock (lines) return "The host wrote: " + string.Join(" | ", lines);
        }
    }

    /// <summary>The Docker engine on this machine, with the .NET runtime's image pulled once; or why there is none.</summary>
    public sealed class Engine : IAsyncLifetime
    {
        /// <summary>The stand-in image's base: the .NET runtime, which runs the stand-in and the relay.</summary>
        public const string BaseImage = "mcr.microsoft.com/dotnet/runtime:10.0-alpine";

        /// <summary>The base of the runtime image of the runs, as <c>dist/images/Dockerfile.runtime</c> has it: the .NET runtime with GNU tar.</summary>
        public const string RuntimeBase = "mcr.microsoft.com/dotnet/runtime:10.0";

        private string? missing;
        private readonly List<string> images = [];

        internal DockerApi? Docker { get; private set; }

        public void Need()
        {
            if (missing is null) return;
            Assert.False(string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_REQUIRE_DOCKER"), "true", StringComparison.OrdinalIgnoreCase),
                "Docker is required but " + missing);
            Assert.Skip(missing);
        }

        public async ValueTask InitializeAsync()
        {
            if (!OperatingSystem.IsLinux()) { missing = "the host service runs on Linux"; return; }
            if (!File.Exists(DockerApi.DockerSocket)) { missing = $"no Docker engine socket at {DockerApi.DockerSocket}"; return; }
            Docker = new DockerApi(DockerApi.DockerSocket);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                if (!await Docker.ImageExistsAsync(BaseImage, timeout.Token)) await Docker.PullAsync(BaseImage, timeout.Token);
                if (!await Docker.ImageExistsAsync(RuntimeBase, timeout.Token)) await Docker.PullAsync(RuntimeBase, timeout.Token);
            }
            catch (Exception e) when (e is HttpRequestException or SocketException or InvalidOperationException or OperationCanceledException or ContainerPlatformUnavailableException)
            {
                missing = $"the Docker engine at {DockerApi.DockerSocket} did not answer or could not pull {BaseImage}: {e}";
            }
        }

        /// <summary>
        /// The stand-in image, by its id: the runtime with <c>/data</c> and <c>/volume</c> owned by the account the test's services run as, that
        /// account as its <c>USER</c>, and the stand-in in <c>/opt/service</c> as its process.
        /// </summary>
        public async Task<string> ImageAsync(string folder, CancellationToken cancel)
        {
            var uid = HostFolders.OwnUid();
            var user = uid == 0 ? "10199:10199" : $"{uid}:{HostFolders.Stat(folder).Gid}";
            var maker = await Docker!.CreateAsync(new JsonObject
            {
                ["Image"] = BaseImage,
                ["User"] = "0",
                ["Cmd"] = new JsonArray("sh", "-c", $"install -d -o {user.Split(':')[0]} -g {user.Split(':')[1]} -m 0700 /data /volume && install -d -m 0755 /opt/service"),
                ["Labels"] = new JsonObject { [ServiceContainerSpec.HostLabel] = "test-image" },
            }, cancel);
            try
            {
                await Docker.StartAsync(maker, cancel);
                var made = await Docker.WaitAsync(maker, cancel);
                Assert.Equal(0, made);
                using (var tar = new MemoryStream())
                {
                    await using (var writer = new TarWriter(tar, TarEntryFormat.Pax, leaveOpen: true))
                        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "service")))
                        {
                            var entry = new PaxTarEntry(TarEntryType.RegularFile, Path.GetFileName(file)) { Mode = (UnixFileMode)0x1A4, DataStream = File.OpenRead(file) };
                            await writer.WriteEntryAsync(entry, cancel);
                            await entry.DataStream.DisposeAsync();
                        }
                    tar.Position = 0;
                    using var put = await Http().PutAsync($"containers/{maker}/archive?path=/opt/service", new StreamContent(tar), cancel);
                    Assert.True(put.IsSuccessStatusCode, $"copying the stand-in into the image failed: {await put.Content.ReadAsStringAsync(cancel)}");
                }
                var config = new JsonObject
                {
                    ["User"] = user,
                    ["Cmd"] = new JsonArray("dotnet", "/opt/service/host-test-service.dll", "serve"),
                    ["Labels"] = new JsonObject { ["dbdatakit.test.mark"] = Guid.NewGuid().ToString("N") },
                };
                using var committed = await Http().PostAsJsonAsync($"commit?container={maker}", config, cancel);
                var body = await committed.Content.ReadAsStringAsync(cancel);
                Assert.True(committed.IsSuccessStatusCode, $"commit failed: {body}");
                var id = JsonNode.Parse(body)!["Id"]!.GetValue<string>();
                images.Add(id);
                return id;
            }
            finally
            {
                await Docker.RemoveAsync(maker, CancellationToken.None);
            }
        }

        /// <summary>
        /// The runtime image of the runs, by its id, made as <c>dist/images/Dockerfile.runtime</c> makes it: the .NET runtime with <c>/work</c> owned by
        /// 65534, which is its <c>USER</c>.
        /// </summary>
        public async Task<string> RuntimeImageAsync(CancellationToken cancel)
        {
            var maker = await Docker!.CreateAsync(new JsonObject
            {
                ["Image"] = RuntimeBase,
                ["User"] = "0",
                ["Cmd"] = new JsonArray("sh", "-c", "install -d -o 65534 -g 65534 -m 0700 /work"),
                ["Labels"] = new JsonObject { [ServiceContainerSpec.HostLabel] = "test-image" },
            }, cancel);
            try
            {
                await Docker.StartAsync(maker, cancel);
                Assert.Equal(0, await Docker.WaitAsync(maker, cancel));
                var config = new JsonObject { ["User"] = "65534:65534", ["Labels"] = new JsonObject { ["dbdatakit.test.mark"] = Guid.NewGuid().ToString("N") } };
                using var committed = await Http().PostAsJsonAsync($"commit?container={maker}", config, cancel);
                var body = await committed.Content.ReadAsStringAsync(cancel);
                Assert.True(committed.IsSuccessStatusCode, $"commit failed: {body}");
                var id = JsonNode.Parse(body)!["Id"]!.GetValue<string>();
                images.Add(id);
                return id;
            }
            finally
            {
                await Docker.RemoveAsync(maker, CancellationToken.None);
            }
        }

        /// <summary>Copies a folder of one container into another, as a file copy across volumes would (GET and PUT of the archive).</summary>
        public async Task CopyAsync(string from, string path, string to, string into, CancellationToken cancel)
        {
            var (code, _, errors) = await Docker!.ExecAsync(to, ["mkdir", "-p", into], cancel);
            Assert.True(code == 0, errors);
            using var http = Http();
            using var got = await http.GetAsync($"containers/{from}/archive?path={Uri.EscapeDataString(path)}", cancel);
            Assert.True(got.IsSuccessStatusCode, await got.Content.ReadAsStringAsync(cancel));
            var tar = await got.Content.ReadAsByteArrayAsync(cancel);
            using var put = await http.PutAsync($"containers/{to}/archive?path={Uri.EscapeDataString(into)}", new ByteArrayContent(tar), cancel);
            Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync(cancel));
        }

        // Docker's API for what DockerApi has no call for, since only tests make images and copy files
        private static HttpClient Http() => new(new SocketsHttpHandler
        {
            ConnectCallback = async (_, token) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(DockerApi.DockerSocket), token);
                return new NetworkStream(socket, ownsSocket: true);
            },
        }) { BaseAddress = new Uri("http://docker/v1.44/") };

        public async ValueTask DisposeAsync()
        {
            if (Docker is null) return;
            using var http = Http();
            foreach (var image in images)
                using (await http.DeleteAsync($"images/{image}?force=true")) { }
            Docker.Dispose();
        }
    }
}
