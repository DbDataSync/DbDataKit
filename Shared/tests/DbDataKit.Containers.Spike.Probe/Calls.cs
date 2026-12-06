using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace DbDataKit.Containers.Spike.Probe;

/// <summary>
/// One HTTP GET from inside a container, to an address (<c>--url</c>) or through a Unix socket (<c>--unix</c> and <c>--path</c>); with
/// <c>--repeat N</c>, N of them on one connection, timed; with <c>--count-bytes</c>, the body counted and its speed measured.
/// </summary>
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
        // --repeat N asks N times on one connection, and --count-bytes reads the body as bytes and says how fast it came
        var repeat = Math.Max(1, options.Int("repeat", 1));
        var countBytes = options.Flag("count-bytes");
        var watch = Stopwatch.StartNew();
        var result = new JsonObject { ["target"] = unix is null ? url : $"unix:{unix} {url}" };
        try
        {
            var times = new List<double>();
            for (var i = 0; i < repeat; i++)
            {
                var one = Stopwatch.StartNew();
                using var response = await client.GetAsync(url, countBytes ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead);
                result["ok"] = response.IsSuccessStatusCode;
                result["status"] = (int)response.StatusCode;
                if (countBytes)
                {
                    await using var body = await response.Content.ReadAsStreamAsync();
                    var buffer = new byte[1 << 16];
                    long total = 0;
                    int n;
                    while ((n = await body.ReadAsync(buffer)) > 0) total += n;
                    result["bytes"] = total;
                    result["mibPerSecond"] = Math.Round(total / 1048576.0 / Math.Max(one.Elapsed.TotalSeconds, 1e-6), 1);
                }
                else
                {
                    var body = await response.Content.ReadAsStringAsync();
                    result["body"] = body.Length > 4000 ? body[..4000] + "..." : body;
                }
                times.Add(one.Elapsed.TotalMilliseconds);
                if (!response.IsSuccessStatusCode) break;
            }
            result["ms"] = watch.ElapsedMilliseconds;
            if (repeat > 1)
            {
                result["ms"] = Math.Round(times[0], 2);
                result["meanMs"] = Math.Round(times.Skip(1).DefaultIfEmpty(times[0]).Average(), 2);
                result["minMs"] = Math.Round(times.Min(), 2);
                result["maxMs"] = Math.Round(times.Max(), 2);
                result["calls"] = times.Count;
            }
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
