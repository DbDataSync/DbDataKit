using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DbDataKit.Sandbox.Relay;

namespace DbDataKit.Containers.Spike.Probe;

/// <summary>
/// The relay inside a container, which the host starts and whose standard input and output carry its frames (<see cref="RelayChannel"/>):
/// <list type="bullet">
/// <item><c>relay --socket PATH</c>: listens on a Unix socket inside the container and carries each connection made to it out to the host
/// (<see cref="ContainerRelay"/>, as the sandbox launcher's relay does);</item>
/// <item><c>relay --connect PATH</c>: the other direction, for connections the host carries in: each one the host opens is connected to the Unix
/// socket at PATH inside the container.</item>
/// </list>
/// The relay writes nothing else to its standard output; its errors go to standard error.
/// </summary>
internal static class Relay
{
    public static async Task<int> RunAsync(Options options)
    {
        var input = Console.OpenStandardInput();
        var output = Console.OpenStandardOutput();
        if (options.Get("socket") is { } socket) return await ContainerRelay.RunAsync(socket, null, input, output, Console.Error, CancellationToken.None);
        var target = options.Require("connect");
        await using var channel = new RelayChannel(input, output, RelayEnd.Relay, async cancel =>
        {
            var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await client.ConnectAsync(new UnixDomainSocketEndPoint(target), cancel);
                return new NetworkStream(client, ownsSocket: true);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        });
        var reading = channel.Start();
        await channel.SendReadyAsync(CancellationToken.None);
        await reading;
        if (channel.Broken is { } broken) await Console.Error.WriteLineAsync(broken);
        return channel.Broken is null ? 0 : 1;
    }
}

/// <summary>
/// A sandboxed run's command in the host channel check: <c>run-task --socket S --in DIR --package DIR --out DIR [--mb N]</c> reads the inputs the
/// host copied in and the package's files, tries to write the package, calls the Runner through the relay's socket (its health fifty times on one
/// connection, and N MiB), tries the network, and writes <c>result.json</c> and a 1 MiB file into its output folder.
/// </summary>
internal static class RunTask
{
    public static async Task<JsonObject> RunAsync(Options options)
    {
        var socket = options.Require("socket");
        var inputs = options.Require("in");
        var package = options.Require("package");
        var outputs = options.Require("out");
        var result = new JsonObject
        {
            ["inputs"] = Describe(inputs),
            ["package"] = Describe(package),
        };
        try
        {
            File.WriteAllText(Path.Combine(package, "written-by-the-run.txt"), "a run wrote here");
            result["packageWrite"] = "written";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            result["packageWrite"] = "refused: " + e.Message;
        }
        result["runner"] = await Calls.GetAsync(Options.Parse(["call", "--unix", socket, "--path", "/health", "--repeat", "50"], 1));
        result["bytes"] = await Calls.GetAsync(Options.Parse(["call", "--unix", socket, "--path", $"/bytes?mb={options.Int("mb", 16)}", "--count-bytes", "--timeout", "120"], 1));
        result["network"] = await Net.TcpAsync(Options.Parse(["tcp", "svc-a:8080", "1.1.1.1:443", "--timeout-ms", "2000"], 1));
        Directory.CreateDirectory(outputs);
        var summary = new JsonObject { ["runner"] = result["runner"]!["body"]?.GetValue<string>(), ["inputs"] = result["inputs"]!.GetValue<string>() };
        File.WriteAllText(Path.Combine(outputs, "result.json"), summary.ToJsonString(Output.Compact));
        File.WriteAllBytes(Path.Combine(outputs, "data.bin"), new byte[1 << 20]);
        result["ok"] = result["runner"]!["ok"]!.GetValue<bool>();
        return result;
    }

    // the files of a folder, with their sizes and the start of their SHA-256
    private static string Describe(string folder)
    {
        if (!Directory.Exists(folder)) return "(no folder " + folder + ")";
        return string.Join(", ", Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f =>
        {
            var data = File.ReadAllBytes(f);
            return $"{Path.GetRelativePath(folder, f)} {data.Length} {Convert.ToHexStringLower(SHA256.HashData(data))[..8]}";
        }));
    }
}
