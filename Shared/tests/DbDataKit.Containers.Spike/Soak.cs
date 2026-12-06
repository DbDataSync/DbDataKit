using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Containers.Spike;

/// <summary>
/// The soak: while the file <c>soak.on</c> is in the data folder (<c>spike.ps1 soak</c> makes it, and it outlives restarts), every minute it
/// records each service container's state and whether it answers, the difference between the container's clock and Windows', the session's
/// generation and last end, and the memory Windows gives the VM, one JSON line at a time in <c>results\soak.jsonl</c>.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class Soak(SpikeSettings settings, SpikeSession session, ILogger<Soak> log) : BackgroundService
{
    public static string Flag(SpikeSettings settings) => Path.Combine(settings.Data, "soak.on");

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) };
        while (!stop.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(60), stop).ContinueWith(_ => { }, CancellationToken.None);
            if (stop.IsCancellationRequested || !File.Exists(Flag(settings)) || !session.Ready.IsCompletedSuccessfully) continue;
            try
            {
                var sample = new Dictionary<string, object?>
                {
                    ["utc"] = DateTimeOffset.UtcNow,
                    ["generation"] = session.Generation,
                    ["lastEnd"] = session.LastEnd,
                    ["vmmemMb"] = VmMemoryMb(),
                };
                foreach (var (name, port) in new[] { (SpikeSession.ServiceA, settings.Ports.ServiceAHttp), (SpikeSession.ServiceB, settings.Ports.ServiceBHttp) })
                    sample[name] = await HealthAsync(client, name, port, stop);
                Directory.CreateDirectory(settings.Results);
                await File.AppendAllTextAsync(Path.Combine(settings.Results, "soak.jsonl"), JsonSerializer.Serialize(sample) + Environment.NewLine, stop);
            }
            catch (Exception e) when (e is IOException or InvalidOperationException)
            {
                log.LogWarning(e, "A soak sample was not written.");
            }
        }
    }

    private async Task<Dictionary<string, object?>> HealthAsync(HttpClient client, string name, int port, CancellationToken stop)
    {
        var result = new Dictionary<string, object?>();
        try
        {
            result["state"] = session.Service(name).State.ToString();
        }
        catch (Exception e) when (SpikeSession.IsWslc(e))
        {
            result["state"] = "unknown: " + e.Message;
        }
        var sent = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        try
        {
            using var document = JsonDocument.Parse(await client.GetStringAsync($"http://127.0.0.1:{port}/health", stop));
            var received = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            result["answers"] = true;
            result["roundTripMs"] = received - sent;
            // the container's clock against the middle of the round trip on Windows' clock
            result["clockDifferenceMs"] = document.RootElement.GetProperty("unixMs").GetInt64() - (sent + received) / 2;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        {
            result["answers"] = false;
            result["error"] = e.Message;
        }
        return result;
    }

    /// <summary>The working set of the VM's memory processes Windows shows (vmmem*), in MiB, or null when the service may not read them.</summary>
    public static long? VmMemoryMb()
    {
        try
        {
            var processes = Process.GetProcesses().Where(p => p.ProcessName.StartsWith("vmmem", StringComparison.OrdinalIgnoreCase)).ToList();
            return processes.Count == 0 ? null : processes.Sum(p => p.WorkingSet64) >> 20;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
