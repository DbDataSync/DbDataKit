using System.Collections.Concurrent;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Containers.Spike;

/// <summary>
/// The control endpoints spike.ps1 calls on <c>http://localhost:&lt;control&gt;/spike-control/</c>, through <c>dbdatakit-spike control</c>:
/// <list type="bullet">
/// <item><c>GET status</c>: the session's generation, its last start and end, the service containers' states, and the wslc sessions the service
/// could not end (<c>left</c>);</item>
/// <item><c>POST checks/&lt;id&gt;</c> with a JSON object of arguments: starts a check and answers its job id at once (a check may take minutes);</item>
/// <item><c>GET jobs/&lt;job&gt;</c>: whether the job is done, and its record when it is;</item>
/// <item><c>POST soak/on</c>, <c>POST soak/off</c>, and <c>POST remove</c> (the containers, the volumes and the session, for spike.ps1 remove).</item>
/// </list>
/// A caller must be on this machine and send the token from <c>control.token</c> in the data folder, which only administrators and the service
/// can read; the service account's password, when a check needs it, comes in the body of the call and is kept only in memory.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class Control(SpikeSettings settings, SpikeSession session, Checks checks, ILogger<Control> log) : IDisposable
{
    public const string Prefix = "/spike-control";
    public const string TokenHeader = "X-Spike-Token";

    private readonly ConcurrentDictionary<string, Task<CheckRecord>> jobs = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim oneAtATime = new(1, 1);

    public void Dispose() => oneAtATime.Dispose();

    /// <summary>Why a control call is refused, or null: it must come from this machine and carry the control token.</summary>
    public string? Refusal(HttpContext context)
    {
        if (context.Connection.RemoteIpAddress is not { } address || !System.Net.IPAddress.IsLoopback(address)) return "The control port answers this machine only.";
        if (!File.Exists(settings.TokenFile)) return "The service has no control token; run spike.ps1 install again.";
        var expected = Encoding.UTF8.GetBytes(File.ReadAllText(settings.TokenFile).Trim());
        var given = Encoding.UTF8.GetBytes(context.Request.Headers[TokenHeader].ToString());
        return CryptographicOperations.FixedTimeEquals(expected, given) ? null : "The control token does not match.";
    }

    public void Map(WebApplication app)
    {
        app.MapGet(Prefix + "/status", () => Results.Text(Status().ToJsonString(SpikeSettings.Json), "application/json"));
        app.MapPost(Prefix + "/checks/{id}", async (string id, HttpContext context) =>
        {
            var arguments = await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(context.Request.Body) ?? [];
            var job = $"{id}-{Guid.NewGuid():N}";
            jobs[job] = RunAsync(id, arguments);
            return Results.Text(job);
        });
        app.MapGet(Prefix + "/jobs/{job}", (string job) =>
        {
            if (!jobs.TryGetValue(job, out var task)) return Results.NotFound($"No job {job}.");
            if (!task.IsCompleted) return Results.Text("{\"done\":false}", "application/json");
            return Results.Text(JsonSerializer.Serialize(new { done = true, record = task.Result }, SpikeSettings.Json), "application/json");
        });
        app.MapPost(Prefix + "/soak/{state}", (string state) =>
        {
            var flag = Soak.Flag(settings);
            if (state == "on") File.WriteAllText(flag, DateTimeOffset.UtcNow.ToString("O"));
            else File.Delete(flag);
            return Results.Text($"soak {state}");
        });
        // Runs a program as the service's account, with a time limit: what wslc's own command line sees of the session lives in the account's own COM
        // server, so only a program the service starts shows what the service sees.
        app.MapPost(Prefix + "/exec", async (HttpContext context) =>
        {
            var request = await JsonSerializer.DeserializeAsync<ExecRequest>(context.Request.Body, SpikeSettings.Json) ?? new ExecRequest();
            return Results.Text(JsonSerializer.Serialize(await RunProgramAsync(request), SpikeSettings.Json), "application/json");
        });
        // loads an image file (its path in the body) into the session through the SDK, as the service does at its first start
        app.MapPost(Prefix + "/load-image", async (HttpContext context) =>
        {
            var file = (await new StreamReader(context.Request.Body).ReadToEndAsync()).Trim();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            await session.Current.LoadImageAsync(file).AsTask();
            return Results.Text($"loaded {file} in {timer.ElapsedMilliseconds} ms");
        });
        app.MapPost(Prefix + "/next-session", () => Results.Text(session.TakeAnotherNameKeepingStorage()));
        app.MapPost(Prefix + "/remove", () =>
        {
            session.RemoveEverything();
            return Results.Text("removed the containers, the volumes and the session");
        });
    }

    private sealed class ExecRequest
    {
        public string File { get; set; } = "";
        public string[] Arguments { get; set; } = [];
        public int TimeoutSeconds { get; set; } = 60;
    }

    private static async Task<object> RunProgramAsync(ExecRequest request)
    {
        var start = new System.Diagnostics.ProcessStartInfo(request.File)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in request.Arguments) start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException($"{request.File} did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(request.TimeoutSeconds));
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            timedOut = true;
            process.Kill(entireProcessTree: true);
        }
        var finished = timedOut ? await Task.WhenAny(Task.WhenAll(output, error), Task.Delay(2000)) : await Task.WhenAny(Task.WhenAll(output, error), Task.Delay(10000));
        return new
        {
            user = Environment.UserName,
            exitCode = timedOut ? (int?)null : process.ExitCode,
            timedOut,
            ms = timer.ElapsedMilliseconds,
            stdout = output.IsCompletedSuccessfully ? output.Result : "",
            stderr = error.IsCompletedSuccessfully ? error.Result : "",
        };
    }

    private async Task<CheckRecord> RunAsync(string id, Dictionary<string, string> arguments)
    {
        await oneAtATime.WaitAsync();
        try
        {
            log.LogInformation("Check {Id} started.", id);
            var record = await checks.RunAsync(id, arguments);
            log.LogInformation("Check {Id}: {Status} {Reasons}", id, record.Status, string.Join("; ", record.Reasons));
            return record;
        }
        finally
        {
            oneAtATime.Release();
        }
    }

    private JsonObject Status()
    {
        var states = new JsonObject();
        foreach (var name in new[] { SpikeSession.ServiceA, SpikeSession.ServiceB })
        {
            try
            {
                states[name] = session.Service(name).State.ToString();
            }
            catch (Exception e) when (SpikeSession.IsWslc(e))
            {
                states[name] = "unknown: " + e.Message;
            }
        }
        return new JsonObject
        {
            ["ready"] = session.Ready.IsCompletedSuccessfully,
            ["error"] = session.Ready.IsFaulted ? session.Ready.Exception!.GetBaseException().Message : null,
            ["pid"] = Environment.ProcessId,
            ["processStarted"] = session.ProcessStarted.ToString("O"),
            ["generation"] = session.Generation,
            ["session"] = session.SessionName,
            ["starting"] = session.StartError,
            ["lastStarted"] = session.LastStarted?.ToString("O"),
            ["lastStartMs"] = session.LastStartMs,
            ["lastEnd"] = session.LastEnd,
            ["containers"] = states,
            ["left"] = new JsonArray([.. session.Left.Select(l => (JsonNode?)JsonValue.Create(l))]),
        };
    }
}
