using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using DbDataKit.Hosting.Startup;
using DbDataKit.Sandbox;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The host on Docker: it starts the four services, each container with the host's fixed options, restarts one that stops, and a host that starts
/// again adopts the running containers. The services are stand-ins: a small image per test with a numbered <c>USER</c>, a health check and a
/// process that writes to <c>/data</c> and <c>/volume</c> and waits, so the test needs no build of the suite's images. The tests skip where no Docker
/// engine answers on <c>/var/run/docker.sock</c>, and fail there with <c>DBDATAKIT_TEST_REQUIRE_DOCKER=true</c>.
/// </summary>
public sealed class ServiceHostDockerTests : IClassFixture<ServiceHostDockerTests.Engine>, IAsyncLifetime
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly Engine engine;
    private readonly string root = Directory.CreateTempSubdirectory("host-docker-").FullName;
    private readonly string prefix = "dbdatakit-test-" + Guid.NewGuid().ToString("N")[..8];

    public ServiceHostDockerTests(Engine engine) => this.engine = engine;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (engine.Docker is { } docker)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            foreach (var id in await docker.ListAsync($"{ServiceContainerSpec.HostLabel}={prefix}", timeout.Token)) await docker.RemoveAsync(id, timeout.Token);
            foreach (var name in new[] { "console-gateway", "console-runner", "console-workspace", "gateway-runner", "runner", "workspace" })
                await docker.RemoveNetworkAsync($"{prefix}-{name}", timeout.Token);
            foreach (var service in SuiteServices.All) await docker.RemoveVolumeAsync($"{prefix}-{HostedService.NameOf(service)}", timeout.Token);
        }
        // the services wrote into their host folders as their own account; the test's account may not delete what root's stand-in account made
        try { Directory.Delete(root, recursive: true); } catch (UnauthorizedAccessException) { } catch (IOException) { }
    }

    private HostSettings Settings(string image, int consolePort) =>
        new(Engine.SocketPath, root, [.. SuiteServices.All.Select(s => new HostedService(s, image, s == SuiteServices.Console ? [consolePort] : []))])
        {
            Prefix = prefix,
            WatchSeconds = 1,
        };

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task The_host_starts_the_four_services_each_with_the_host_s_options_and_only_its_own_folder_volume_and_networks()
    {
        engine.Need();
        var docker = engine.Docker!;
        var image = await engine.ImageAsync(root, "1", Cancel);
        var port = FreePort();
        var host = new ServiceHost(Settings(image, port), new DockerServiceContainers(docker));

        var statuses = await host.StartAsync(Cancel);

        Assert.All(statuses, s => Assert.Null(s.Problem));
        Assert.All(statuses, s => Assert.Equal(ServiceContainerState.Running, s.State));
        var user = TestAccount.User(root);
        var imageEnv = Strings((await docker.InspectImageAsync(image, Cancel))!["Config"]!["Env"]);
        foreach (var service in host.Settings.Services)
        {
            var inspected = await docker.InspectAsync(host.ContainerName(service), Cancel);
            var config = inspected["HostConfig"]!;
            Assert.Equal(image, inspected["Image"]!.GetValue<string>());
            Assert.Equal(user, inspected["Config"]!["User"]!.GetValue<string>());
            Assert.Equal(["ALL"], Strings(config["CapDrop"]));
            Assert.Empty(Strings(config["CapAdd"]));
            Assert.True(config["ReadonlyRootfs"]!.GetValue<bool>());
            Assert.False(config["Privileged"]!.GetValue<bool>());
            Assert.Equal(["no-new-privileges"], Strings(config["SecurityOpt"]));
            Assert.Equal("no", config["RestartPolicy"]!["Name"]!.GetValue<string>());
            // the image's variables, the machine's name and the service's backup folder: the host gives no other to a container it serves no endpoint
            Assert.Equal(imageEnv.Append($"DBDATAKIT_HOST_MACHINE={Environment.MachineName.ToLowerInvariant()}").Append("DBDATAKIT_BACKUP=/backup").Order(StringComparer.Ordinal), Strings(inspected["Config"]!["Env"]).Order(StringComparer.Ordinal));
            // three mounts: the service's host folder, its part of the backup set and its own volume; nothing else of the machine, no platform socket
            var mounts = inspected["Mounts"]!.AsArray().Select(m => (Type: m!["Type"]!.GetValue<string>(), Source: m["Source"]!.GetValue<string>(),
                Name: m["Name"]?.GetValue<string>(), Destination: m["Destination"]!.GetValue<string>(), Rw: m["RW"]!.GetValue<bool>())).OrderBy(m => m.Destination).ToList();
            Assert.Equal(3, mounts.Count);
            Assert.Equal(("bind", ServiceHost.BackupFolderOf(host.Settings, service), "/backup", true), (mounts[0].Type, mounts[0].Source, mounts[0].Destination, mounts[0].Rw));
            Assert.Equal(("bind", host.HostFolder(service), "/data", true), (mounts[1].Type, mounts[1].Source, mounts[1].Destination, mounts[1].Rw));
            Assert.Equal(("volume", host.VolumeName(service), "/volume", true), (mounts[2].Type, mounts[2].Name, mounts[2].Destination, mounts[2].Rw));
            Assert.Equal(["/tmp"], ((JsonObject)config["Tmpfs"]!).Select(t => t.Key));
            var networks = ((JsonObject)inspected["NetworkSettings"]!["Networks"]!).Select(n => n.Key).Order();
            Assert.Equal(ServicePairs.NetworksOf(prefix, service.Service, SuiteServices.All.ToList()).Order(), networks);
            // the service wrote into its host folder and its volume as its own account
            Assert.True(File.Exists(Path.Combine(host.HostFolder(service), "written")), $"the {service.Name} wrote nothing into its host folder");
        }
        var bindings = (await docker.InspectAsync(host.ContainerName(host.Settings.Services[0]), Cancel))["HostConfig"]!["PortBindings"]!.AsObject();
        Assert.Equal($"{port}/tcp", Assert.Single(bindings).Key);

        // inside: no capability, no new privileges, a root that cannot be written
        var runner = host.ContainerName(host.Settings.Services[2]);
        var status = await docker.ExecAsync(runner, ["grep", "-E", "^(CapEff|NoNewPrivs)", "/proc/self/status"], Cancel);
        Assert.Equal(["CapEff:\t0000000000000000", "NoNewPrivs:\t1"], status.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        await Exec(docker, runner, ["touch", "/probe"], succeeds: false);
        await Exec(docker, runner, ["touch", "/tmp/probe"], succeeds: true);

        // only the pairs that call each other reach each other by name. The name is looked up with getent (the C library's resolver), not
        // busybox's nslookup: nslookup also asks for the name under each search domain of the container's resolv.conf, which Docker copies
        // from the machine (a GitHub runner has one), and exits 1 when that answer is NXDOMAIN even though the name itself resolved.
        var workspace = host.ContainerName(host.Settings.Services[3]);
        await Exec(docker, workspace, ["getent", "hosts", "console"], succeeds: true);
        await Exec(docker, workspace, ["getent", "hosts", "gateway"], succeeds: false);
        await Exec(docker, workspace, ["getent", "hosts", "runner"], succeeds: false);
        await Exec(docker, runner, ["getent", "hosts", "gateway"], succeeds: true);

        // the images' health checks pass, and the host reports them
        await Until(async () => (await host.StatusAsync(Cancel)).All(s => s.Health == "healthy"), "every service healthy");
    }

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task A_stopped_container_is_started_again_and_a_host_that_starts_again_adopts_the_running_containers()
    {
        engine.Need();
        var docker = engine.Docker!;
        var image = await engine.ImageAsync(root, "1", Cancel);
        var settings = Settings(image, FreePort());
        var platform = new DockerServiceContainers(docker);
        var host = new ServiceHost(settings, platform);
        var first = await host.StartAsync(Cancel);
        var startedAt = new Dictionary<string, string>();
        foreach (var s in first) startedAt[s.Container!] = (await docker.InspectAsync(s.Container!, Cancel))["State"]!["StartedAt"]!.GetValue<string>();

        // the runner's process dies: the host's watch starts the same container again
        var runner = first[2].Container!;
        await docker.KillAsync(runner, Cancel);
        await Until(async () => (await docker.InspectAsync(runner, Cancel))["State"]!["Running"]!.GetValue<bool>() == false, "the runner stopped");
        using (var watching = CancellationTokenSource.CreateLinkedTokenSource(Cancel))
        {
            var watch = host.WatchAsync(watching.Token);
            await Until(async () => (await docker.InspectAsync(runner, Cancel))["State"]!["Running"]!.GetValue<bool>(), "the runner started again");
            await watching.CancelAsync();
            await watch;
        }

        // a new host (the host service restarted) adopts the four running containers: same containers, not started again
        var again = await new ServiceHost(settings, platform).StartAsync(Cancel);
        Assert.Equal(first.Select(s => s.Container), again.Select(s => s.Container));
        foreach (var s in again.Where(s => s.Container != runner))
            Assert.Equal(startedAt[s.Container!], (await docker.InspectAsync(s.Container!, Cancel))["State"]!["StartedAt"]!.GetValue<string>());

        // a new image of the runner: its container is replaced, its volume kept, the others adopted
        var newer = await engine.ImageAsync(root, "2", Cancel);
        var changed = settings with { Services = [.. settings.Services.Select(s => s.Service == SuiteServices.Runner ? s with { Image = newer } : s)] };
        var replaced = await new ServiceHost(changed, platform).StartAsync(Cancel);
        Assert.NotEqual(runner, replaced[2].Container);
        Assert.Equal(first.Where((_, i) => i != 2).Select(s => s.Container), replaced.Where((_, i) => i != 2).Select(s => s.Container));
        Assert.Null(await docker.TryInspectAsync(runner, Cancel));
        var kept = await docker.ExecAsync(replaced[2].Container!, ["cat", "/volume/starts"], Cancel);
        Assert.True(kept.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length >= 3, $"the runner's volume was not kept: {kept.Stdout}");
    }

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task A_host_folder_other_accounts_can_write_is_not_mounted_and_its_service_not_started()
    {
        engine.Need();
        var docker = engine.Docker!;
        var image = await engine.ImageAsync(root, "1", Cancel);
        var settings = Settings(image, FreePort()) with { Services = [new HostedService(SuiteServices.Workspace, image, [])] };
        var folder = Path.Combine(root, "workspace");
        var account = HostFolders.ImageAccount(TestAccount.User(root))!.Value;
        HostFolders.Prepare(folder, account.Uid, account.Gid);
        File.SetUnixFileMode(folder, (UnixFileMode)0x1FF);

        var status = Assert.Single(await new ServiceHost(settings, new DockerServiceContainers(docker)).StartAsync(Cancel));

        Assert.Contains($"{folder} has mode 0777, which lets other accounts write in it", status.Problem);
        Assert.Null(await docker.TryInspectAsync($"{prefix}-workspace", Cancel));
    }

    // runs a command in a container and fails naming the container, the command, its exit code and its output when it did not end as expected
    private static async Task Exec(DockerApi docker, string container, string[] command, bool succeeds)
    {
        var (code, stdout, stderr) = await docker.ExecAsync(container, command, Cancel);
        Assert.True(succeeds == (code == 0),
            $"In {container}, `{string.Join(' ', command)}` exited with {code}, and the test expected it to {(succeeds ? "succeed" : "fail")}. Output: {stdout} {stderr}");
    }

    private static List<string> Strings(JsonNode? node) => node is JsonArray array ? [.. array.Select(n => n!.GetValue<string>())] : [];

    // the console's published port must be known before its container starts, so it comes from the free ports the tests hand out
    private static int FreePort() => DbDataKit.Testing.TestPorts.Free();

    private static async Task Until(Func<Task<bool>> condition, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        while (!await condition())
        {
            if (DateTime.UtcNow > until) Assert.Fail($"Waited 60 seconds for {what}.");
            await Task.Delay(250, Cancel);
        }
    }

    /// <summary>The Docker engine on this machine, with the stand-in's base image pulled once; or why there is none.</summary>
    public sealed class Engine : IAsyncLifetime
    {
        /// <summary>
        /// The platform's socket: Docker's, or the one <c>DBDATAKIT_TEST_CONTAINER_SOCKET</c> names, such as rootful Podman's
        /// (<see cref="DockerApi.PodmanSocket"/>).
        /// </summary>
        public static string SocketPath { get; } = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_CONTAINER_SOCKET") is { Length: > 0 } named ? named : DockerApi.DockerSocket;

        /// <summary>The platform's command line on this machine, which builds images: <c>podman</c> for a Podman socket, else <c>docker</c>.</summary>
        public static string Command => SocketPath.Contains("podman", StringComparison.Ordinal) ? "podman" : "docker";

        /// <summary>The stand-in images' base: small, with a shell and getent.</summary>
        public const string BaseImage = "mcr.microsoft.com/dotnet/runtime-deps:10.0-alpine";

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
            if (!File.Exists(SocketPath)) { missing = $"no container platform socket at {SocketPath}"; return; }
            Docker = new DockerApi(SocketPath);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                if (!await Docker.ImageExistsAsync(BaseImage, timeout.Token)) await Docker.PullAsync(BaseImage, timeout.Token);
            }
            catch (Exception e) when (e is HttpRequestException or SocketException or InvalidOperationException or OperationCanceledException or ContainerPlatformUnavailableException)
            {
                missing = $"the container platform at {SocketPath} did not answer or could not pull {BaseImage}: {e}";
            }
        }

        /// <summary>
        /// A stand-in service image, by its id: the base with <c>/data</c> and <c>/volume</c> owned by the test's account, that account as its <c>USER</c>,
        /// a health check that passes once the process has started, and a process that writes into both folders and waits. <paramref name="mark"/>
        /// makes images of different ids.
        /// </summary>
        public async Task<string> ImageAsync(string folder, string mark, CancellationToken cancel)
        {
            var user = TestAccount.User(folder);
            var maker = await Docker!.CreateAsync(new JsonObject
            {
                ["Image"] = BaseImage,
                ["User"] = "0",
                ["Cmd"] = new JsonArray("sh", "-c", $"install -d -o {user.Split(':')[0]} -g {user.Split(':')[1]} -m 0700 /data /volume"),
                ["Labels"] = new JsonObject { [ServiceContainerSpec.HostLabel] = "test-image" },
            }, cancel);
            try
            {
                await Docker.StartAsync(maker, cancel);
                var made = await Docker.WaitAsync(maker, cancel);
                if (made != 0)
                {
                    var (stdout, stderr, _) = await Docker.LogsAsync(maker, 65536, cancel);
                    Assert.Fail($"Making the stand-in image's folders exited with {made}: {stdout} {stderr}");
                }
                var config = new JsonObject
                {
                    ["User"] = user,
                    ["Cmd"] = new JsonArray("sh", "-c", "touch /data/written && date >> /volume/starts && trap 'exit 0' TERM && while :; do sleep 1; done"),
                    ["Healthcheck"] = new JsonObject
                    {
                        ["Test"] = new JsonArray("CMD-SHELL", "test -s /volume/starts"),
                        ["Interval"] = 1_000_000_000L,
                        ["Timeout"] = 2_000_000_000L,
                        ["Retries"] = 3,
                    },
                    ["Labels"] = new JsonObject { ["dbdatakit.test.mark"] = mark + Guid.NewGuid().ToString("N") },
                };
                var id = await CommitAsync(maker, config, cancel);
                images.Add(id);
                return id;
            }
            finally
            {
                await Docker.RemoveAsync(maker, CancellationToken.None);
            }
        }

        // POST /commit makes an image of a container, with the body as the image's settings; DockerApi has no call for it, since only tests make images
        private static async Task<string> CommitAsync(string container, JsonObject config, CancellationToken cancel)
        {
            using var http = new HttpClient(new SocketsHttpHandler
            {
                ConnectCallback = async (_, token) =>
                {
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(SocketPath), token);
                    return new NetworkStream(socket, ownsSocket: true);
                },
            }) { BaseAddress = new Uri("http://docker/v1.44/") };
            using var response = await http.PostAsJsonAsync($"commit?container={container}", config, cancel);
            var body = await response.Content.ReadAsStringAsync(cancel);
            Assert.True(response.IsSuccessStatusCode, $"commit failed: {body}");
            return JsonNode.Parse(body)!["Id"]!.GetValue<string>();
        }

        public async ValueTask DisposeAsync()
        {
            if (Docker is null) return;
            using var http = new HttpClient(new SocketsHttpHandler
            {
                ConnectCallback = async (_, token) =>
                {
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(SocketPath), token);
                    return new NetworkStream(socket, ownsSocket: true);
                },
            }) { BaseAddress = new Uri("http://docker/v1.44/") };
            foreach (var image in images)
                using (await http.DeleteAsync($"images/{image}?force=true")) { }
            Docker.Dispose();
        }
    }
}
