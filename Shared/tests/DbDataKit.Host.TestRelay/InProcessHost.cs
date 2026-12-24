using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using DbDataKit.Host;
using DbDataKit.Sandbox;

namespace DbDataKit.Testing.Host;

/// <summary>
/// The host service's sandboxed runs, for a test of a service that asks for them as it would in its container: the host API listens on a socket in
/// the test's folder and answers every connection as the container of one service, and the runs start in Docker from a runtime image made as
/// <c>dist/images/Dockerfile.runtime</c> makes it, with the test relay from <c>relay/</c> beside the tests as their first process. Where the host
/// carries a run's connections through the service's relay into its container, this host opens them straight to the caller's socket in the test's
/// folder. Compiled into each test project that imports <c>relay-beside.targets</c>.
/// </summary>
internal sealed class InProcessHost : IAsyncDisposable
{
    private readonly DockerApi docker;
    private readonly Socket listener;
    private readonly CancellationTokenSource stop = new();
    private readonly Task serving;
    private readonly HostApi api;

    /// <param name="containerRuntime">The platform's runtime of the runs: <c>runc</c>, or <c>runsc</c> as the host chooses it where gVisor is registered (<see cref="HostRuns.ContainerRuntimeAsync"/>).</param>
    public InProcessHost(DockerApi docker, string image, string folder, string service, string containerRuntime = SandboxLauncherSettings.RuncRuntime)
    {
        this.docker = docker;
        Prefix = "dbdatakit-test-" + Guid.NewGuid().ToString("N")[..8];
        var socket = Path.Combine(folder, "host.sock");
        Endpoint = "unix:" + socket;
        CallerSocket = Path.Combine(folder, "runs.sock");
        Runs = new HostRuns(Prefix, image, Path.Combine(AppContext.BaseDirectory, "relay"), docker, new DockerContainerProcesses(docker.SocketPath), OpenIntoCallerAsync)
        {
            ContainerRuntime = containerRuntime,
        };
        var api = new HostApi(_ => new byte[32]) { Runs = Runs, Stopping = stop.Token };
        this.api = api;
        listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(socket));
        listener.Listen();
        serving = ServeAsync(api, service);
    }

    /// <summary>The containers and volumes of this host carry the label <c>dbdatakit.host</c> with this value.</summary>
    public string Prefix { get; }

    /// <summary>The endpoint a service is given, as <c>DBDATAKIT_HOST_ENDPOINT</c> names it.</summary>
    public string Endpoint { get; }

    /// <summary>The socket the service's runs' connections arrive on.</summary>
    public string CallerSocket { get; }

    public HostRuns Runs { get; }

    /// <summary>Asks the host one call as the container of <paramref name="service"/> would, and returns its answer: another service's container on the same host.</summary>
    public async Task<JsonObject> AskAsAsync(string service, JsonObject call, CancellationToken cancel)
    {
        await using var connection = api.Accept(service);
        await HostRunProtocol.WriteLineAsync(connection, call, cancel);
        var line = await HostRunProtocol.ReadLineAsync(connection, HostRunProtocol.MaxAnswerLine, cancel) ?? throw new IOException("the host closed the connection without an answer");
        return (JsonObject)JsonNode.Parse(line)!;
    }

    /// <summary>The service's client of the host's runs, keeping its run folders in <paramref name="folder"/>.</summary>
    public HostSandboxClient Client(string folder) => new(Endpoint, folder, CallerSocket);

    /// <summary>
    /// The runtime image of the runs, by its id: <paramref name="baseImage"/> with <c>/work</c> owned by 65534, which is its <c>USER</c>. Remove it
    /// with <see cref="RemoveImageAsync"/>.
    /// </summary>
    public static async Task<string> RuntimeImageAsync(DockerApi docker, string baseImage, CancellationToken cancel)
    {
        var maker = await docker.CreateAsync(new JsonObject
        {
            ["Image"] = baseImage,
            ["User"] = "0",
            ["Cmd"] = new JsonArray("sh", "-c", "install -d -o 65534 -g 65534 -m 0700 /work"),
        }, cancel);
        try
        {
            await docker.StartAsync(maker, cancel);
            var made = await docker.WaitAsync(maker, cancel);
            if (made != 0) throw new InvalidOperationException($"making /work in {baseImage} ended with {made}");
            using var http = Http(docker);
            var config = new JsonObject { ["User"] = "65534:65534", ["Labels"] = new JsonObject { ["dbdatakit.test.mark"] = Guid.NewGuid().ToString("N") } };
            using var committed = await http.PostAsJsonAsync($"commit?container={maker}", config, cancel);
            var body = await committed.Content.ReadAsStringAsync(cancel);
            if (!committed.IsSuccessStatusCode) throw new InvalidOperationException($"committing the runtime image failed: {body}");
            return JsonNode.Parse(body)!["Id"]!.GetValue<string>();
        }
        finally
        {
            await docker.RemoveAsync(maker, CancellationToken.None);
        }
    }

    public static async Task RemoveImageAsync(DockerApi docker, string image)
    {
        using var http = Http(docker);
        using (await http.DeleteAsync($"images/{image}?force=true")) { }
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        listener.Dispose();
        await serving;
        stop.Dispose();
        // a run the test left open is removed with its volume, and so are the shares
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        foreach (var id in await docker.ListAsync($"{ServiceContainerSpec.HostLabel}={Prefix}", timeout.Token))
            try { await docker.RemoveAsync(id, timeout.Token); } catch (InvalidOperationException) { /* the host is removing it already */ }
        for (var tries = 0; tries < 40; tries++)
        {
            var volumes = await docker.ListVolumesAsync($"{ServiceContainerSpec.HostLabel}={Prefix}", timeout.Token);
            if (volumes.Count == 0) break;
            foreach (var volume in volumes)
                try { await docker.RemoveVolumeAsync(volume, timeout.Token); } catch (InvalidOperationException) { /* in use until its container goes */ }
            await Task.Delay(250, timeout.Token);
        }
    }

    // each connection to the host's socket, served as the service's container; the relay's channel carries the same bytes in a container
    private async Task ServeAsync(HostApi api, string service)
    {
        var connections = new List<Task>();
        try
        {
            while (true)
            {
                var connection = await listener.AcceptAsync(stop.Token);
                connections.Add(JoinAsync(connection, api.Accept(service)));
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // the host stops
        }
        await Task.WhenAll(connections);
    }

    private static async Task JoinAsync(Socket connection, Stream host)
    {
        await using var network = new NetworkStream(connection, ownsSocket: true);
        await using var _ = host;
        try
        {
            await Task.WhenAny(network.CopyToAsync(host), host.CopyToAsync(network));
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException)
        {
            // either end closed
        }
    }

    private async Task<Stream> OpenIntoCallerAsync(string service, CancellationToken cancel)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(CallerSocket), cancel);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static HttpClient Http(DockerApi docker) => new(new SocketsHttpHandler
    {
        ConnectCallback = async (_, token) =>
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(docker.SocketPath), token);
            return new NetworkStream(socket, ownsSocket: true);
        },
    }) { BaseAddress = new Uri("http://docker/v1.44/") };
}
