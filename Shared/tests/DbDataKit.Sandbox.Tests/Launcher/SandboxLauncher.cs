using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DbDataKit.Sandbox.Tests.Launcher;

/// <summary>
/// A prototype of a sandbox launcher: a small program on the host that a service asks, over a local socket, to run code in a container. The caller
/// says only what to run and how much it may use; the launcher writes every other option of the container itself. The container has no network,
/// a read-only root, no capabilities, Docker's default seccomp profile, no new privileges, a fixed account that is not root, limits on memory, CPU
/// and process count, and binds of two kinds only: the run's own folder under <see cref="LauncherSettings.Root"/> (read-write, at <c>/work</c>) and
/// folders under its <c>shared</c> folder (read-only, at <c>/input/...</c>). A request that names any other option, or a folder outside those, is
/// refused before the container engine is called.
/// </summary>
internal sealed partial class SandboxLauncher(LauncherSettings settings, DockerEngine engine)
{
    /// <summary>The label every container the launcher starts carries, with the run's name as its value.</summary>
    public const string RunLabel = "dbdatakit.sandbox.run";

    // The whole vocabulary of a request. Anything else (network, privileged, image, binds, capAdd, user, env, securityOpt...) is refused by name.
    private static readonly string[] Fields = ["run", "runtime", "command", "readOnly", "memoryMb", "cpus", "processes", "timeoutSeconds"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Checks a request and, when it passes, runs it to its end in a container that is removed afterwards.</summary>
    public async Task<LaunchResult> RunAsync(string requestJson, CancellationToken cancel)
    {
        var (request, refusal) = Check(requestJson);
        if (request is null) return LaunchResult.Refuse(refusal!);

        var work = Path.Combine(settings.Root, "runs", request.Run);
        Directory.CreateDirectory(work);
        // The sandbox account is not the launcher's, so it is given the run's folder. A launcher with its own account would make the folder
        // the sandbox account's instead (chown needs root or CAP_CHOWN); the prototype opens the folder to every account.
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(work, (UnixFileMode)0x1FF);

        var binds = new JsonArray { $"{work}:/work:rw" };
        foreach (var path in request.ReadOnly ?? [])
            binds.Add($"{Path.Combine(settings.Root, "shared", path)}:/input/{path}:ro");

        var body = new JsonObject
        {
            ["Image"] = settings.Images[request.Runtime],
            ["Cmd"] = new JsonArray([.. request.Command.Select(c => (JsonNode)c)]),
            ["User"] = settings.SandboxAccount,
            ["WorkingDir"] = "/work",
            ["Env"] = new JsonArray(),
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
                ["Memory"] = request.MemoryMb * 1024L * 1024L,
                ["MemorySwap"] = request.MemoryMb * 1024L * 1024L,
                ["NanoCpus"] = (long)(request.Cpus * 1_000_000_000),
                ["PidsLimit"] = request.Processes,
                ["Tmpfs"] = new JsonObject { ["/tmp"] = "rw,nosuid,nodev,size=64m,mode=1777" },
                ["Binds"] = binds,
                ["Runtime"] = settings.ContainerRuntime,
            },
        };

        var id = await engine.CreateAsync(body, cancel);
        try
        {
            await engine.StartAsync(id, cancel);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(request.TimeoutSeconds));
            int exitCode;
            var timedOut = false;
            try
            {
                exitCode = await engine.WaitAsync(id, limit.Token);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                timedOut = true;
                await engine.KillAsync(id, cancel);
                exitCode = await engine.WaitAsync(id, cancel);
            }
            var (stdout, stderr) = await engine.LogsAsync(id, cancel);
            return new LaunchResult(exitCode, stdout, stderr, timedOut, null);
        }
        finally
        {
            await engine.RemoveAsync(id, CancellationToken.None);
        }
    }

    /// <summary>The request when it passes every check, otherwise why it is refused.</summary>
    internal (LaunchRequest? Request, string? Refusal) Check(string requestJson)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(requestJson);
        }
        catch (JsonException e)
        {
            return (null, "The request is not JSON: " + e.Message);
        }
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object) return (null, "The request is not a JSON object.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!Fields.Contains(property.Name, StringComparer.Ordinal))
                    return (null, $"The launcher does not take the option '{property.Name}'; a request may name only {string.Join(", ", Fields)}.");
                if (!seen.Add(property.Name)) return (null, $"The option '{property.Name}' is given twice.");
            }
            LaunchRequest? request;
            try
            {
                request = document.RootElement.Deserialize<LaunchRequest>(Json);
            }
            catch (JsonException e)
            {
                return (null, "The request has a value of the wrong type: " + e.Message);
            }
            return request is null ? (null, "The request is empty.") : (Validate(request) is { } why ? (null, why) : (request, null));
        }
    }

    private string? Validate(LaunchRequest request)
    {
        if (request.Run is null || !RunName().IsMatch(request.Run))
            return "The run's name must be 1 to 64 lower-case letters, digits and hyphens.";
        if (request.Runtime is null || !settings.Images.ContainsKey(request.Runtime))
            return $"The runtime '{request.Runtime}' is not one of {string.Join(", ", settings.Images.Keys)}.";
        if (request.Command is not { Length: > 0 } || request.Command.Any(string.IsNullOrEmpty))
            return "The command must name a program.";
        if (request.MemoryMb < 16 || request.MemoryMb > settings.MaxMemoryMb)
            return $"The memory limit must be between 16 and {settings.MaxMemoryMb} MB.";
        if (request.Cpus <= 0 || request.Cpus > settings.MaxCpus)
            return string.Create(CultureInfo.InvariantCulture, $"The CPU limit must be above 0 and at most {settings.MaxCpus}.");
        if (request.Processes < 1 || request.Processes > settings.MaxProcesses)
            return $"The process limit must be between 1 and {settings.MaxProcesses}.";
        if (request.TimeoutSeconds < 1 || request.TimeoutSeconds > settings.MaxTimeoutSeconds)
            return $"The time limit must be between 1 and {settings.MaxTimeoutSeconds} seconds.";
        if (InsideRoot(Path.Combine("runs", request.Run), mustExist: false) is { } work) return work;
        foreach (var path in request.ReadOnly ?? [])
            if (InsideRoot(Path.Combine("shared", path ?? ""), mustExist: true, original: path) is { } why) return why;
        return null;
    }

    // A folder is bound only when it lies under the launcher's root with no link on the way: the engine follows links when it binds, so a link
    // would bind whatever it points at. The callers cannot write the shared folder, so a link cannot be put there between this check and the bind.
    private string? InsideRoot(string relative, bool mustExist, string? original = null)
    {
        var shown = original ?? relative;
        if (string.IsNullOrEmpty(shown) || Path.IsPathRooted(shown) || shown.Contains('\\') || shown.Contains(':') || shown.Contains(','))
            return $"The folder '{shown}' must be a plain path relative to the launcher's shared folder.";
        var segments = relative.Split('/');
        if (segments.Any(s => s is "" or "." or ".."))
            return $"The folder '{shown}' must not hold '.', '..' or an empty part.";
        var current = settings.Root;
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            var info = new DirectoryInfo(current);
            if (info.LinkTarget is not null) return $"The folder '{shown}' goes through a link; the launcher binds only real folders.";
            if (!info.Exists && mustExist) return $"The folder '{shown}' does not exist under the launcher's shared folder.";
        }
        return null;
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$")]
    private static partial Regex RunName();

    /// <summary>
    /// Answers requests on a Unix socket until <paramref name="cancel"/> fires: one JSON request per connection, ended by the caller closing its
    /// side for writing, and one JSON answer. Only a caller whose account is <see cref="LauncherSettings.CallerUid"/> is served, read from the
    /// socket's peer credentials, so the socket file's mode is not the only gate.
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
        using (client)
        await using (var stream = new NetworkStream(client, ownsSocket: false))
        {
            LaunchResult result;
            var uid = PeerUid(client);
            if (uid != settings.CallerUid)
            {
                result = LaunchResult.Refuse($"The launcher serves only the account {settings.CallerUid}; this caller is {uid}.");
            }
            else
            {
                using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                var request = await reader.ReadToEndAsync(cancel);
                try
                {
                    result = await RunAsync(request, cancel);
                }
                catch (Exception e) when (e is InvalidOperationException or HttpRequestException or IOException)
                {
                    result = new LaunchResult(-1, "", "", false, null) { Failure = e.ToString() };
                }
            }
            await stream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(result, Json), cancel);
        }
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

/// <summary>What the launcher may be asked: the run's name, a runtime from its list, the command and the limits, each within its ceiling.</summary>
internal sealed record LaunchRequest(
    string Run, string Runtime, string[] Command, string[]? ReadOnly, int MemoryMb, double Cpus, int Processes, int TimeoutSeconds);

internal sealed record LaunchResult(int ExitCode, string Stdout, string Stderr, bool TimedOut, string? Refused)
{
    public string? Failure { get; init; }

    public static LaunchResult Refuse(string why) => new(-1, "", "", false, why);
}

/// <summary>What the launcher's administrator sets: where its folders are, which images are runtimes, the ceilings and whom it serves.</summary>
internal sealed record LauncherSettings(string Root, IReadOnlyDictionary<string, string> Images)
{
    public string SandboxAccount { get; init; } = "65534:65534";
    public int MaxMemoryMb { get; init; } = 2048;
    public double MaxCpus { get; init; } = 2;
    public int MaxProcesses { get; init; } = 256;
    public int MaxTimeoutSeconds { get; init; } = 600;
    public long CallerUid { get; init; } = -1;

    /// <summary>The engine's runtime (<c>runc</c>, or <c>runsc</c> for gVisor where it is installed); never the caller's choice.</summary>
    public string ContainerRuntime { get; init; } = "runc";
}
