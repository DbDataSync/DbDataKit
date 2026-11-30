using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Sandbox;

/// <summary>
/// The sandbox launcher: it checks a request (<see cref="SandboxRequestCheck"/>), then runs it in a fresh container that it removes afterwards. It
/// alone writes the container's options: no network, a read-only root and an in-memory <c>/tmp</c>, no capabilities, no new privileges, the
/// platform's default seccomp profile, the sandbox account, a small init, the request's limits, the run's folder at <c>/work</c> and the named
/// shared folders read-only at <c>/input/&lt;path&gt;</c>, and the platform's runtime the administrator set.
/// </summary>
public sealed class SandboxLauncher(SandboxLauncherSettings settings, DockerApi platform, ILogger<SandboxLauncher>? logger = null)
{
    private readonly ILogger log = logger ?? NullLogger<SandboxLauncher>.Instance;

    /// <summary>The label every container the launcher starts carries, with the run's name as its value.</summary>
    public const string RunLabel = "dbdatakit.sandbox.run";

    /// <summary>The most bytes the launcher reads of one request on its socket.</summary>
    public const int MaxRequestBytes = 1024 * 1024;

    private readonly ConcurrentDictionary<string, byte> running = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task>> pulls = new(StringComparer.Ordinal);

    /// <summary>The launcher's settings.</summary>
    public SandboxLauncherSettings Settings => settings;

    /// <summary>Checks a request and, when it passes, runs it to its end in a container that is removed afterwards.</summary>
    public async Task<SandboxResult> RunAsync(string requestJson, CancellationToken cancel)
    {
        var (request, refusal) = SandboxRequestCheck.Check(requestJson, settings);
        if (request is null) return SandboxResult.Refuse(refusal!);
        if (!running.TryAdd(request.Run, 0)) return SandboxResult.Refuse($"The run '{request.Run}' is already running.");
        try
        {
            return await RunCheckedAsync(request, cancel);
        }
        catch (ContainerPlatformUnavailableException e)
        {
            return SandboxResult.NoPlatform(e.Message);
        }
        finally
        {
            running.TryRemove(request.Run, out _);
        }
    }

    private async Task<SandboxResult> RunCheckedAsync(SandboxRequest request, CancellationToken cancel)
    {
        var image = settings.Runtimes[request.Runtime];
        await EnsureImageAsync(image, cancel);

        var work = Path.Combine(settings.RunsFolder, request.Run);
        try
        {
            Directory.CreateDirectory(work);
            // The sandbox account is not the launcher's, so the run's folder is open to every account; the mode of the runs folder above it
            // decides which other accounts reach it.
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(work, (UnixFileMode)0x1FF);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return SandboxResult.Failed($"The launcher could not make the run's folder {work}: {e.Message}");
        }

        var id = await platform.CreateAsync(ContainerBody(request, image, work), cancel);
        try
        {
            await platform.StartAsync(id, cancel);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(request.TimeoutSeconds));
            int exitCode;
            var timedOut = false;
            try
            {
                exitCode = await platform.WaitAsync(id, limit.Token);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                timedOut = true;
                await platform.KillAsync(id, cancel);
                exitCode = await platform.WaitAsync(id, cancel);
            }
            var (stdout, stderr, truncated) = await platform.LogsAsync(id, settings.MaxOutputBytes, cancel);
            return new SandboxResult(exitCode, stdout, stderr, timedOut) { OutputTruncated = truncated };
        }
        catch (InvalidOperationException e)
        {
            return SandboxResult.Failed(e.Message);
        }
        finally
        {
            try
            {
                await platform.RemoveAsync(id, CancellationToken.None);
            }
            catch (Exception e) when (e is InvalidOperationException or ContainerPlatformUnavailableException or HttpRequestException)
            {
                // the run's result is already decided; a container left behind carries the run's label, and the error goes to the log
                log.LogError(e, "The sandbox launcher could not remove the container {Id} of the run {Run}.", id, request.Run);
            }
        }
    }

    /// <summary>The body of <c>POST /containers/create</c> for a checked request: every option is the launcher's own.</summary>
    internal JsonObject ContainerBody(SandboxRequest request, string image, string work)
    {
        var binds = new JsonArray { $"{work}:/work:rw" };
        foreach (var path in request.ReadOnly ?? [])
            binds.Add($"{Path.Combine(settings.SharedFolder, path)}:/input/{path}:ro");
        var memory = request.MemoryMb * 1024L * 1024L;
        return new JsonObject
        {
            ["Image"] = image,
            ["Cmd"] = new JsonArray([.. request.Command.Select(c => (JsonNode)c)]),
            ["User"] = settings.SandboxAccount,
            ["WorkingDir"] = "/work",
            ["Env"] = new JsonArray([.. (request.Variables ?? new Dictionary<string, string>()).Select(v => (JsonNode)$"{v.Key}={v.Value}")]),
            ["NetworkDisabled"] = true,
            ["Labels"] = new JsonObject { [RunLabel] = request.Run },
            ["HostConfig"] = new JsonObject
            {
                ["NetworkMode"] = "none",
                ["ReadonlyRootfs"] = true,
                ["Privileged"] = false,
                ["CapDrop"] = new JsonArray("ALL"),
                ["SecurityOpt"] = new JsonArray("no-new-privileges"),
                ["IpcMode"] = "private",
                // a small init as the container's first process, so a process the command leaves behind is reaped, not kept as a zombie
                ["Init"] = true,
                ["Memory"] = memory,
                ["MemorySwap"] = memory,
                ["NanoCpus"] = (long)(request.Cpus * 1_000_000_000),
                ["PidsLimit"] = request.Processes,
                ["Tmpfs"] = new JsonObject { ["/tmp"] = $"rw,nosuid,nodev,size={settings.TmpMb}m,mode=1777" },
                ["Binds"] = binds,
                ["Runtime"] = settings.ContainerRuntime,
            },
        };
    }

    // An image the administrator listed is pulled once, on its first run; a run waits for a pull already under way.
    private async Task EnsureImageAsync(string image, CancellationToken cancel)
    {
        if (await platform.ImageExistsAsync(image, cancel)) return;
        var pull = pulls.GetOrAdd(image, i => new Lazy<Task>(() => platform.PullAsync(i, CancellationToken.None)));
        try
        {
            await pull.Value.WaitAsync(cancel);
        }
        finally
        {
            if (pull.Value.IsCompleted) pulls.TryRemove(image, out _);
        }
    }

    /// <summary>
    /// Answers requests on a Unix socket until <paramref name="cancel"/> fires: one JSON request per connection, ended by the caller closing its
    /// side for writing, and one JSON answer. Only a caller whose account is in <see cref="SandboxLauncherSettings.ServedAccounts"/> is served,
    /// read from the socket's peer credentials, so the socket file's mode is not the only gate.
    /// </summary>
    public async Task ServeAsync(Socket listener, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await listener.AcceptAsync(cancel);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            _ = Task.Run(() => AnswerAsync(client, cancel), CancellationToken.None);
        }
    }

    private async Task AnswerAsync(Socket client, CancellationToken cancel)
    {
        try
        {
            using (client)
            await using (var stream = new NetworkStream(client, ownsSocket: false))
            {
                // the request is read whole before any answer, so a refused caller reads the refusal instead of a reset connection
                var request = await ReadRequestAsync(stream, cancel);
                var uid = PeerUid(client);
                var result = !settings.ServedAccounts.Contains(uid)
                    ? SandboxResult.Refuse($"The launcher does not serve the account {uid}; it serves {string.Join(", ", settings.ServedAccounts.Order())}.")
                    : request is null
                    ? SandboxResult.Refuse($"The request is longer than {MaxRequestBytes} bytes.")
                    : await RunAsync(request, cancel);
                await stream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(result, SandboxRequest.Json), cancel);
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or HttpRequestException)
        {
            // the caller went away, or the launcher is stopping: there is no one to answer, so the error goes to the launcher's log
            log.LogWarning(e, "The sandbox launcher could not answer a caller.");
        }
    }

    private static async Task<string?> ReadRequestAsync(Stream stream, CancellationToken cancel)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16384];
        int read;
        long total = 0;
        while ((read = await stream.ReadAsync(chunk, cancel)) > 0)
        {
            // a request past the limit is read to its end and dropped, so the caller still reads its refusal
            total += read;
            if (total <= MaxRequestBytes) buffer.Write(chunk, 0, read);
        }
        return total > MaxRequestBytes ? null : Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    // struct ucred { pid_t pid; uid_t uid; gid_t gid; }, read with SO_PEERCRED (17) at SOL_SOCKET (1) on Linux
    private static long PeerUid(Socket client)
    {
        if (!OperatingSystem.IsLinux()) return -1;
        Span<byte> credentials = stackalloc byte[12];
        client.GetRawSocketOption(1, 17, credentials);
        return BitConverter.ToUInt32(credentials[4..8]);
    }
}
