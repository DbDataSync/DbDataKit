using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Sandbox;

/// <summary>
/// What the Runner and the Workspace call the sandbox launcher with. A run is a handle that keeps a connection to the launcher open for the run's
/// life:
/// <code>
/// await using var run = await sandbox.CreateRunAsync(request, cancel);
/// File.WriteAllText(Path.Combine(run.Folder, "input.json"), input);    // the inputs, before the start
/// var result = await run.StartAsync(cancel);
/// var output = File.ReadAllText(Path.Combine(run.Folder, "out.json"));  // the outputs, before the run is disposed
/// </code>
/// Disposing the run, or the caller's death, closes the connection, and the launcher then deletes the run's folder. A service on the host and a
/// service in a container with the launcher's socket and folder mounted call it the same way.
/// </summary>
/// <param name="socketPath">The launcher's socket, as this caller sees it.</param>
/// <param name="root">The launcher's root folder, as this caller sees it (the host's folder, or where it is mounted in the caller's container).</param>
public sealed class SandboxClient(string socketPath, string root)
{
    /// <summary>The launcher's socket.</summary>
    public string SocketPath { get; } = socketPath;

    /// <summary>The launcher's root folder as this caller sees it.</summary>
    public string Root { get; } = root;

    /// <summary>
    /// Opens a run. Throws <see cref="SandboxUnavailableException"/> when no launcher answers or the launcher has no container platform (the
    /// service's <c>sandbox.missing</c> then decides), and <see cref="SandboxRefusedException"/> when the launcher refuses the request or fails it.
    /// </summary>
    public async Task<SandboxRun> CreateRunAsync(SandboxRequest request, CancellationToken cancel)
    {
        if (!File.Exists(SocketPath))
            throw new SandboxUnavailableException($"No sandbox launcher answers on {SocketPath}: the socket is not there.");
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(SocketPath), cancel);
        }
        catch (SocketException e)
        {
            socket.Dispose();
            throw new SandboxUnavailableException($"No sandbox launcher answers on {SocketPath}: {e.Message}", e);
        }
        var stream = new NetworkStream(socket, ownsSocket: true);
        try
        {
            await SandboxProtocol.WriteAsync(stream, request, cancel);
            var reader = new SandboxProtocol.LineReader(stream, int.MaxValue);
            var line = await reader.ReadAsync(cancel)
                ?? throw new SandboxRefusedException($"The sandbox launcher on {SocketPath} closed the run without an answer.");
            if (JsonNode.Parse(line) is JsonObject { Count: 1 } opened && opened["id"]?.GetValue<string>() is { } id)
                return new SandboxRun(id, Path.Combine(Root, "runs", id), stream, reader);
            var answer = Parse(line);
            if (answer.Unavailable is { } unavailable) throw new SandboxUnavailableException(unavailable);
            throw new SandboxRefusedException(answer.Refused ?? answer.Failure ?? line);
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Opens a run, starts it and closes it: for a run that needs no inputs and no files back. A run that could not open comes back as a result
    /// whose <see cref="SandboxResult.Unavailable"/> or <see cref="SandboxResult.Refused"/> says why.
    /// </summary>
    public async Task<SandboxResult> RunAsync(SandboxRequest request, CancellationToken cancel)
    {
        SandboxRun run;
        try
        {
            run = await CreateRunAsync(request, cancel);
        }
        catch (SandboxUnavailableException e)
        {
            return SandboxResult.NoPlatform(e.Message);
        }
        catch (SandboxRefusedException e)
        {
            return SandboxResult.Refuse(e.Message);
        }
        await using (run) return await run.StartAsync(cancel);
    }

    internal static SandboxResult Parse(string line) =>
        JsonSerializer.Deserialize<SandboxResult>(line, SandboxRequest.Json) ?? throw new InvalidDataException("The sandbox launcher answered with nothing.");
}

/// <summary>An open run on the launcher: its id, its folder as the caller sees it, and the connection that keeps it open.</summary>
public sealed class SandboxRun : IAsyncDisposable
{
    private readonly NetworkStream stream;
    private readonly SandboxProtocol.LineReader reader;

    internal SandboxRun(string id, string folder, NetworkStream stream, SandboxProtocol.LineReader reader)
    {
        Id = id;
        Folder = folder;
        this.stream = stream;
        this.reader = reader;
    }

    /// <summary>The launcher's id of the run.</summary>
    public string Id { get; }

    /// <summary>The run's folder, bound at <c>/work</c> in its container: the caller writes the inputs here before the start and reads the outputs after.</summary>
    public string Folder { get; }

    /// <summary>Starts the run and waits for its end; a run starts once.</summary>
    public async Task<SandboxResult> StartAsync(CancellationToken cancel)
    {
        await SandboxProtocol.WriteAsync(stream, new JsonObject { ["start"] = true }, cancel);
        var line = await reader.ReadAsync(cancel) ?? throw new IOException($"The sandbox launcher closed the run {Id} before it ended.");
        return SandboxClient.Parse(line);
    }

    /// <summary>Closes the run: the launcher stops its container if it still runs and deletes its folder.</summary>
    public ValueTask DisposeAsync() => stream.DisposeAsync();
}

/// <summary>No sandbox launcher answers, or it has no container platform: the service's <c>sandbox.missing</c> decides what happens.</summary>
public sealed class SandboxUnavailableException : Exception
{
    public SandboxUnavailableException(string message) : base(message) { }

    public SandboxUnavailableException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>The launcher refused the request (the message names the field or the folder) or failed it.</summary>
public sealed class SandboxRefusedException(string message) : Exception(message);
