using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Hosting.Startup;
using DbDataKit.Outbound;
using DbDataKit.Sandbox;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The gateway network on Docker, or on rootful Podman when <c>DBDATAKIT_TEST_CONTAINER_SOCKET</c> names its socket (<c>network: gateway</c>): the
/// host starts the egress sidecar from the image dist/images/Dockerfile.egress builds,
/// and two stand-in services whose one way out is the sidecar. Each reaches the names and ports on its own list and nothing else: a name off its list,
/// the other service's names among them, does not resolve, an address off its list is dropped, and the machine's own listener is reached at
/// <c>host.internal</c> only on a port the list names. Targets outside are containers on the sidecar's outside network, named by aliases the
/// platform's DNS server answers. The tests skip where no platform answers on its socket, and fail there with
/// <c>DBDATAKIT_TEST_REQUIRE_DOCKER=true</c>. <c>DBDATAKIT_TEST_EGRESS_IMAGE</c> names an egress image already on the platform, which the test
/// then uses instead of building one.
/// </summary>
public sealed class GatewayNetworkDockerTests : IClassFixture<ServiceHostDockerTests.Engine>, IAsyncLifetime
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly ServiceHostDockerTests.Engine engine;
    private readonly string root = Directory.CreateTempSubdirectory("host-gateway-").FullName;
    private readonly string prefix = "dbdatakit-test-" + Guid.NewGuid().ToString("N")[..8];
    private readonly List<TcpListener> listeners = [];
    private string? egressImage;

    // the targets' own label: the host removes a container of its own label that is none of its services
    private const string TargetLabel = "dbdatakit.test.target";

    public GatewayNetworkDockerTests(ServiceHostDockerTests.Engine engine) => this.engine = engine;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var listener in listeners) listener.Stop();
        if (engine.Docker is { } docker)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            foreach (var label in new[] { ServiceContainerSpec.HostLabel, TargetLabel })
                foreach (var id in await docker.ListAsync($"{label}={prefix}", timeout.Token)) await docker.RemoveAsync(id, timeout.Token);
            foreach (var service in new[] { "runner", "workspace" })
            {
                await docker.RemoveNetworkAsync(GatewayNetwork.NetworkOf(prefix, service), timeout.Token);
                await docker.RemoveVolumeAsync($"{prefix}-{service}", timeout.Token);
            }
            await docker.RemoveNetworkAsync(GatewayNetwork.InternalNetworkOf(prefix, "runner", "workspace"), timeout.Token);
            await docker.RemoveNetworkAsync(GatewayNetwork.OutsideNetworkOf(prefix), timeout.Token);
            if (egressImage is not null && GivenEgressImage is null) await Docker(["image", "rm", egressImage], timeout.Token);
        }
        try { Directory.Delete(root, recursive: true); } catch (UnauthorizedAccessException) { } catch (IOException) { }
    }

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task Two_services_reach_only_the_names_addresses_and_machine_ports_on_their_own_lists()
    {
        engine.Need();
        var docker = engine.Docker!;
        egressImage = await EgressImageAsync();
        var image = await engine.ImageAsync(root, "gateway", Cancel);
        var allowed = Listen("machine-allowed");
        var other = Listen("machine-other");
        var published = DbDataKit.Testing.TestPorts.Free();
        // the targets: three containers on the outside network, each answering its name on 7000 and 7001
        var one = $"{prefix}-one";
        var two = $"{prefix}-two";
        var three = $"{prefix}-three";
        // a name under a wildcard of the runner's list
        var under = $"api.{prefix}.test";

        var runner = new HostedService(SuiteServices.Runner, image, [published]);
        // the runner's list as the console last gave it, kept by the host
        EgressLists.Load(root).Set("runner", [$"tcp://{one}:7000", $"tcp://*.{prefix}.test:7000", $"tcp://host.internal:{allowed}"]);
        var settings = new HostSettings(ServiceHostDockerTests.Engine.SocketPath, root, [runner, new HostedService(SuiteServices.Workspace, image, [])])
        {
            Prefix = prefix,
            WatchSeconds = 1,
            Network = HostNetwork.Gateway,
            Egress = egressImage,
        };
        // the workspace's list names an address, which reaches it without a name: the third target's, known once the outside network is made
        var log = new KeptLog();
        var host = new ServiceHost(settings, new DockerServiceContainers(docker), log);
        var statuses = await host.StartAsync(Cancel);
        Assert.All(statuses, s => Assert.Null(s.Problem));
        var outside = GatewayNetwork.OutsideNetworkOf(prefix);
        var addresses = new Dictionary<string, string>();
        foreach (var target in new[] { one, two, three, under }) addresses[target] = await TargetAsync(docker, outside, target);
        // the console gives the workspace's list while everything runs: the running sidecar applies it at once
        var given = await host.OutboundAsync(new System.Text.Json.Nodes.JsonObject
        {
            ["service"] = "workspace", ["entries"] = new System.Text.Json.Nodes.JsonArray($"tcp://{two}:7000", $"tcp://{addresses[three]}:7001"),
        }, Cancel);
        Assert.True((bool)given["outbound"]!["applied"]!, given.ToJsonString() + "\nThe host's log:\n" + log);
        var runnerContainer = host.ContainerName(settings.Services[0]);
        var workspaceContainer = host.ContainerName(settings.Services[1]);

        // the sidecar alone holds NET_ADMIN (bit 12 of the bounding set its processes run with); the services hold no capability and ask the sidecar
        // for names
        Assert.Equal(1UL << 12, await BoundingSetAsync(docker, $"{prefix}-{GatewayNetwork.Service}"));
        Assert.Equal(0UL, await BoundingSetAsync(docker, runnerContainer));
        Assert.Equal(0UL, await BoundingSetAsync(docker, workspaceContainer));
        var inspected = await docker.InspectAsync(runnerContainer, Cancel);
        Assert.Equal(GatewayNetwork.NetworksOf(prefix, SuiteServices.Runner, [SuiteServices.Runner, SuiteServices.Workspace]),
            ((JsonObject)inspected["NetworkSettings"]!["Networks"]!).Select(n => n.Key));

        // each reaches an allowed name and port
        await Until(async () => (await Connect(docker, runnerContainer, one, 7000)).Contains(one, StringComparison.Ordinal), $"the runner reaching {one}:7000");
        Assert.Contains(two, await Connect(docker, workspaceContainer, two, 7000), StringComparison.Ordinal);
        // a name under an allowed wildcard
        Assert.Contains(under, await Connect(docker, runnerContainer, under, 7000), StringComparison.Ordinal);
        // and an allowed address and port
        Assert.Contains(three, await Connect(docker, workspaceContainer, addresses[three], 7001), StringComparison.Ordinal);

        // a name off its list does not resolve: the other service's allowed name, a target no list names, a public name
        await Resolves(docker, runnerContainer, two, false);
        await Resolves(docker, runnerContainer, three, false);
        await Resolves(docker, runnerContainer, "example.com", false);
        await Resolves(docker, runnerContainer, "sub." + one, false);
        await Resolves(docker, runnerContainer, $"{prefix}.test", false);
        await Resolves(docker, workspaceContainer, under, false);
        await Resolves(docker, workspaceContainer, one, false);
        await Resolves(docker, runnerContainer, one, true);

        // an address off its list is dropped: an allowed name's address on another port, the other service's target by its address, an address
        // the list names on another port
        Assert.Equal("", await Connect(docker, runnerContainer, addresses[one], 7001));
        Assert.Equal("", await Connect(docker, runnerContainer, addresses[two], 7000));
        Assert.Equal("", await Connect(docker, workspaceContainer, addresses[one], 7000));
        Assert.Equal("", await Connect(docker, workspaceContainer, addresses[three], 7000));

        // the machine's own listener: reached at host.internal on the port the runner's list names, never on another port, never by its address,
        // and never by the workspace, whose list names none
        Assert.Contains("machine-allowed", await Connect(docker, runnerContainer, GatewayNetwork.MachineName, allowed), StringComparison.Ordinal);
        Assert.Equal("", await Connect(docker, runnerContainer, GatewayNetwork.MachineName, other));
        var machine = (await docker.InspectNetworkAsync(outside, Cancel))!["IPAM"]!["Config"]![0]!["Gateway"]!.GetValue<string>();
        Assert.Equal("", await Connect(docker, runnerContainer, machine, allowed));
        Assert.Equal("", await Connect(docker, workspaceContainer, GatewayNetwork.MachineName, allowed));

        // the port the runner publishes reaches it through the sidecar
        await docker.ExecAsync(runnerContainer, ["sh", "-c", $"setsid nc -lk -p {published} -e echo published-runner > /dev/null 2>&1 < /dev/null &"], Cancel);
        await Until(async () => (await ReadAsync(IPAddress.Loopback, published)).Contains("published-runner", StringComparison.Ordinal), "the runner's published port");
    }

    // a target on the outside network under its alias, answering its name on 7000 and 7001; returns its address there
    private async Task<string> TargetAsync(DockerApi docker, string network, string name)
    {
        var id = await docker.CreateAsync(new JsonObject
        {
            ["Image"] = ServiceHostDockerTests.Engine.BaseImage,
            ["Cmd"] = new JsonArray("sh", "-c", $"for p in 7000 7001; do nc -lk -p $p -e echo {name} & done; wait"),
            ["Labels"] = new JsonObject { [TargetLabel] = prefix },
            ["HostConfig"] = new JsonObject { ["NetworkMode"] = network },
            ["NetworkingConfig"] = new JsonObject
            {
                ["EndpointsConfig"] = new JsonObject { [network] = new JsonObject { ["Aliases"] = new JsonArray(name) } },
            },
        }, Cancel, name);
        await docker.StartAsync(id, Cancel);
        var inspected = await docker.InspectAsync(id, Cancel);
        return inspected["NetworkSettings"]!["Networks"]![network]!["IPAddress"]!.GetValue<string>();
    }

    // the capabilities a container's first process may ever hold (CapBnd of /proc/1/status), whatever the platform reports of its settings
    private static async Task<ulong> BoundingSetAsync(DockerApi docker, string container)
    {
        var (code, stdout, stderr) = await docker.ExecAsync(container, ["grep", "CapBnd", "/proc/1/status"], Cancel);
        Assert.True(code == 0, $"Reading the capabilities of {container} failed ({code}): {stdout} {stderr}");
        return ulong.Parse(stdout.Split(':')[1].Trim(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
    }

    // what the container reads from host:port within three seconds; empty when the connection was dropped or refused
    private static async Task<string> Connect(DockerApi docker, string container, string host, int port)
    {
        var (_, stdout, _) = await docker.ExecAsync(container, ["timeout", "5", "nc", "-w", "3", host, port.ToString(System.Globalization.CultureInfo.InvariantCulture)], Cancel);
        return stdout.Trim();
    }

    private static async Task Resolves(DockerApi docker, string container, string name, bool expected)
    {
        var (code, stdout, stderr) = await docker.ExecAsync(container, ["getent", "ahostsv4", name], Cancel);
        Assert.True(expected == (code == 0), $"In {container}, {name} {(code == 0 ? "resolved" : "did not resolve")}, and the test expected it {(expected ? "to" : "not to")}: {stdout} {stderr}");
    }

    // a listener on every address of the machine that writes its word to each connection; returns its port
    private int Listen(string word)
    {
        // held bound until the test ends, so nothing else can take its port meanwhile
        var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start();
        listeners.Add(listener);
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(word + "\n"));
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or IOException)
            {
                // the listener stopped at the end of the test
            }
        });
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<string> ReadAsync(IPAddress address, int port)
    {
        try
        {
            using var client = new TcpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            await client.ConnectAsync(address, port, timeout.Token);
            var buffer = new byte[256];
            var read = await client.GetStream().ReadAsync(buffer, timeout.Token);
            return Encoding.ASCII.GetString(buffer, 0, read);
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or IOException)
        {
            return "";
        }
    }

    private static string? GivenEgressImage => Environment.GetEnvironmentVariable("DBDATAKIT_TEST_EGRESS_IMAGE") is { Length: > 0 } image ? image : null;

    // the egress image built from this checkout, as CI's images job builds it (its packages from .apt-archives/images-egress when CI saved them),
    // with the platform's own command line
    private async Task<string> EgressImageAsync()
    {
        if (GivenEgressImage is { } given) return given;
        var repository = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repository, "DbDataKit.slnx")))
            repository = Path.GetDirectoryName(repository) ?? throw new InvalidOperationException($"No DbDataKit.slnx above {AppContext.BaseDirectory}.");
        var tag = $"{prefix}-egress:test";
        var (code, output) = await Docker(["build", "-q", "-f", Path.Combine(repository, "dist", "images", "Dockerfile.egress"), "-t", tag, repository], Cancel);
        Assert.True(code == 0, $"Building the egress image failed ({code}): {output}");
        return tag;
    }

    private static async Task<(int Code, string Output)> Docker(string[] arguments, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(ServiceHostDockerTests.Engine.Command) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["DOCKER_BUILDKIT"] = "1";
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(cancel);
        var stderr = process.StandardError.ReadToEndAsync(cancel);
        await process.WaitForExitAsync(cancel);
        return (process.ExitCode, await stdout + await stderr);
    }

    // the host's log lines, which a failure names: what the sidecar wrote when it refused its settings, among them
    private sealed class KeptLog : Microsoft.Extensions.Logging.ILogger
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> lines = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue($"{logLevel}: {formatter(state, exception)}{(exception is null ? "" : " " + exception.Message)}");

        public override string ToString() => string.Join('\n', lines);
    }

    private static async Task Until(Func<Task<bool>> condition, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        while (!await condition())
        {
            if (DateTime.UtcNow > until) Assert.Fail($"Waited 60 seconds for {what}.");
            await Task.Delay(500, Cancel);
        }
    }
}
