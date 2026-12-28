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

    /// <summary>Creates a container, not started yet, and returns its id; <paramref name="name"/> names it, or the platform picks a name.</summary>
    public async Task<string> CreateAsync(JsonObject body, CancellationToken cancel, string? name = null)
    {
        var path = name is null ? "containers/create" : $"containers/create?name={Uri.EscapeDataString(name)}";
        using var response = await Call(() => http.PostAsJsonAsync(path, body, cancel));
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

    /// <summary>
    /// The last <paramref name="lines"/> lines of the container's output, both streams in the order the container wrote them, at most
    /// <paramref name="maxBytes"/> from their end; null when the container is gone.
    /// </summary>
    public async Task<string?> TailAsync(string id, int lines, int maxBytes, CancellationToken cancel)
    {
        using var response = await Call(() => http.GetAsync($"containers/{id}/logs?stdout=1&stderr=1&tail={lines.ToString(System.Globalization.CultureInfo.InvariantCulture)}", HttpCompletionOption.ResponseHeadersRead, cancel));
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureAsync(response, "read the container's output", cancel);
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        var kept = new MemoryStream();
        var header = new byte[8];
        var buffer = new byte[81920];
        while (await ReadFullyAsync(stream, header, cancel) == 8)
        {
            var left = (long)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4, 4));
            while (left > 0)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancel);
                if (read == 0) break;
                left -= read;
                kept.Write(buffer, 0, read);
                // a long output keeps its end only: what is over twice the limit is dropped from the start
                if (kept.Length > 2L * maxBytes)
                {
                    var end = kept.GetBuffer().AsSpan((int)kept.Length - maxBytes, maxBytes).ToArray();
                    kept.SetLength(0);
                    kept.Write(end);
                }
            }
        }
        var from = (int)Math.Max(0, kept.Length - maxBytes);
        // a cut in the middle of a character starts at the next one
        while (from > 0 && from < kept.Length && (kept.GetBuffer()[from] & 0xC0) == 0x80) from++;
        return Encoding.UTF8.GetString(kept.GetBuffer(), from, (int)kept.Length - from);
    }

    /// <summary>
    /// The container's output line by line with the time the platform took each line at its start (<c>timestamps</c>): from <paramref name="since"/>
    /// when given, and with <paramref name="follow"/> each new line until the container ends. Each line comes with whether it is of the standard error.
    /// </summary>
    public async IAsyncEnumerable<(bool Error, string Line)> LogLinesAsync(string id, DateTimeOffset? since, bool follow,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancel)
    {
        var query = $"containers/{id}/logs?stdout=1&stderr=1&timestamps=1&follow={(follow ? 1 : 0)}";
        // the platform takes the time as seconds since 1970 and nanoseconds, as its own command sends it
        if (since is { } from)
        {
            var ticks = from.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
            query += string.Create(System.Globalization.CultureInfo.InvariantCulture, $"&since={ticks / TimeSpan.TicksPerSecond}.{ticks % TimeSpan.TicksPerSecond * 100:D9}");
        }
        using var response = await Call(() => http.GetAsync(query, HttpCompletionOption.ResponseHeadersRead, cancel));
        await EnsureAsync(response, "read the container's output", cancel);
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        var header = new byte[8];
        var pending = new[] { new StringBuilder(), new StringBuilder() };
        var decoders = new[] { Encoding.UTF8.GetDecoder(), Encoding.UTF8.GetDecoder() };
        var buffer = new byte[81920];
        while (await ReadFullyAsync(stream, header, cancel) == 8)
        {
            var which = header[0] == 2 ? 1 : 0;
            var left = (long)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4, 4));
            while (left > 0)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancel);
                if (read == 0) break;
                left -= read;
                var chars = new char[decoders[which].GetCharCount(buffer, 0, read)];
                decoders[which].GetChars(buffer, 0, read, chars, 0);
                pending[which].Append(chars);
            }
            // a frame may end in the middle of a line: only whole lines are handed on
            var text = pending[which].ToString();
            var end = text.LastIndexOf('\n');
            if (end < 0) continue;
            pending[which].Remove(0, end + 1);
            foreach (var line in text[..end].Split('\n')) yield return (which == 1, line.TrimEnd('\r'));
        }
        for (var which = 0; which < 2; which++)
            if (pending[which].Length > 0) yield return (which == 1, pending[which].ToString());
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

    /// <summary>The containers, running or not, that carry the label <paramref name="label"/>, as the platform lists them (id, names, state, labels).</summary>
    public async Task<JsonArray> ListContainersAsync(string label, CancellationToken cancel)
    {
        var filters = Uri.EscapeDataString(JsonSerializer.Serialize(new Dictionary<string, string[]> { ["label"] = [label] }));
        using var response = await Call(() => http.GetAsync($"containers/json?all=true&filters={filters}", cancel));
        await EnsureAsync(response, "list containers", cancel);
        return (await response.Content.ReadFromJsonAsync<JsonArray>(cancel))!;
    }

    /// <summary>The container's settings as the platform holds them, or null when it has no container of that id or name.</summary>
    public async Task<JsonObject?> TryInspectAsync(string idOrName, CancellationToken cancel)
    {
        using var response = await Call(() => http.GetAsync($"containers/{Uri.EscapeDataString(idOrName)}/json", cancel));
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureAsync(response, "inspect the container", cancel);
        return await response.Content.ReadFromJsonAsync<JsonObject>(cancel);
    }

    /// <summary>The image's settings as the platform holds them (<c>GET /images/{name}/json</c>), or null when the image is not on the machine.</summary>
    public async Task<JsonObject?> InspectImageAsync(string image, CancellationToken cancel)
    {
        using var response = await Call(() => http.GetAsync($"images/{image}/json", cancel));
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureAsync(response, "inspect the image", cancel);
        return await response.Content.ReadFromJsonAsync<JsonObject>(cancel);
    }

    /// <summary>Stops the container: SIGTERM, then SIGKILL after <paramref name="seconds"/>. A container that is not running is left as it is.</summary>
    public async Task StopAsync(string id, int seconds, CancellationToken cancel)
    {
        using var response = await Call(() => http.PostAsync($"containers/{id}/stop?t={seconds}", null, cancel));
        // 304: it was not running
        if (response.StatusCode != HttpStatusCode.NotModified) await EnsureAsync(response, "stop the container", cancel);
    }

    /// <summary>Makes a bridge network with the labels, unless one of that name is there.</summary>
    public async Task EnsureNetworkAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken cancel)
    {
        using (var found = await Call(() => http.GetAsync($"networks/{Uri.EscapeDataString(name)}", cancel)))
            if (found.StatusCode == HttpStatusCode.OK) return;
        var body = new JsonObject { ["Name"] = name, ["Driver"] = "bridge", ["Labels"] = Labels(labels) };
        using var response = await Call(() => http.PostAsJsonAsync("networks/create", body, cancel));
        // 409: another call made it in the meantime
        if (response.StatusCode != HttpStatusCode.Conflict) await EnsureAsync(response, $"make the network {name}", cancel);
    }

    /// <summary>The network's settings as the platform holds them (<c>GET /networks/{name}</c>), or null when there is none of that name.</summary>
    public async Task<JsonObject?> InspectNetworkAsync(string name, CancellationToken cancel)
    {
        using var response = await Call(() => http.GetAsync($"networks/{Uri.EscapeDataString(name)}", cancel));
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureAsync(response, $"read the network {name}", cancel);
        return await response.Content.ReadFromJsonAsync<JsonObject>(cancel);
    }

    /// <summary>Makes a network from <paramref name="body"/> (<c>POST /networks/create</c>); a network of that name made in the meantime is left as it is.</summary>
    public async Task CreateNetworkAsync(JsonObject body, CancellationToken cancel)
    {
        using var response = await Call(() => http.PostAsJsonAsync("networks/create", body, cancel));
        // 409: another call made it in the meantime
        if (response.StatusCode != HttpStatusCode.Conflict) await EnsureAsync(response, $"make the network {body["Name"]}", cancel);
    }

    /// <summary>What the platform says of itself (<c>GET /version</c>): its version and, for Podman, the component <c>Podman Engine</c>.</summary>
    public async Task<JsonObject> VersionAsync(CancellationToken cancel)
    {
        using var response = await Call(() => http.GetAsync("version", cancel));
        await EnsureAsync(response, "say its version", cancel);
        return (await response.Content.ReadFromJsonAsync<JsonObject>(cancel))!;
    }

    /// <summary>Whether <paramref name="version"/>, the answer of <see cref="VersionAsync"/>, is Podman's: it lists the component <c>Podman Engine</c>.</summary>
    public static bool IsPodman(JsonObject version) =>
        version["Components"] is JsonArray components && components.Any(c => c?["Name"]?.GetValue<string>() == "Podman Engine");

    /// <summary>
    /// What Podman says of itself and its machine through its own API (<c>GET /libpod/info</c>), such as <c>host.security.apparmorEnabled</c>.
    /// Only Podman answers it.
    /// </summary>
    public async Task<JsonObject> PodmanInfoAsync(CancellationToken cancel)
    {
        using var response = await Call(() => http.GetAsync($"{PodmanApiPath}info", cancel));
        await EnsureAsync(response, "say what it is (Podman's info)", cancel);
        return (await response.Content.ReadFromJsonAsync<JsonObject>(cancel))!;
    }

    /// <summary>The names of the container runtimes the platform has registered (<c>GET /info</c>, its <c>Runtimes</c>), such as <c>runc</c> and <c>runsc</c>.</summary>
    public async Task<IReadOnlySet<string>> RuntimesAsync(CancellationToken cancel)
    {
        using var response = await Call(() => http.GetAsync("info", cancel));
        await EnsureAsync(response, "list its runtimes", cancel);
        var info = await response.Content.ReadFromJsonAsync<JsonObject>(cancel);
        return (info?["Runtimes"] as JsonObject)?.Select(r => r.Key).ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>(StringComparer.Ordinal);
    }

    /// <summary>Makes a named volume with the labels, unless one of that name is there (the platform answers with the one it has).</summary>
    public async Task EnsureVolumeAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken cancel)
    {
        var body = new JsonObject { ["Name"] = name, ["Labels"] = Labels(labels) };
        using var response = await Call(() => http.PostAsJsonAsync("volumes/create", body, cancel));
        await EnsureAsync(response, $"make the volume {name}", cancel);
    }

    /// <summary>Removes a network; one that is not there is left as it is.</summary>
    public async Task RemoveNetworkAsync(string name, CancellationToken cancel)
    {
        using var response = await Call(() => http.DeleteAsync($"networks/{Uri.EscapeDataString(name)}", cancel));
        if (response.StatusCode != HttpStatusCode.NotFound) await EnsureAsync(response, $"remove the network {name}", cancel);
    }

    /// <summary>
    /// The path of Podman's own API (libpod) on its socket, beside the Docker-compatible one: it makes networks with settings the Docker API has no
    /// field for, such as static routes and no DNS server. Podman 5 answers it.
    /// </summary>
    public const string PodmanApiPath = "/v5.0.0/libpod/";

    /// <summary>A network as Podman's own API describes it (<c>GET /libpod/networks/{name}/json</c>), or null when there is none of that name.</summary>
    public async Task<JsonObject?> InspectPodmanNetworkAsync(string name, CancellationToken cancel)
    {
        using var response = await Call(() => http.GetAsync($"{PodmanApiPath}networks/{Uri.EscapeDataString(name)}/json", cancel));
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureAsync(response, $"read the network {name}", cancel);
        return await response.Content.ReadFromJsonAsync<JsonObject>(cancel);
    }

    /// <summary>
    /// Makes a network through Podman's own API (<c>POST /libpod/networks/create</c>) and returns it as Podman describes it; a network of that name
    /// made in the meantime is left as it is, and returned.
    /// </summary>
    public async Task<JsonObject> CreatePodmanNetworkAsync(JsonObject body, CancellationToken cancel)
    {
        var name = body["name"]!.GetValue<string>();
        using (var response = await Call(() => http.PostAsJsonAsync($"{PodmanApiPath}networks/create", body, cancel)))
            // 409: another call made it in the meantime
            if (response.StatusCode != HttpStatusCode.Conflict)
            {
                await EnsureAsync(response, $"make the network {name}", cancel);
                return (await response.Content.ReadFromJsonAsync<JsonObject>(cancel))!;
            }
        return await InspectPodmanNetworkAsync(name, cancel) ?? throw new InvalidOperationException($"The network {name} is not on {SocketPath} after the platform said it was there.");
    }

    /// <summary>The names of the volumes that carry the label <paramref name="label"/> (<c>name</c> or <c>name=value</c>).</summary>
    public async Task<IReadOnlyList<string>> ListVolumesAsync(string label, CancellationToken cancel)
    {
        var filters = Uri.EscapeDataString(JsonSerializer.Serialize(new Dictionary<string, string[]> { ["label"] = [label] }));
        using var response = await Call(() => http.GetAsync($"volumes?filters={filters}", cancel));
        await EnsureAsync(response, "list volumes", cancel);
        var list = await response.Content.ReadFromJsonAsync<JsonObject>(cancel);
        return list?["Volumes"] is JsonArray volumes ? [.. volumes.Select(v => v!["Name"]!.GetValue<string>())] : [];
    }

    /// <summary>Removes a volume; one that is not there is left as it is.</summary>
    public async Task RemoveVolumeAsync(string name, CancellationToken cancel)
    {
        using var response = await Call(() => http.DeleteAsync($"volumes/{Uri.EscapeDataString(name)}?force=true", cancel));
        if (response.StatusCode != HttpStatusCode.NotFound) await EnsureAsync(response, $"remove the volume {name}", cancel);
    }

    private static JsonObject Labels(IReadOnlyDictionary<string, string> labels) => new(labels.Select(l => KeyValuePair.Create(l.Key, (JsonNode?)l.Value)));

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

    /// <summary>
    /// Runs a command in a running container with <paramref name="input"/> as its standard input, closed after it, and returns its exit code and
    /// output. What the command reads arrives on the exec's own connection, which the platform hands over to the process (<c>Upgrade: tcp</c>), so it
    /// is never in the command's arguments, a variable or a file. <paramref name="user"/> runs it as another account of the container; null runs it
    /// as the container's own.
    /// </summary>
    public async Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, string[] command, ReadOnlyMemory<byte> input, string? user, CancellationToken cancel)
    {
        var create = new JsonObject
        {
            ["Cmd"] = new JsonArray([.. command.Select(c => (JsonNode)c)]),
            ["AttachStdin"] = true,
            ["AttachStdout"] = true,
            ["AttachStderr"] = true,
            ["Tty"] = false,
        };
        if (user is not null) create["User"] = user;
        using var created = await Call(() => http.PostAsJsonAsync($"containers/{id}/exec", create, cancel));
        await EnsureAsync(created, "create an exec", cancel);
        var exec = (await created.Content.ReadFromJsonAsync<JsonObject>(cancel))!["Id"]!.GetValue<string>();

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        string stdout, stderr;
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(SocketPath), cancel);
        }
        catch (SocketException e)
        {
            socket.Dispose();
            throw new ContainerPlatformUnavailableException($"No container platform answers on {SocketPath}: {e.Message}", e);
        }
        await using (var stream = new NetworkStream(socket, ownsSocket: true))
        {
            var body = Encoding.UTF8.GetBytes("""{"Detach":false,"Tty":false}""");
            var head = $"POST /v1.44/exec/{exec}/start HTTP/1.1\r\nHost: docker\r\nContent-Type: application/json\r\nConnection: Upgrade\r\nUpgrade: tcp\r\n" +
                $"Content-Length: {body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)}\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cancel);
            await stream.WriteAsync(body, cancel);
            await stream.FlushAsync(cancel);
            var answer = await ReadHeadAsync(stream, cancel);
            // the engine answers 101 and hands the connection over; an older engine answers 200 and does the same
            if (answer.Split(' ', 3) is not [_, "101" or "200", ..])
                throw new InvalidOperationException($"The container platform could not start the exec: {answer.Split("\r\n")[0]}");
            await stream.WriteAsync(input, cancel);
            await stream.FlushAsync(cancel);
            // closing the connection for writing closes the process's standard input
            socket.Shutdown(SocketShutdown.Send);
            (stdout, stderr, _) = await DemultiplexAsync(stream, 1024 * 1024, cancel);
        }
        // the output ends a moment before the platform records the exit code
        for (var look = 0; ; look++)
        {
            using var inspected = await Call(() => http.GetAsync($"exec/{exec}/json", cancel));
            await EnsureAsync(inspected, "read the exec's exit code", cancel);
            var found = (await inspected.Content.ReadFromJsonAsync<JsonObject>(cancel))!;
            if (found["Running"]?.GetValue<bool>() != true || look == 50) return (found["ExitCode"]?.GetValue<int>() ?? -1, stdout, stderr);
            await Task.Delay(100, cancel);
        }
    }

    // the head of the platform's answer, read a byte at a time so nothing of the process's own output is taken with it
    private static async Task<string> ReadHeadAsync(Stream stream, CancellationToken cancel)
    {
        var head = new List<byte>();
        var one = new byte[1];
        while (head.Count < 16 * 1024)
        {
            if (await stream.ReadAsync(one, cancel) == 0) break;
            head.Add(one[0]);
            if (head.Count >= 4 && head[^4] == '\r' && head[^3] == '\n' && head[^2] == '\r' && head[^1] == '\n') break;
        }
        return Encoding.ASCII.GetString([.. head]);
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
