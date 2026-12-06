using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace DbDataKit.Containers.Spike.Probe;

/// <summary>One HTTP GET from inside a container, to an address (<c>--url</c>) or through a Unix socket (<c>--unix</c> and <c>--path</c>).</summary>
internal static class Calls
{
    public static async Task<JsonObject> GetAsync(Options options)
    {
        var unix = options.Get("unix");
        var url = unix is null ? options.Require("url") : "http://localhost" + (options.Get("path") ?? "/health");
        var handler = new SocketsHttpHandler { UseProxy = !options.Flag("no-proxy") };
        if (unix is not null)
        {
            handler.ConnectCallback = async (_, cancel) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(unix), cancel);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            };
        }
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(options.Int("timeout", 15)) };
        foreach (var header in options.All("header"))
        {
            var equals = header.IndexOf('=');
            if (equals > 0) client.DefaultRequestHeaders.TryAddWithoutValidation(header[..equals], header[(equals + 1)..]);
        }
        var watch = Stopwatch.StartNew();
        var result = new JsonObject { ["target"] = unix is null ? url : $"unix:{unix} {url}" };
        try
        {
            using var response = await client.GetAsync(url);
            var body = await response.Content.ReadAsStringAsync();
            result["ok"] = response.IsSuccessStatusCode;
            result["status"] = (int)response.StatusCode;
            result["ms"] = watch.ElapsedMilliseconds;
            result["body"] = body.Length > 4000 ? body[..4000] + "..." : body;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or SocketException or IOException)
        {
            result["ok"] = false;
            result["ms"] = watch.ElapsedMilliseconds;
            result["error"] = Output.Error(e);
        }
        return result;
    }
}
