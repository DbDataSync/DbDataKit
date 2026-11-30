using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Sandbox.Tests.Launcher;

/// <summary>
/// The few calls of the Docker Engine API the launcher prototype makes, over the engine's Unix socket. Podman's service answers the same calls on
/// its own socket. The calls name API version 1.44 (Docker 25); Docker 29 answers versions from 1.40, and Podman 4.9's service answers them as well.
/// </summary>
internal sealed class DockerEngine : IDisposable
{
    private readonly HttpClient http;

    public DockerEngine(string socketPath)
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

    public string SocketPath { get; }

    public async Task<bool> ImageExistsAsync(string image, CancellationToken cancel)
    {
        using var response = await http.GetAsync($"images/{image}/json", cancel);
        return response.StatusCode == HttpStatusCode.OK;
    }

    /// <summary>Pulls an image; the engine answers with a stream of progress lines, and a failure arrives as a line with an <c>error</c>.</summary>
    public async Task PullAsync(string image, CancellationToken cancel)
    {
        var colon = image.LastIndexOf(':');
        var (name, tag) = colon > image.LastIndexOf('/') ? (image[..colon], image[(colon + 1)..]) : (image, "latest");
        using var response = await http.PostAsync($"images/create?fromImage={Uri.EscapeDataString(name)}&tag={Uri.EscapeDataString(tag)}", null, cancel);
        var text = await response.Content.ReadAsStringAsync(cancel);
        if (!response.IsSuccessStatusCode || text.Contains("\"error\"", StringComparison.Ordinal))
            throw new InvalidOperationException($"Pulling {image} failed ({(int)response.StatusCode}): {text}");
    }

    public async Task<string> CreateAsync(JsonObject body, CancellationToken cancel)
    {
        using var response = await http.PostAsJsonAsync("containers/create", body, cancel);
        await EnsureAsync(response, "create a container", cancel);
        var created = await response.Content.ReadFromJsonAsync<JsonObject>(cancel);
        return created!["Id"]!.GetValue<string>();
    }

    public async Task StartAsync(string id, CancellationToken cancel)
    {
        using var response = await http.PostAsync($"containers/{id}/start", null, cancel);
        await EnsureAsync(response, "start the container", cancel);
    }

    /// <summary>Waits until the container's process ends and returns its exit code.</summary>
    public async Task<int> WaitAsync(string id, CancellationToken cancel)
    {
        using var response = await http.PostAsync($"containers/{id}/wait", null, cancel);
        await EnsureAsync(response, "wait for the container", cancel);
        var result = await response.Content.ReadFromJsonAsync<JsonObject>(cancel);
        return result!["StatusCode"]!.GetValue<int>();
    }

    public async Task KillAsync(string id, CancellationToken cancel)
    {
        using var response = await http.PostAsync($"containers/{id}/kill", null, cancel);
        // 409: the process ended on its own between the timeout and the kill
        if (response.StatusCode != HttpStatusCode.Conflict) await EnsureAsync(response, "kill the container", cancel);
    }

    public async Task<(string Stdout, string Stderr)> LogsAsync(string id, CancellationToken cancel)
    {
        using var response = await http.GetAsync($"containers/{id}/logs?stdout=1&stderr=1", cancel);
        await EnsureAsync(response, "read the container's output", cancel);
        return Demultiplex(await response.Content.ReadAsByteArrayAsync(cancel));
    }

    public async Task RemoveAsync(string id, CancellationToken cancel)
    {
        using var response = await http.DeleteAsync($"containers/{id}?force=true&v=true", cancel);
        if (response.StatusCode != HttpStatusCode.NotFound) await EnsureAsync(response, "remove the container", cancel);
    }

    /// <summary>The ids of the containers, running or not, that carry the label <paramref name="label"/>.</summary>
    public async Task<IReadOnlyList<string>> ListAsync(string label, CancellationToken cancel)
    {
        var filters = Uri.EscapeDataString(JsonSerializer.Serialize(new Dictionary<string, string[]> { ["label"] = [label] }));
        using var response = await http.GetAsync($"containers/json?all=true&filters={filters}", cancel);
        await EnsureAsync(response, "list containers", cancel);
        var list = await response.Content.ReadFromJsonAsync<JsonArray>(cancel);
        return [.. list!.Select(c => c!["Id"]!.GetValue<string>())];
    }

    /// <summary>Runs a command in a running container and returns its exit code and output.</summary>
    public async Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, string[] command, CancellationToken cancel)
    {
        var create = new JsonObject { ["Cmd"] = new JsonArray([.. command.Select(c => (JsonNode)c)]), ["AttachStdout"] = true, ["AttachStderr"] = true };
        using var created = await http.PostAsJsonAsync($"containers/{id}/exec", create, cancel);
        await EnsureAsync(created, "create an exec", cancel);
        var exec = (await created.Content.ReadFromJsonAsync<JsonObject>(cancel))!["Id"]!.GetValue<string>();
        using var started = await http.PostAsJsonAsync($"exec/{exec}/start", new JsonObject { ["Detach"] = false, ["Tty"] = false }, cancel);
        await EnsureAsync(started, "start the exec", cancel);
        var (stdout, stderr) = Demultiplex(await started.Content.ReadAsByteArrayAsync(cancel));
        using var inspected = await http.GetAsync($"exec/{exec}/json", cancel);
        await EnsureAsync(inspected, "read the exec's exit code", cancel);
        var exitCode = (await inspected.Content.ReadFromJsonAsync<JsonObject>(cancel))!["ExitCode"]!.GetValue<int>();
        return (exitCode, stdout, stderr);
    }

    public void Dispose() => http.Dispose();

    private static async Task EnsureAsync(HttpResponseMessage response, string what, CancellationToken cancel)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync(cancel);
        throw new InvalidOperationException($"The container engine could not {what} ({(int)response.StatusCode}): {body.Trim()}");
    }

    // Without a terminal the engine sends both streams on one connection, each frame an 8-byte header: the stream (1 out, 2 err), three zero bytes
    // and the frame's length, big-endian.
    private static (string Stdout, string Stderr) Demultiplex(byte[] data)
    {
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var at = 0;
        while (at + 8 <= data.Length)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at + 4, 4));
            var text = Encoding.UTF8.GetString(data, at + 8, Math.Min(length, data.Length - at - 8));
            (data[at] == 2 ? stderr : stdout).Append(text);
            at += 8 + length;
        }
        return (stdout.ToString(), stderr.ToString());
    }
}
