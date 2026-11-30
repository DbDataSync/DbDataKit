using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Sandbox;

/// <summary>
/// The calls of the Docker Engine API the launcher makes, over the platform's Unix socket. Rootful Podman's service answers the same calls on its
/// own socket. The calls name API version 1.44 (Docker 25); Docker 29 answers versions from 1.40, and Podman 4.9's service answers them as well.
/// </summary>
public sealed class DockerApi : IDisposable
{
    /// <summary>Docker's socket on Linux.</summary>
    public const string DockerSocket = "/var/run/docker.sock";

    /// <summary>Rootful Podman's socket on Linux (<c>podman.socket</c>).</summary>
    public const string PodmanSocket = "/run/podman/podman.sock";

    private readonly HttpClient http;

    public DockerApi(string socketPath)
    {
        SocketPath = socketPath;
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, cancel) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancel);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        http = new HttpClient(handler) { BaseAddress = new Uri("http://docker/v1.44/"), Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>The socket this client calls.</summary>
    public string SocketPath { get; }

    /// <summary>True when the platform answers its ping; false when its socket is missing or nothing answers on it.</summary>
    public async Task<bool> PingAsync(CancellationToken cancel)
    {
        if (!File.Exists(SocketPath)) return false;
        try
        {
            using var response = await http.GetAsync("_ping", cancel);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    public async Task<bool> ImageExistsAsync(string image, CancellationToken cancel)
    {
        using var response = await Call(() => http.GetAsync($"images/{image}/json", cancel));
        return response.StatusCode == HttpStatusCode.OK;
    }

    /// <summary>Pulls an image; the platform answers with a stream of progress lines, and a failure arrives as a line with an <c>error</c>.</summary>
    public async Task PullAsync(string image, CancellationToken cancel)
    {
        var colon = image.LastIndexOf(':');
        var at = image.IndexOf('@', StringComparison.Ordinal);
        var (name, tag) = at > 0 ? (image[..at], image[(at + 1)..])
            : colon > image.LastIndexOf('/') ? (image[..colon], image[(colon + 1)..]) : (image, "latest");
        using var response = await Call(() => http.PostAsync($"images/create?fromImage={Uri.EscapeDataString(name)}&tag={Uri.EscapeDataString(tag)}", null, cancel));
        var text = await response.Content.ReadAsStringAsync(cancel);
        if (!response.IsSuccessStatusCode || text.Contains("\"error\"", StringComparison.Ordinal))
            throw new InvalidOperationException($"Pulling {image} failed ({(int)response.StatusCode}): {text.Trim()}");
    }

    public async Task<string> CreateAsync(JsonObject body, CancellationToken cancel)
    {
        using var response = await Call(() => http.PostAsJsonAsync("containers/create", body, cancel));
        await EnsureAsync(response, "create a container", cancel);
        var created = await response.Content.ReadFromJsonAsync<JsonObject>(cancel);
        return created!["Id"]!.GetValue<string>();
    }

    public async Task StartAsync(string id, CancellationToken cancel)
    {
        using var response = await Call(() => http.PostAsync($"containers/{id}/start", null, cancel));
        await EnsureAsync(response, "start the container", cancel);
    }

    /// <summary>Waits until the container's process ends and returns its exit code.</summary>
    public async Task<int> WaitAsync(string id, CancellationToken cancel)
    {
        using var response = await Call(() => http.PostAsync($"containers/{id}/wait", null, cancel));
        await EnsureAsync(response, "wait for the container", cancel);
        var result = await response.Content.ReadFromJsonAsync<JsonObject>(cancel);
        return result!["StatusCode"]!.GetValue<int>();
    }

    public async Task KillAsync(string id, CancellationToken cancel)
    {
        using var response = await Call(() => http.PostAsync($"containers/{id}/kill", null, cancel));
        // 409: the process ended on its own between the time limit and the kill
        if (response.StatusCode != HttpStatusCode.Conflict) await EnsureAsync(response, "kill the container", cancel);
    }

    /// <summary>The container's output, at most <paramref name="maxBytes"/> of each stream; <c>Truncated</c> says whether more was left.</summary>
    public async Task<(string Stdout, string Stderr, bool Truncated)> LogsAsync(string id, int maxBytes, CancellationToken cancel)
    {
        using var response = await Call(() => http.GetAsync($"containers/{id}/logs?stdout=1&stderr=1", HttpCompletionOption.ResponseHeadersRead, cancel));
        await EnsureAsync(response, "read the container's output", cancel);
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        return await DemultiplexAsync(stream, maxBytes, cancel);
    }

    public async Task RemoveAsync(string id, CancellationToken cancel)
    {
        using var response = await Call(() => http.DeleteAsync($"containers/{id}?force=true&v=true", cancel));
        if (response.StatusCode != HttpStatusCode.NotFound) await EnsureAsync(response, "remove the container", cancel);
    }

    /// <summary>The ids of the containers, running or not, that carry the label <paramref name="label"/> (<c>name</c> or <c>name=value</c>).</summary>
    public async Task<IReadOnlyList<string>> ListAsync(string label, CancellationToken cancel)
    {
        var filters = Uri.EscapeDataString(JsonSerializer.Serialize(new Dictionary<string, string[]> { ["label"] = [label] }));
        using var response = await Call(() => http.GetAsync($"containers/json?all=true&filters={filters}", cancel));
        await EnsureAsync(response, "list containers", cancel);
        var list = await response.Content.ReadFromJsonAsync<JsonArray>(cancel);
        return [.. list!.Select(c => c!["Id"]!.GetValue<string>())];
    }

    /// <summary>The container's settings as the platform holds them (<c>GET /containers/{id}/json</c>).</summary>
    public async Task<JsonObject> InspectAsync(string id, CancellationToken cancel)
    {
        using var response = await Call(() => http.GetAsync($"containers/{id}/json", cancel));
        await EnsureAsync(response, "inspect the container", cancel);
        return (await response.Content.ReadFromJsonAsync<JsonObject>(cancel))!;
    }

    /// <summary>Runs a command in a running container and returns its exit code and output.</summary>
    public async Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, string[] command, CancellationToken cancel)
    {
        var create = new JsonObject { ["Cmd"] = new JsonArray([.. command.Select(c => (JsonNode)c)]), ["AttachStdout"] = true, ["AttachStderr"] = true };
        using var created = await Call(() => http.PostAsJsonAsync($"containers/{id}/exec", create, cancel));
        await EnsureAsync(created, "create an exec", cancel);
        var exec = (await created.Content.ReadFromJsonAsync<JsonObject>(cancel))!["Id"]!.GetValue<string>();
        using var started = await Call(() => http.PostAsJsonAsync($"exec/{exec}/start", new JsonObject { ["Detach"] = false, ["Tty"] = false }, cancel));
        await EnsureAsync(started, "start the exec", cancel);
        await using var stream = await started.Content.ReadAsStreamAsync(cancel);
        var (stdout, stderr, _) = await DemultiplexAsync(stream, int.MaxValue, cancel);
        using var inspected = await Call(() => http.GetAsync($"exec/{exec}/json", cancel));
        await EnsureAsync(inspected, "read the exec's exit code", cancel);
        var exitCode = (await inspected.Content.ReadFromJsonAsync<JsonObject>(cancel))!["ExitCode"]!.GetValue<int>();
        return (exitCode, stdout, stderr);
    }

    public void Dispose() => http.Dispose();

    // A call that cannot reach the socket says so in a type of its own, so the launcher can tell "no container platform" from a platform that
    // answered with an error.
    private async Task<HttpResponseMessage> Call(Func<Task<HttpResponseMessage>> call)
    {
        try
        {
            return await call();
        }
        catch (HttpRequestException e) when (e.InnerException is SocketException or IOException || e.HttpRequestError == HttpRequestError.ConnectionError)
        {
            throw new ContainerPlatformUnavailableException($"No container platform answers on {SocketPath}: {e.Message}", e);
        }
    }

    private static async Task EnsureAsync(HttpResponseMessage response, string what, CancellationToken cancel)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync(cancel);
        throw new InvalidOperationException($"The container platform could not {what} ({(int)response.StatusCode}): {body.Trim()}");
    }

    // Without a terminal the platform sends both streams on one connection, each frame an 8-byte header: the stream (1 out, 2 err), three zero
    // bytes and the frame's length, big-endian. Past maxBytes of a stream, its frames are read and dropped.
    private static async Task<(string Stdout, string Stderr, bool Truncated)> DemultiplexAsync(Stream stream, int maxBytes, CancellationToken cancel)
    {
        using var stdout = new MemoryStream();
        using var stderr = new MemoryStream();
        var truncated = false;
        var header = new byte[8];
        var buffer = new byte[81920];
        while (await ReadFullyAsync(stream, header, cancel) == 8)
        {
            var target = header[0] == 2 ? stderr : stdout;
            var left = (long)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4, 4));
            while (left > 0)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancel);
                if (read == 0) break;
                left -= read;
                var keep = (int)Math.Min(read, Math.Max(0, maxBytes - target.Length));
                target.Write(buffer, 0, keep);
                if (keep < read) truncated = true;
            }
        }
        return (Encoding.UTF8.GetString(stdout.GetBuffer(), 0, (int)stdout.Length), Encoding.UTF8.GetString(stderr.GetBuffer(), 0, (int)stderr.Length), truncated);
    }

    private static async Task<int> ReadFullyAsync(Stream stream, byte[] buffer, CancellationToken cancel)
    {
        var at = 0;
        while (at < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(at), cancel);
            if (read == 0) break;
            at += read;
        }
        return at;
    }
}

/// <summary>Nothing answers on the container platform's socket: neither Docker nor Podman runs there.</summary>
public sealed class ContainerPlatformUnavailableException(string message, Exception inner) : Exception(message, inner);
