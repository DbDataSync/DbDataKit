using DbDataKit.Sandbox;
using DbDataKit.Sandbox.Relay;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Host;

/// <summary>
/// The host API's endpoint in each service container: a Unix socket inside the container (<see cref="SocketPath"/>), served by a relay process the
/// host starts in the running container (<c>dotnet /host/relay/dbdatakit-relay.dll</c>, from the host's own relay folder mounted read-only). The relay
/// carries every connection made to the socket over its standard input and output (the framing of <see cref="RelayChannel"/>), and the host answers
/// each one as the service whose container that relay runs in (<see cref="HostApi"/>). The relay and the host are of one release, so each speaks one
/// version of the framing, which the relay names in its Ready frame. A relay ends with its container or when the host stops; the host starts a new
/// one when it next finds the container running without one.
/// Design: docs/host-service.md#the-host-api
/// </summary>
public sealed class HostEndpoints : IAsyncDisposable
{
    /// <summary>Where the host's relay folder is mounted, read-only, in every service container.</summary>
    public const string RelayMount = "/host/relay";

    /// <summary>
    /// The bind of the relay folder into a container: read-only, and with <c>z</c>, which on a machine that enforces SELinux gives the folder the label
    /// every container may read (shared by all of them); the platform ignores it where SELinux is off.
    /// Design: docs/host-service.md#selinux
    /// </summary>
    public static string RelayBind(string relayFolder) => $"{relayFolder}:{RelayMount}:ro,z";

    /// <summary>The relay program in the relay folder.</summary>
    public const string RelayProgram = "dbdatakit-relay.dll";

    /// <summary>The endpoint's socket inside each service container, on its in-memory <c>/tmp</c>.</summary>
    public const string SocketPath = "/tmp/dbdatakit-host/host.sock";

    /// <summary>The endpoint as the host names it to the service, in <c>DBDATAKIT_HOST_ENDPOINT</c>.</summary>
    public const string Endpoint = "unix:" + SocketPath;

    private readonly HostApi api;
    private readonly IContainerProcesses processes;
    private readonly ILogger log;
    private readonly TimeSpan readyWait;
    private readonly Dictionary<string, Relay> relays = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim gate = new(1, 1);

    /// <param name="relayFolder">The host's folder that holds <see cref="RelayProgram"/>, mounted at <see cref="RelayMount"/>.</param>
    /// <param name="api">Answers the connections each relay carries.</param>
    /// <param name="processes">Starts the relay in a container.</param>
    /// <param name="log">Where the endpoints' starts and ends are written.</param>
    /// <param name="readyWait">How long a relay may take to listen; 30 seconds by default.</param>
    public HostEndpoints(string relayFolder, HostApi api, IContainerProcesses processes, ILogger? log = null, TimeSpan? readyWait = null)
    {
        RelayFolder = Path.GetFullPath(relayFolder);
        this.api = api;
        this.processes = processes;
        this.log = log ?? NullLogger.Instance;
        this.readyWait = readyWait ?? TimeSpan.FromSeconds(30);
    }

    /// <summary>The host's relay folder.</summary>
    public string RelayFolder { get; }

    /// <summary>Why the relay folder cannot serve the containers, or null when it holds the relay program.</summary>
    public string? Check() =>
        File.Exists(Path.Combine(RelayFolder, RelayProgram)) ? null
            : $"The host's relay folder {RelayFolder} has no {RelayProgram}; the host gives each container its endpoint through it. Install the host service's release again, which puts the folder `relay` beside the program.";

    /// <summary>Whether the endpoint of <paramref name="service"/> is served in the container <paramref name="container"/> now.</summary>
    public bool IsOpen(string service, string container)
    {
        gate.Wait();
        try
        {
            return relays.TryGetValue(service, out var relay) && relay.Container == container && !relay.Ended;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Serves the endpoint of <paramref name="service"/> in its running container <paramref name="container"/>: a relay that runs there is kept, and
    /// otherwise one is started and waited for until it listens. Returns null once it listens, or why it does not.
    /// </summary>
    public async Task<string?> EnsureAsync(string service, string container, CancellationToken cancel)
    {
        await gate.WaitAsync(cancel);
        try
        {
            if (relays.TryGetValue(service, out var old))
            {
                if (old.Container == container && !old.Ended) return null;
                relays.Remove(service);
                await old.DisposeAsync();
            }
            var started = await StartAsync(service, container, cancel);
            if (started.Problem is not null) return started.Problem;
            relays[service] = started.Relay!;
            log.LogInformation("The host serves the {Service}'s endpoint in its container.", service);
            return null;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Stops serving the endpoint of <paramref name="service"/>: its relay is ended, so <see cref="EnsureAsync"/> starts a new one (after the host restarts its container).</summary>
    public async Task CloseAsync(string service, CancellationToken cancel)
    {
        await gate.WaitAsync(cancel);
        try
        {
            if (!relays.Remove(service, out var old)) return;
            await old.DisposeAsync();
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// The socket in the container of <paramref name="service"/> that the connections the host opens (<see cref="OpenAsync"/>) go to, or null for a
    /// container the host opens none into: where the Runner's and the Workspace's runs' connections arrive, and where the signer answers.
    /// </summary>
    public static string? TargetOf(string service) =>
        HostRuns.Callers.Contains(service) ? HostRunProtocol.CallerSocket
        : service == HostSigner.Service ? HostSigner.SocketPath
        : null;

    private async Task<(Relay? Relay, string? Problem)> StartAsync(string service, string container, CancellationToken cancel)
    {
        IContainerProcess process;
        try
        {
            string[] command = TargetOf(service) is { } target
                ? ["dotnet", $"{RelayMount}/{RelayProgram}", SocketPath, target]
                : ["dotnet", $"{RelayMount}/{RelayProgram}", SocketPath];
            process = await processes.StartAsync(container, command, cancel);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.Net.Sockets.SocketException or HttpRequestException)
        {
            // recovery: the endpoint is not served, and the problem goes back to the caller
            log.LogError(e, "The host could not start the {Service}'s relay.", service);
            return (null, $"the host could not start the relay in the {service}'s container: {e.Message}");
        }
        var channel = new RelayChannel(process.Output, process.Input, RelayEnd.Starter, _ => Task.FromResult(api.Accept(service)));
        var reading = channel.Start();
        var relay = new Relay(container, process, channel, reading);
        try
        {
            await channel.Ready.WaitAsync(readyWait, cancel);
        }
        catch (Exception e) when (e is TimeoutException or IOException)
        {
            // recovery: the endpoint is not served, and the problem goes back to the caller
            await relay.DisposeAsync();
            var why = e is TimeoutException ? $"did not listen within {readyWait.TotalSeconds:0} seconds" : e.Message;
            var problem = $"the relay in the {service}'s container {why}; the image needs dotnet to run it. The relay wrote: {process.Errors.Trim()}";
            log.LogError("The host does not serve the {Service}'s endpoint: {Problem}", service, problem);
            return (null, problem);
        }
        _ = reading.ContinueWith(_ =>
        {
            if (!relay.Disposed)
                log.LogWarning("The {Service}'s relay ended ({Why}); the host starts it again once the container runs.", service, channel.Broken ?? "its container or its process ended");
        }, TaskScheduler.Default);
        return (relay, null);
    }

    /// <summary>
    /// Opens a connection into the container of <paramref name="service"/>, through its relay, to its <see cref="TargetOf"/> socket there: how a run's
    /// connection reaches the service that asked for the run, and the console's calls reach the signer. Throws <see cref="IOException"/> when the
    /// service's endpoint is not served.
    /// </summary>
    public async Task<Stream> OpenAsync(string service, CancellationToken cancel)
    {
        Relay? relay;
        await gate.WaitAsync(cancel);
        try
        {
            relay = relays.GetValueOrDefault(service);
        }
        finally
        {
            gate.Release();
        }
        if (relay is null || relay.Ended) throw new IOException($"The host does not serve the {service}'s endpoint now, so no connection reaches its container.");
        var (mine, theirs) = PipeEnd.Pair();
        await relay.Channel.AddAsync(theirs, cancel);
        return mine;
    }

    /// <summary>Ends every relay; the containers keep running, and a host that starts again starts their relays again.</summary>
    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync();
        try
        {
            foreach (var relay in relays.Values) await relay.DisposeAsync();
            relays.Clear();
        }
        finally
        {
            gate.Release();
        }
    }

    private sealed class Relay(string container, IContainerProcess process, RelayChannel channel, Task reading) : IAsyncDisposable
    {
        public string Container => container;

        public RelayChannel Channel => channel;

        public bool Ended => reading.IsCompleted;

        public bool Disposed { get; private set; }

        public async ValueTask DisposeAsync()
        {
            if (Disposed) return;
            Disposed = true;
            // closing the relay's input ends the relay, and the connections it carried with it; the channel stops writing into that input first
            await channel.EndWritingAsync();
            await process.Input.DisposeAsync();
            await channel.DisposeAsync();
            await process.DisposeAsync();
        }
    }
}
