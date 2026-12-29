using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Principal;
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
/// <param name="socketPath">The launcher's socket, as this caller sees it; on Windows its named pipe, <c>\\.\pipe\dbdatakit-sandbox</c>.</param>
/// <param name="root">The launcher's root folder, as this caller sees it (the host's folder, or where it is mounted in the caller's container).</param>
public sealed class SandboxClient(string socketPath, string root) : ISandboxClient
{
    /// <summary>The launcher's socket.</summary>
    public string SocketPath { get; } = socketPath;

    /// <summary>The launcher's root folder as this caller sees it.</summary>
    public string Root { get; } = root;

    /// <inheritdoc />
    public string Name => "the sandbox launcher";

    /// <inheritdoc />
    public string Program => SandboxInstall.ProgramName;

    /// <inheritdoc />
    public string? CeilingSettings => DbDataKit.Hosting.Startup.ServicePaths.FileIn(SandboxSettingsFile.FileName, DbDataKit.Hosting.Startup.ServiceFolder.Settings, DbDataKit.Hosting.Startup.ServicePaths.SandboxLauncher, DbDataKit.Hosting.Startup.ServicePaths.ThisMachine);

    /// <inheritdoc />
    public string Address => SocketPath;

    /// <summary>On Windows a run reaches its caller's socket through the launcher's relay; on Linux it reaches the socket in its folder itself.</summary>
    public bool Relayed => OperatingSystem.IsWindows();

    async Task<ISandboxRun> ISandboxClient.CreateRunAsync(SandboxRequest request, CancellationToken cancel) => await CreateRunAsync(request, cancel);

    async Task<string?> ISandboxClient.ShareOnceAsync(string path, Action<string> fill, CancellationToken cancel) => await ShareOnceAsync(path, fill, cancel);

    /// <summary>The prefix that marks <see cref="SocketPath"/> as a named pipe on Windows.</summary>
    public const string PipePrefix = @"\\.\pipe\";

    /// <summary>How long the client waits for a named pipe to accept the connection before it says no launcher answers.</summary>
    public TimeSpan PipeConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Opens a run. Throws <see cref="SandboxUnavailableException"/> when no launcher answers or the launcher has no container platform (the
    /// service's <c>sandbox.missing</c> then decides), and <see cref="SandboxRefusedException"/> when the launcher refuses the request or fails it.
    /// </summary>
    public async Task<SandboxRun> CreateRunAsync(SandboxRequest request, CancellationToken cancel)
    {
        var (stream, reader, id) = await OpenAsync(request, cancel);
        return new SandboxRun(id, Path.Combine(Root, "runs", id), stream, reader);
    }

    private async Task<(Stream Stream, SandboxProtocol.LineReader Reader, string Id)> OpenAsync(object first, CancellationToken cancel)
    {
        var (stream, reader) = await ConnectAsync(first, cancel);
        try
        {
            var line = await reader.ReadAsync(cancel)
                ?? throw new SandboxRefusedException($"The sandbox launcher on {SocketPath} closed the connection without an answer.");
            if (JsonNode.Parse(line) is JsonObject { Count: 1 } opened && opened["id"]?.GetValue<string>() is { } id)
                return (stream, reader, id);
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

    // connects to the launcher and sends the first message
    private async Task<(Stream Stream, SandboxProtocol.LineReader Reader)> ConnectAsync(object first, CancellationToken cancel)
    {
        if (SocketPath.StartsWith(PipePrefix, StringComparison.OrdinalIgnoreCase)) return await ConnectPipeAsync(first, cancel);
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
            await SandboxProtocol.WriteAsync(stream, first, cancel);
            return (stream, new SandboxProtocol.LineReader(stream, int.MaxValue));
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    // On Windows: the launcher reads the caller's account from the pipe at identification level, so it can tell who the caller is and cannot act as it.
    private async Task<(Stream Stream, SandboxProtocol.LineReader Reader)> ConnectPipeAsync(object first, CancellationToken cancel)
    {
        var pipe = new NamedPipeClientStream(".", SocketPath[PipePrefix.Length..], PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try
        {
            await pipe.ConnectAsync(PipeConnectTimeout, cancel);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            await pipe.DisposeAsync();
            throw new SandboxUnavailableException($"No sandbox launcher answers on {SocketPath}: {e.Message}", e);
        }
        try
        {
            await SandboxProtocol.WriteAsync(pipe, first, cancel);
            return (pipe, new SandboxProtocol.LineReader(pipe, int.MaxValue));
        }
        catch
        {
            await pipe.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// The launcher's ceilings of a request. Throws <see cref="SandboxUnavailableException"/> when no launcher answers, and
    /// <see cref="SandboxRefusedException"/> when it does not answer the question (a launcher of a release before the question was added).
    /// </summary>
    public async Task<SandboxLimits> LimitsAsync(CancellationToken cancel)
    {
        var (stream, reader) = await ConnectAsync(new JsonObject { ["limits"] = true }, cancel);
        await using (stream)
        {
            var line = await reader.ReadAsync(cancel)
                ?? throw new SandboxRefusedException($"The sandbox launcher on {SocketPath} closed the connection without an answer.");
            if (JsonNode.Parse(line) is JsonObject { Count: 1 } answer && answer["limits"] is JsonObject limits)
                return limits.Deserialize<SandboxLimits>(SandboxRequest.Json)
                    ?? throw new SandboxRefusedException($"The sandbox launcher on {SocketPath} answered its limits with nothing.");
            var refused = Parse(line);
            if (refused.Unavailable is { } unavailable) throw new SandboxUnavailableException(unavailable);
            throw new SandboxRefusedException(refused.Refused ?? refused.Failure ?? line);
        }
    }

    /// <inheritdoc cref="ISandboxClient.UnshareAsync"/>
    public async Task<SandboxUnshareAnswer> UnshareAsync(string path, CancellationToken cancel)
    {
        var (stream, reader) = await ConnectAsync(new JsonObject { ["unshare"] = path }, cancel);
        await using (stream)
        {
            var line = await reader.ReadAsync(cancel)
                ?? throw new SandboxRefusedException($"The sandbox launcher on {SocketPath} closed the connection without an answer.");
            if (SandboxUnshareAnswer.From(JsonNode.Parse(line)) is { } done) return done;
            var answer = Parse(line);
            if (answer.Unavailable is { } unavailable) throw new SandboxUnavailableException(unavailable);
            throw new SandboxRefusedException(answer.Refused ?? answer.Failure ?? line);
        }
    }

    /// <summary>
    /// Opens a share of <paramref name="path"/> under the launcher's <c>shared</c> folder: the caller writes the files into
    /// <see cref="SandboxShareHandle.Folder"/>, then seals it, and runs may name the path in <see cref="SandboxRequest.ReadOnly"/>. Throws as
    /// <see cref="CreateRunAsync"/> does.
    /// </summary>
    public async Task<SandboxShareHandle> CreateShareAsync(string path, CancellationToken cancel)
    {
        var (stream, reader, id) = await OpenAsync(new JsonObject { ["share"] = path }, cancel);
        return new SandboxShareHandle(id, Path.Combine(Root, "runs", id), path, stream, reader);
    }

    /// <summary>
    /// Shares <paramref name="fill"/>'s files under <paramref name="path"/> once, and returns the shared folder as this caller sees it: a path that is shared already is used as it is, since a shared folder never
    /// changes. Two callers that share the same path at once both end with it shared. A caller that names its share by a hash of what it holds checks the shared copy before a run uses it, since another account
    /// the launcher serves may have shared the path first.
    /// </summary>
    public async Task<string> ShareOnceAsync(string path, Action<string> fill, CancellationToken cancel)
    {
        var shared = System.IO.Path.Combine(Root, "shared", path);
        if (Directory.Exists(shared)) return shared;
        await using var share = await CreateShareAsync(path, cancel);
        fill(share.Folder);
        try
        {
            await share.SealAsync(cancel);
        }
        catch (SandboxRefusedException) when (Directory.Exists(shared))
        {
            // another caller shared the same path between the check above and this seal; the folder holds the same files
        }
        return shared;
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
public sealed class SandboxRun : ISandboxRun
{
    private readonly Stream stream;
    private readonly SandboxProtocol.LineReader reader;

    internal SandboxRun(string id, string folder, Stream stream, SandboxProtocol.LineReader reader)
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

/// <summary>An open share: the staging folder the caller fills, then seals into the launcher's <c>shared</c> folder.</summary>
public sealed class SandboxShareHandle : IAsyncDisposable
{
    private readonly Stream stream;
    private readonly SandboxProtocol.LineReader reader;

    internal SandboxShareHandle(string id, string folder, string path, Stream stream, SandboxProtocol.LineReader reader)
    {
        Id = id;
        Folder = folder;
        Path = path;
        this.stream = stream;
        this.reader = reader;
    }

    /// <summary>The launcher's id of the staging folder.</summary>
    public string Id { get; }

    /// <summary>The staging folder, as the caller sees it: the caller writes the files here before <see cref="SealAsync"/>.</summary>
    public string Folder { get; }

    /// <summary>The path under <c>shared</c> the files go to.</summary>
    public string Path { get; }

    /// <summary>Hands the staging folder to the launcher, which shares it; throws <see cref="SandboxRefusedException"/> naming what it refused.</summary>
    public async Task SealAsync(CancellationToken cancel)
    {
        await SandboxProtocol.WriteAsync(stream, new JsonObject { ["seal"] = true }, cancel);
        var line = await reader.ReadAsync(cancel) ?? throw new IOException($"The sandbox launcher closed the share of {Path} before it answered.");
        var answer = SandboxClient.Parse(line);
        if ((answer.Refused ?? answer.Failure) is { } why) throw new SandboxRefusedException(why);
    }

    /// <summary>Closes the share; the launcher deletes the staging folder (a sealed share stays in <c>shared</c>).</summary>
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
