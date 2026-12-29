using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Secrets.Store;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Host;

/// <summary>
/// The host API as the host serves it: each connection a container's relay carried is answered for that container's service, which the relay that
/// carried it names, never what a request says (<see cref="HostApiProtocol"/> has the calls). What each container may ask is fixed by
/// <see cref="HostApiCalls"/>: <c>key</c> gives a service its own key and refuses it another service's, <c>state</c> gives the state database the
/// host's settings name, with no login and no password, <c>health</c> reports the caller's own container (every service's to the console), and
/// <c>logs</c> gives the caller's own container's output and never another's, and <c>config</c> the host's report of the machine and of the caller's
/// own service (every service's to the console), which names files and settings and never a key. The Runner's and the Workspace's containers also ask for sandboxed runs
/// (<c>limits</c>, <c>share</c>, <c>run</c>), which <see cref="Runs"/> serves; a <c>share</c> or a <c>run</c> takes the rest of its connection. Only
/// the console's container asks for an upgrade, a rollback or its finish (<c>upgrade</c>), which <see cref="Upgrades"/> serves: the host fetches and
/// checks the release itself, and a request names a release's version only. No other call starts, stops or upgrades a container. The host answers
/// the requests of its own version of the API and of the one before it.
/// Design: docs/host-service.md#the-host-api
/// </summary>
public sealed class HostApi(Func<string, byte[]> serviceKey, ILogger? log = null)
{
    private readonly ILogger log = log ?? NullLogger.Instance;

    /// <summary>The most lines of output one <c>logs</c> call gives.</summary>
    public const int MaxLogLines = 1000;

    /// <summary>The lines of output a <c>logs</c> call gives when it names no count.</summary>
    public const int DefaultLogLines = 100;

    /// <summary>
    /// The versions of the host API this host answers, oldest first: <see cref="HostApiProtocol.PreviousVersion"/> and <see cref="HostApiProtocol.Version"/>.
    /// A host given only the previous version answers as the host of the release before did, calls and refusals alike, which is how an image is tested
    /// against that host.
    /// </summary>
    public IReadOnlyList<int> Versions { get; init; } = [HostApiProtocol.PreviousVersion, HostApiProtocol.Version];

    /// <summary>Each service's state as the host sees it, which the call <c>health</c> answers; null for a host that reports none.</summary>
    public Func<CancellationToken, Task<IReadOnlyList<ServiceStatus>>>? Statuses { get; set; }

    /// <summary>
    /// The last lines of a service's container's output, at most the given count, which the call <c>logs</c> answers; null when the service has no
    /// container. Null for a host that gives no output.
    /// </summary>
    public Func<string, int, CancellationToken, Task<string?>>? Logs { get; set; }

    /// <summary>
    /// The host's report of the machine and of the services named (every service for null), which the call <c>config</c> answers
    /// (<see cref="HostConfigReport"/>); null for a host that reports none.
    /// </summary>
    public Func<IReadOnlyCollection<string>?, JsonObject>? Config { get; set; }

    /// <summary>
    /// While the host's master key is rotated, the other key of a service (<see cref="HostMasterKey.OtherServiceKey"/>), which the call <c>key</c>
    /// gives as <c>other</c>; null for a host that gives none.
    /// </summary>
    public Func<string, byte[]?>? OtherKey { get; init; }

    /// <summary>When the host's master key was last rotated, which the call <c>health</c> tells the console's container; null for a host that reports none.</summary>
    public Func<DateTimeOffset?>? MasterKeyRotated { get; init; }

    /// <summary>
    /// The host's own links (its policy and renewal at the console, its vault node's cluster and snapshots), as <c>GET /api/v1/links</c> answers a
    /// service's, which the call <c>health</c> gives the console's container; null when the host records none.
    /// </summary>
    public Func<JsonArray>? Links { get; set; }

    /// <summary>The state database the host's settings name (<see cref="HostSettings.State"/>), which the call <c>state</c> answers; null when they name none.</summary>
    public HostStateDatabase? State { get; init; }

    /// <summary>The sandboxed runs the host serves, or null for a host that serves none: a call for a run is then answered as unavailable.</summary>
    public HostRuns? Runs { get; set; }

    /// <summary>The call <c>outbound</c>, the console's list of a service for the egress sidecar (<see cref="ServiceHost.OutboundAsync"/>); null: answered as unavailable.</summary>
    public Func<JsonObject, CancellationToken, Task<JsonObject>>? Outbound { get; set; }

    /// <summary>The call <c>vault-audit</c>, the console's search of this machine's vault node's audit log (<see cref="ServiceHost.VaultAuditAsync"/>); null: answered as unavailable.</summary>
    public Func<JsonObject, CancellationToken, Task<JsonObject>>? VaultAudit { get; set; }

    /// <summary>
    /// Opens a connection to the signer in its container (<see cref="HostSigner"/>), which the call <c>signer</c> of the console's container is carried
    /// on; null for a host that runs no signer, whose answer is then <c>unavailable</c>.
    /// </summary>
    public Func<CancellationToken, Task<Stream>>? Signer { get; set; }

    /// <summary>The part of the suite's policy imported on the machine for a group (<c>runner/eu</c>), for the call <c>policy</c>; null when the host keeps none.</summary>
    public Func<string, string?>? ImportedPolicy { get; set; }

    /// <summary>The upgrades the console asks for, or null for a host that runs none: the call <c>upgrade</c> is then answered as unavailable.</summary>
    public HostUpgrades? Upgrades { get; set; }

    /// <summary>Ends the calls that run when the host stops.</summary>
    public CancellationToken Stopping { get; init; }

    /// <summary>A connection from the container of <paramref name="service"/>: the end the relay's channel reads from and writes to.</summary>
    public Stream Accept(string service)
    {
        var (client, server) = PipeEnd.Pair();
        _ = Task.Run(() => ServeAsync(server, service));
        return client;
    }

    private async Task ServeAsync(Stream stream, string service)
    {
        await using var _ = stream;
        try
        {
            while (await ReadLineAsync(stream) is { } line)
            {
                if (RunCall(service, line) is { } call)
                {
                    // a share or a run holds the connection until it ends
                    if (call["call"]!.GetValue<string>() == "share")
                        await Runs!.ServeShareAsync(service, call["path"] is JsonValue p && p.TryGetValue<string>(out var path) ? path : null, stream, Stopping);
                    else
                        await Runs!.ServeRunAsync(service, call["request"], stream, Stopping);
                    return;
                }
                if (IsSignerCall(service, line))
                {
                    // the console's signer call holds the connection: from the answer on, it carries the signer's protocol both ways
                    if (await OpenSignerAsync(stream) is not { } signer) continue;
                    await using (signer)
                        await PipeAsync(stream, signer, Stopping);
                    return;
                }
                var answer = await AnswerAsync(service, line, Stopping);
                await stream.WriteAsync(Encoding.UTF8.GetBytes(answer.ToJsonString() + "\n"));
                await stream.FlushAsync();
            }
        }
        catch (InvalidDataException e)
        {
            // recovery: a line longer than the API takes: the connection ends, and the container may open another
            log.LogWarning(e, "The {Service}'s container sent the host API {Problem}; the host closed that connection.", service, e.Message);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // the relay closed the connection
        }
        catch (Exception e) when (e is JsonException or System.Net.Sockets.SocketException)
        {
            // recovery: the host closes that connection, and the container may open another
            log.LogWarning(e, "A call of the {Service}'s container ended on an error; the host closed that connection.", service);
        }
    }

    // a well-formed share or run that the runs serve on the connection itself, or null for a call Answer answers
    private JsonObject? RunCall(string service, string line)
    {
        if (Runs is null || !HostRuns.Callers.Contains(service)) return null;
        try
        {
            return JsonNode.Parse(line) is JsonObject request && request["api"] is JsonValue a && a.TryGetValue<int>(out var api) && Versions.Contains(api)
                && request["call"] is JsonValue c && c.TryGetValue<string>(out var call) && call is "share" or "run" ? request : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // a well-formed signer call of a container that may make it; any other is answered (or refused) by AnswerAsync
    private bool IsSignerCall(string service, string line)
    {
        if (!HostApiCalls.Find("signer")!.MayAsk(service)) return false;
        try
        {
            return JsonNode.Parse(line) is JsonObject request && request["api"] is JsonValue a && a.TryGetValue<int>(out var api) && Versions.Contains(api)
                && api >= HostApiCalls.Find("signer")!.Since && request["call"] is JsonValue c && c.TryGetValue<string>(out var call) && call == "signer";
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // the connection to the signer, answered {"signer":true}; or the answer that says why there is none ({"unavailable"} on a host that runs no signer,
    // {"signer":false} while the signer it runs does not answer), and null
    private async Task<Stream?> OpenSignerAsync(Stream stream)
    {
        JsonObject answer;
        Stream? signer = null;
        if (Signer is null) answer = new JsonObject { ["unavailable"] = "This host runs no signer: the console keeps the suite's keys in its own process." };
        else
        {
            try
            {
                signer = await Signer(Stopping);
                answer = new JsonObject { ["signer"] = true };
            }
            catch (IOException e)
            {
                // recovery: the answer says the signer does not answer
                log.LogWarning(e, "The console's container asked for the signer, which does not answer now: {Problem}", e.Message);
                answer = new JsonObject { ["signer"] = false, ["problem"] = $"The signer does not answer now: {e.Message}" };
            }
        }
        await stream.WriteAsync(Encoding.UTF8.GetBytes(answer.ToJsonString() + "\n"), Stopping);
        await stream.FlushAsync(Stopping);
        return signer;
    }

    // copies each side to the other until either ends, then ends both
    private static async Task PipeAsync(Stream caller, Stream signer, CancellationToken cancel)
    {
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var up = CopyAsync(caller, signer, ended.Token);
        var down = CopyAsync(signer, caller, ended.Token);
        await Task.WhenAny(up, down);
        await ended.CancelAsync();
        await Task.WhenAll(up, down);
    }

    private static async Task CopyAsync(Stream from, Stream to, CancellationToken cancel)
    {
        try
        {
            await from.CopyToAsync(to, cancel);
            await to.FlushAsync(cancel);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // one side closed: the pipe ends
        }
    }

    /// <summary>The answer to one request line from the container of <paramref name="service"/>, for a call that needs no wait.</summary>
    internal JsonObject Answer(string service, string line) => AnswerAsync(service, line, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>The answer to one request line from the container of <paramref name="service"/>.</summary>
    internal async Task<JsonObject> AnswerAsync(string service, string line, CancellationToken cancel)
    {
        JsonObject? request;
        try
        {
            request = JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            request = null;
        }
        if (request is null) return Refuse(service, "a request is one JSON object on a line");
        var api = request["api"] is JsonValue a && a.TryGetValue<int>(out var v) ? v : (int?)null;
        if (api is null || !Versions.Contains(api.Value)) return RefuseVersion(api);
        var name = request["call"] is JsonValue c && c.TryGetValue<string>(out var s) ? s : null;
        var newest = Versions.Max();
        if (HostApiCalls.Find(name) is not { } call || call.Since > newest) return Refuse(service, $"the host API has no call '{name}'");
        if (call.Since > api) return Refuse(service, $"the call '{name}' is of version {call.Since} of the host API, and the request names {api}");
        if (!call.MayAsk(service))
        {
            log.LogWarning("The {Service}'s container asked the host for the call {Call}, which it may not make; the host refused it.", service, name);
            return Refuse(service, call.Refusal(service));
        }
        switch (call.Name)
        {
            case "key":
                var asked = Named(request) ?? service;
                if (asked != service)
                {
                    log.LogWarning("The {Service}'s container asked the host for the {Asked}'s key; the host refused it.", service, asked);
                    return Refuse(service, $"the endpoint of the {service}'s container gives the {service}'s key only, never the {asked}'s");
                }
                var key = serviceKey(service);
                var other = OtherKey?.Invoke(service);
                try
                {
                    var given = new JsonObject { ["key"] = Convert.ToBase64String(key) };
                    if (other is not null) given["other"] = Convert.ToBase64String(other);
                    return given;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(key);
                    if (other is not null) CryptographicOperations.ZeroMemory(other);
                }
            case "state":
                // the same database for every service: what keeps them apart is each service's own login and schemas, which the service adds
                return new JsonObject
                {
                    ["state"] = State is null ? null : new JsonObject { ["engine"] = State.Engine, ["connection"] = State.Connection },
                };
            case "health":
                return await HealthAsync(service, cancel);
            case "logs":
                return await LogsAsync(service, request, cancel);
            case "config":
                // the console's container is told of every service, as with health; any other of the machine and its own service
                if (Config is null) return new JsonObject { ["unavailable"] = "The host service reports no settings here." };
                return Config(service == HostedService.NameOf(DbDataKit.Hosting.Startup.SuiteServices.Console) ? null : [service]);
            case "outbound":
                if (Outbound is null) return new JsonObject { ["unavailable"] = "The host service keeps no outbound lists here." };
                return await Outbound(request, cancel);
            case "vault-audit":
                if (VaultAudit is null) return new JsonObject { ["unavailable"] = "The host service searches no audit log here." };
                return await VaultAudit(request, cancel);
            case "signer":
                // a well-formed signer call never comes here: it takes its connection in ServeAsync
                return new JsonObject { ["unavailable"] = "This host runs no signer: the console keeps the suite's keys in its own process." };
            case "upgrade":
                if (Upgrades is null || OperatingSystem.IsWindows()) return new JsonObject { ["unavailable"] = "The host service runs no upgrades here." };
                return await Upgrades.AnswerAsync(request, cancel);
            case "policy":
                return Policy(service, request);
            case "unshare":
                if (Runs is null) return new JsonObject { ["unavailable"] = "The host service serves no sandboxed runs here." };
                return await Runs.UnshareAsync(service, request["path"] is JsonValue p && p.TryGetValue<string>(out var path) ? path : null, cancel);
            default:
                // limits, share and run: a share or a run that is well formed never comes here, it takes its connection in ServeAsync
                if (Runs is null)
                    return new JsonObject { ["unavailable"] = "The host service serves no sandboxed runs here." };
                return Runs.LimitsAnswer();
        }
    }

    // the console's container is told of every service the host runs; any other container of its own service only
    private async Task<JsonObject> HealthAsync(string service, CancellationToken cancel)
    {
        if (Statuses is null) return new JsonObject { ["unavailable"] = "The host service reports no health here." };
        var services = new JsonArray();
        foreach (var status in await Statuses(cancel))
        {
            if (service != HostedService.NameOf(DbDataKit.Hosting.Startup.SuiteServices.Console) && status.Service != service) continue;
            services.Add(new JsonObject
            {
                ["service"] = status.Service,
                ["image"] = status.Image,
                ["state"] = status.State?.ToString().ToLowerInvariant(),
                ["health"] = status.Health,
                ["problem"] = status.Problem,
                ["build"] = status.Build,
            });
        }
        var answer = new JsonObject { ["services"] = services };
        if (service == HostedService.NameOf(DbDataKit.Hosting.Startup.SuiteServices.Console) && MasterKeyRotated is not null)
            answer["master_key"] = new JsonObject { ["rotated"] = MasterKeyRotated() is { } rotated ? rotated.ToString("O", System.Globalization.CultureInfo.InvariantCulture) : null };
        if (service == HostedService.NameOf(DbDataKit.Hosting.Startup.SuiteServices.Console) && Links is not null) answer["links"] = Links();
        return answer;
    }

    // the caller's own container's output, the end of it when it is longer than an answer line takes
    private async Task<JsonObject> LogsAsync(string service, JsonObject request, CancellationToken cancel)
    {
        var asked = Named(request) ?? service;
        if (asked != service)
        {
            log.LogWarning("The {Service}'s container asked the host for the {Asked}'s output; the host refused it.", service, asked);
            return Refuse(service, $"the endpoint of the {service}'s container gives the {service}'s own output only, never the {asked}'s");
        }
        var lines = request["lines"] is JsonValue l && l.TryGetValue<int>(out var n) ? n : DefaultLogLines;
        if (lines is < 1 or > MaxLogLines) return Refuse(service, $"'lines' is from 1 to {MaxLogLines}, and the request names {lines}");
        if (Logs is null) return new JsonObject { ["unavailable"] = "The host service gives no output here." };
        var text = await Logs(service, lines, cancel) ?? "";
        // an answer is one line of at most MaxLine bytes, and the encoding of the text can be longer than the text: keep less of the start until it fits
        var keep = text.Length;
        while (true)
        {
            var answer = new JsonObject { ["logs"] = text[^keep..], ["truncated"] = keep < text.Length };
            if (Encoding.UTF8.GetByteCount(answer.ToJsonString()) < HostApiProtocol.MaxLine) return answer;
            keep /= 2;
        }
    }

    // the service a request names, or null when it names none
    private static string? Named(JsonObject request) => request["service"] is JsonValue n && n.TryGetValue<string>(out var named) ? named : null;

    // a version this host does not answer; a host of version 1 named its version in its words only, a later one lists them too
    private JsonObject RefuseVersion(int? asked)
    {
        var named = asked is null ? "none" : asked.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var spoken = Versions.Count == 1 ? $"version {Versions[0]}" : $"versions {string.Join(", ", Versions.Take(Versions.Count - 1))} and {Versions[^1]}";
        var answer = new JsonObject { ["error"] = $"this host speaks {spoken} of the host API, and the request names {named}" };
        if (Versions.Max() >= 2) answer["versions"] = new JsonArray([.. Versions.Select(v => (JsonNode?)v)]);
        return answer;
    }

    private static JsonObject Refuse(string service, string why) => new() { ["error"] = why };

    // one line of at most HostApiProtocol.MaxLine bytes, without its newline; null when the connection ends first
    private static async Task<string?> ReadLineAsync(Stream stream)
    {
        var buffer = new MemoryStream();
        var one = new byte[1];
        while (true)
        {
            if (await stream.ReadAsync(one) == 0) return null;
            if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            if (buffer.Length == HostApiProtocol.MaxLine) throw new InvalidDataException($"a line longer than {HostApiProtocol.MaxLine} bytes");
            buffer.WriteByte(one[0]);
        }
    }

    // the call policy: the part a service asks for, of its own kind only (a Runner asks for runner/eu, never a Gateway's part), as imported on the machine
    private JsonObject Policy(string service, JsonObject request)
    {
        var part = request["part"] is JsonValue p && p.TryGetValue<string>(out var text) ? text : null;
        if (DbDataKit.Trust.SuiteKinds.ForProduct(service) is not { } kind)
            return Refuse(service, $"the {service}'s container is sent no part of the policy; the console holds the whole of it");
        if (part is null || DbDataKit.Trust.PeerSelector.Parse(part, out _) is not { } asked || part != asked.ToString())
            return Refuse(service, "the call policy names its part: its kind and group, such as runner/eu");
        if (asked.Kind != kind) return Refuse(service, $"the {service}'s container asks for the part of {kind}, never {part}");
        if (ImportedPolicy is null) return new JsonObject { ["unavailable"] = "The host service keeps no imported policy here." };
        return new JsonObject { ["policy"] = ImportedPolicy(part) };
    }
}

/// <summary>
/// The calls of the host API and which containers may make each. The table is the whole of what a container may ask the host: a call that is not here
/// is refused. Only <c>upgrade</c>, which the console's container alone may make, changes the containers the host runs, and no call gives one
/// container another's key or output.
/// Design: docs/host-service.md#what-each-container-may-ask
/// </summary>
public static class HostApiCalls
{
    /// <summary>Every call, in the order the docs list them.</summary>
    public static IReadOnlyList<HostApiCall> All { get; } =
    [
        new("key", 1, null, "its own service's key"),
        new("state", 1, null, "the state database the host's settings name"),
        new("limits", 1, HostRuns.Callers, "the limits of sandboxed runs"),
        new("share", 1, HostRuns.Callers, "a folder its runs read, kept for its own runs"),
        new("run", 1, HostRuns.Callers, "a sandboxed run"),
        new("health", 2, null, "its own container's state; the console's container, every service's"),
        new("logs", 2, null, "its own container's output"),
        new("config", 2, null, "the host's report of the machine and of its own service; the console, of every service"),
        new("upgrade", 2, Console, "an upgrade to a release, its rollback or its finish, which the host fetches, checks and runs"),
        new("outbound", 2, Console, "a service's outbound list, which the egress sidecar applies"),
        new("signer", 2, Console, "a connection to the signer, which holds the suite's keys"),
        new("vault-audit", 2, Console, "a search of the audit log of this machine's vault node"),
        new("unshare", 2, HostRuns.Callers, "the removal of a folder it shared, once no run of its own reads it"),
        new("policy", 2, null, "the part of the suite's policy imported on the machine for a group of its own kind"),
    ];

    // the one caller of the call upgrade
    private static IReadOnlySet<string> Console => new HashSet<string>([HostedService.NameOf(DbDataKit.Hosting.Startup.SuiteServices.Console)]);

    /// <summary>The call named <paramref name="name"/>, or null.</summary>
    public static HostApiCall? Find(string? name) => All.FirstOrDefault(c => c.Name == name);
}

/// <summary>One call of the host API.</summary>
/// <param name="Name">The call, as a request names it.</param>
/// <param name="Since">The version of the API that added it.</param>
/// <param name="Callers">The services whose containers may make it, or null for every service.</param>
/// <param name="Gives">What it gives the caller, in the docs' words.</param>
public sealed record HostApiCall(string Name, int Since, IReadOnlySet<string>? Callers, string Gives)
{
    /// <summary>Whether the container of <paramref name="service"/> may make this call. The signer's container may ask for its key and nothing else.</summary>
    public bool MayAsk(string service) => service == HostSigner.Service ? Name == "key" : Callers is null || Callers.Contains(service);

    /// <summary>Why the container of <paramref name="service"/> is refused this call.</summary>
    public string Refusal(string service) => Name switch
    {
        _ when service == HostSigner.Service => $"the signer's container may ask the host for its key only, not for '{Name}'",
        "limits" or "share" or "run" or "unshare" => $"the {service}'s container may not ask for sandboxed runs; only the Runner's and the Workspace's may",
        "upgrade" => $"the {service}'s container may not ask the host for an upgrade; only the console's may",
        "outbound" => $"the {service}'s container may not give the host an outbound list; only the console's may, so no service widens what it reaches",
        "signer" => $"the {service}'s container may not reach the signer; only the console's may",
        "vault-audit" => $"the {service}'s container may not read the vault's audit log; only the console's may",
        _ => $"the {service}'s container may not make the call '{Name}'",
    };
}
