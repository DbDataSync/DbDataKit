using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Secrets.Store;

namespace DbDataKit.Sandbox;

/// <summary>
/// How a service in a container the host service started asks the host for sandboxed runs, through the container's endpoint (the variable
/// <c>DBDATAKIT_HOST_ENDPOINT</c>). The run's folder is a folder of the caller's own; the host copies what it holds into the run's volume before
/// the command starts, and the client copies what the run left there back into it once the command ended. A share is sent to the host once, and
/// the host keeps it for this service's runs only. A run whose request names a <see cref="SandboxRequest.Relay"/> reaches the socket of that name in
/// its folder through the relay in its container: the host carries each connection to <see cref="HostRunProtocol.CallerSocket"/> in this container,
/// where this client hands it to the socket in that run's folder.
/// Design: docs/host-service.md#sandboxed-runs
/// </summary>
/// <param name="endpoint">The host's endpoint in the container, <c>unix:&lt;path&gt;</c>.</param>
/// <param name="folder">The folder that holds the runs' folders on this side.</param>
/// <param name="callerSocket">Where the host carries the runs' connections in this container; <see cref="HostRunProtocol.CallerSocket"/> but in tests.</param>
public sealed class HostSandboxClient(string endpoint, string folder, string callerSocket = HostRunProtocol.CallerSocket) : ISandboxClient
{
    // one listener per socket in a process, however many clients the service makes; it knows each open run's folder and socket
    private static readonly ConcurrentDictionary<string, RunConnections> Listeners = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Name => "the host service";

    /// <inheritdoc />
    public string Program => HostRunProtocol.HostProgram;

    /// <summary>Null: the host service's ceilings are its fixed defaults, which no setting changes.</summary>
    public string? CeilingSettings => null;

    /// <inheritdoc />
    public string Address => HostApiProtocol.SocketPath(endpoint);

    /// <inheritdoc />
    public bool Relayed => true;

    /// <summary>The folder that holds the runs' folders on this side.</summary>
    public string Folder { get; } = Path.GetFullPath(folder);

    /// <inheritdoc />
    public async Task<SandboxLimits> LimitsAsync(CancellationToken cancel)
    {
        await using var stream = await ConnectAsync(cancel);
        var answer = await CallAsync(stream, new JsonObject { ["api"] = HostApiProtocol.Version, ["call"] = "limits" }, cancel);
        return answer["limits"] is JsonObject limits
            ? limits.Deserialize<SandboxLimits>(SandboxRequest.Json) ?? throw new SandboxRefusedException("The host service answered its limits with nothing.")
            : throw new SandboxRefusedException($"The host service did not answer its limits: {answer.ToJsonString()}");
    }

    /// <inheritdoc />
    public async Task<ISandboxRun> CreateRunAsync(SandboxRequest request, CancellationToken cancel)
    {
        var stream = await ConnectAsync(cancel);
        try
        {
            var asked = JsonSerializer.SerializeToNode(request, SandboxRequest.Json)!.AsObject();
            var answer = await CallAsync(stream, new JsonObject { ["api"] = HostApiProtocol.Version, ["call"] = "run", ["request"] = asked }, cancel);
            var id = answer["run"] is JsonValue v && v.TryGetValue<string>(out var s) && IsId(s) ? s
                : throw new SandboxRefusedException($"The host service answered the run with {answer.ToJsonString()}.");
            var local = Path.Combine(Folder, id);
            Directory.CreateDirectory(Folder);
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(local);
            else Directory.CreateDirectory(local, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            RunConnections? listener = null;
            if (request.Relay is { } relay)
            {
                listener = Listeners.GetOrAdd(callerSocket, path => new RunConnections(path));
                listener.Add(id, Path.Combine(local, relay));
            }
            return new HostRun(id, local, request.Relay, stream, listener);
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<SandboxUnshareAnswer> UnshareAsync(string path, CancellationToken cancel)
    {
        await using var stream = await ConnectAsync(cancel);
        var answer = await CallAsync(stream, new JsonObject { ["api"] = HostApiProtocol.Version, ["call"] = "unshare", ["path"] = path }, cancel);
        return SandboxUnshareAnswer.From(answer) ?? throw new SandboxRefusedException($"The host service answered the removal of {path} with {answer.ToJsonString()}.");
    }

    /// <inheritdoc />
    public async Task<string?> ShareOnceAsync(string path, Action<string> fill, CancellationToken cancel)
    {
        await using var stream = await ConnectAsync(cancel);
        var answer = await CallAsync(stream, new JsonObject { ["api"] = HostApiProtocol.Version, ["call"] = "share", ["path"] = path }, cancel);
        if (answer["shared"] is not null) return null;
        if (answer["send"] is null) throw new SandboxRefusedException($"The host service answered the share of {path} with {answer.ToJsonString()}.");
        var staging = Directory.CreateTempSubdirectory("dbdatakit-share-").FullName;
        try
        {
            fill(staging);
            await HostRunProtocol.WriteFolderAsync(staging, stream, [], cancel);
            var sealedAnswer = await ReadAnswerAsync(stream, cancel);
            if (sealedAnswer["shared"] is null) throw new SandboxRefusedException($"The host service answered the share of {path} with {sealedAnswer.ToJsonString()}.");
            return null;
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* recovery: a temporary copy; the failure on its way out matters more */ }
        }
    }

    private async Task<Stream> ConnectAsync(CancellationToken cancel)
    {
        var path = Address;
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancel);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch (SocketException e)
        {
            socket.Dispose();
            throw new SandboxUnavailableException($"The host service's endpoint {endpoint} does not answer: {e.Message}", e);
        }
    }

    // sends a request in the version the host answers and reads its answer; a refusal throws. A host of the release before refuses this build's
    // version and keeps the connection open, so the request is sent again on it in the previous version.
    private async Task<JsonObject> CallAsync(Stream stream, JsonObject request, CancellationToken cancel)
    {
        var path = Address;
        var version = HostApiProtocol.VersionFor(path);
        request["api"] = version;
        await HostRunProtocol.WriteLineAsync(stream, request, cancel);
        var line = await HostRunProtocol.ReadLineAsync(stream, HostRunProtocol.MaxAnswerLine, cancel)
            ?? throw new SandboxRefusedException("The host service closed the connection without an answer.");
        if (JsonNode.Parse(line) is JsonObject refused && HostApiProtocol.OlderVersion(refused, version) is { } older)
        {
            HostApiProtocol.Remember(path, older);
            request["api"] = older;
            await HostRunProtocol.WriteLineAsync(stream, request, cancel);
            return await ReadAnswerAsync(stream, cancel);
        }
        return Check(line);
    }

    internal static async Task<JsonObject> ReadAnswerAsync(Stream stream, CancellationToken cancel)
    {
        var line = await HostRunProtocol.ReadLineAsync(stream, HostRunProtocol.MaxAnswerLine, cancel)
            ?? throw new SandboxRefusedException("The host service closed the connection without an answer.");
        return Check(line);
    }

    // an answer line as an object; an answer that says no throws
    private static JsonObject Check(string line)
    {
        var answer = JsonNode.Parse(line) as JsonObject ?? throw new InvalidDataException("The host service answered with JSON that is not an object.");
        if (answer["unavailable"] is JsonValue unavailable) throw new SandboxUnavailableException(unavailable.GetValue<string>());
        if (answer["error"] is JsonValue error) throw new SandboxRefusedException(error.GetValue<string>());
        return answer;
    }

    // the host's ids are lower-case hexadecimal; anything else is not used as a folder's name
    private static bool IsId(string id) => id.Length is > 0 and <= 64 && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private sealed class HostRun(string id, string folder, string? relay, Stream stream, RunConnections? listener) : ISandboxRun
    {
        private bool started;
        private bool disposed;

        public string Id => id;

        public string Folder => folder;

        public async Task<SandboxResult> StartAsync(CancellationToken cancel)
        {
            if (started) throw new InvalidOperationException($"The run {id} was started already; a run starts once.");
            started = true;
            await HostRunProtocol.WriteLineAsync(stream, new JsonObject { ["start"] = true }, cancel);
            await HostRunProtocol.WriteFolderAsync(folder, stream, relay is null ? [] : [relay], cancel);
            var line = await HostRunProtocol.ReadLineAsync(stream, HostRunProtocol.MaxAnswerLine, cancel)
                ?? throw new IOException($"The host service closed the run {id} before it ended.");
            var result = JsonSerializer.Deserialize<SandboxResult>(line, SandboxRequest.Json) ?? throw new InvalidDataException("The host service answered the run with nothing.");
            if (result.Refused is null && result.Unavailable is null && result.Failure is null && !result.TimedOut)
            {
                // the run's outputs: what it left in its volume, copied back into this folder
                await HostRunProtocol.WriteLineAsync(stream, new JsonObject { ["outputs"] = true }, cancel);
                await HostRunProtocol.ExtractAsync(stream, folder, cancel);
            }
            return result;
        }

        public async ValueTask DisposeAsync()
        {
            if (disposed) return;
            disposed = true;
            listener?.Remove(id);
            // closing the connection ends the run: the host stops its container and removes its volume
            await stream.DisposeAsync();
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // a file the service still holds open stays until the service's temporary files are cleaned
            }
        }
    }

    /// <summary>
    /// The listener on <see cref="HostRunProtocol.CallerSocket"/>: each connection the host carries from a run starts with a line naming the run,
    /// and is then joined to the socket the caller listens on in that run's folder. A connection for a run that is not open here is closed.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "One listener per socket path for the life of the process, kept in Listeners; the process's end closes it.")]
    private sealed class RunConnections
    {
        private readonly ConcurrentDictionary<string, string> runs = new(StringComparer.Ordinal);
        private readonly Socket listener;

        public RunConnections(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path)) File.Delete(path);
            listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen(64);
            _ = Task.Run(AcceptAsync);
        }

        public void Add(string id, string socket) => runs[id] = socket;

        public void Remove(string id) => runs.TryRemove(id, out _);

        private async Task AcceptAsync()
        {
            while (true)
            {
                Socket client;
                try
                {
                    client = await listener.AcceptAsync();
                }
                catch (Exception e) when (e is SocketException or ObjectDisposedException)
                {
                    return;
                }
                _ = Task.Run(() => JoinAsync(client));
            }
        }

        private async Task JoinAsync(Socket client)
        {
            await using var from = new NetworkStream(client, ownsSocket: true);
            try
            {
                var line = await HostRunProtocol.ReadLineAsync(from, 1024, CancellationToken.None);
                var id = line is null ? null : (JsonNode.Parse(line) as JsonObject)?["run"]?.GetValue<string>();
                if (id is null || !runs.TryGetValue(id, out var target)) return;
                using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(target));
                await using var to = new NetworkStream(socket, ownsSocket: false);
                // each way ends on its own, so a side that has said all it has still reads the other's answer
                await Task.WhenAll(CopyThenCloseAsync(from, to, socket), CopyThenCloseAsync(to, from, client));
            }
            catch (Exception e) when (e is IOException or SocketException or InvalidDataException or JsonException or InvalidOperationException or ObjectDisposedException)
            {
                // a connection that cannot be joined is closed; the run sees it closed
            }
        }

        private static async Task CopyThenCloseAsync(Stream from, Stream to, Socket toSocket)
        {
            await from.CopyToAsync(to);
            try
            {
                toSocket.Shutdown(SocketShutdown.Send);
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                // the other side closed first
            }
        }
    }
}
