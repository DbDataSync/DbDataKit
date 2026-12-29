using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Secrets.Store;

/// <summary>
/// The host API as a service container speaks it: one request per line, one answer per line, both JSON, on a connection to the Unix socket the host
/// service serves inside the container (<see cref="VariableName"/> names it). The host answers each container for that container only, since the
/// socket is carried out of the container by a relay the host started in it; what a request says about its caller is never believed.
/// <list type="bullet">
/// <item><c>{"api":1,"call":"key"}</c> answers <c>{"key":"&lt;base64 of 32 bytes&gt;"}</c>, the key the host derives for this container's service;
/// a request that adds <c>"service":"runner"</c> is answered only when it names the caller's own service.</item>
/// <item><c>{"api":1,"call":"state"}</c> answers <c>{"state":{"engine":"postgres","connection":"Host=db;Database=dbdatakit"}}</c>, the state database
/// the host's settings name, with no login and no password, or <c>{"state":null}</c> when they name none.</item>
/// <item>Any refusal is <c>{"error":"&lt;why&gt;"}</c>, and the connection stays open for the next request.</item>
/// </list>
/// A request names the version of the API it is written for. The host answers its own version and the one before it, so an image works with the host
/// of its release and with the host of the release before. A client asks in <see cref="Version"/>; a host that speaks only
/// <see cref="PreviousVersion"/> refuses that, and the client asks again in the previous version (<see cref="OlderVersion"/>) and keeps to it for
/// that endpoint.
/// Design: docs/host-service.md#the-host-api
/// </summary>
public static class HostApiProtocol
{
    /// <summary>The version of the host API this build speaks; a request names it as <c>api</c> (docs/formats.json: <c>host-api</c>).</summary>
    public const int Version = 2;

    /// <summary>The version before <see cref="Version"/>, which the host still answers and a client falls back to with a host of the release before.</summary>
    public const int PreviousVersion = 1;

    // the version each endpoint's host answered, once a client had to fall back to the previous one
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Agreed = new(StringComparer.Ordinal);

    /// <summary>The variable the host sets in each service container to the endpoint, such as <c>unix:/tmp/dbdatakit-host/host.sock</c>. It names where the key is asked for and holds no key.</summary>
    public const string VariableName = "DBDATAKIT_HOST_ENDPOINT";

    /// <summary>The longest request or answer line, in bytes.</summary>
    public const int MaxLine = 64 * 1024;

    /// <summary>
    /// The path of the endpoint <paramref name="endpoint"/> names, <c>unix:&lt;absolute path&gt;</c>; throws when it names another kind of endpoint or
    /// a relative path. The path is in the form of the system the caller runs on: in a service container it is always a Linux path
    /// (<c>unix:/tmp/dbdatakit-host/host.sock</c>), and on Windows, where .NET serves Unix sockets too, a path such as <c>unix:C:\ProgramData\host.sock</c>
    /// is taken as it is, so the same client and relay run on the Windows host as in its containers.
    /// </summary>
    public static string SocketPath(string endpoint)
    {
        var path = endpoint.StartsWith("unix:", StringComparison.Ordinal) ? endpoint[5..] : "";
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException($"The host endpoint '{endpoint}' is not a Unix socket; it is written `unix:<absolute path>`, as the host service sets {VariableName} (`unix:/tmp/dbdatakit-host/host.sock`).", nameof(endpoint));
        return path;
    }

    /// <summary>
    /// Asks the host for a key over the endpoint and returns its 32 bytes. While the endpoint is not there yet, or closes before it answers (the host
    /// starts the relay just after the container), it tries again until <paramref name="wait"/> has passed; a refusal from the host throws at once.
    /// </summary>
    /// <param name="endpoint">The endpoint, <c>unix:&lt;path&gt;</c>.</param>
    /// <param name="service">The service whose key is asked for, or null for the caller's own.</param>
    /// <param name="wait">How long to wait for the endpoint.</param>
    public static byte[] GetKey(string endpoint, string? service, TimeSpan wait)
    {
        var keys = GetKeys(endpoint, service, wait);
        if (keys.Other is { } other) CryptographicOperations.ZeroMemory(other);
        return keys.Key;
    }

    /// <summary>
    /// Asks the host for a key as <see cref="GetKey"/> does, and also for the other key the answer may carry while the host's master key is being
    /// rotated (<c>other</c>): a key ring's files may be wrapped with either one then, and the container wraps with <see cref="HostKeys.Key"/> only.
    /// Design: docs/host-service.md#rotating-the-master-key
    /// </summary>
    public static HostKeys GetKeys(string endpoint, string? service, TimeSpan wait)
    {
        var request = new JsonObject { ["api"] = Version, ["call"] = "key" };
        if (service is not null) request["service"] = service;
        var answer = Ask(endpoint, request, wait, "its key");
        var key = KeyIn(answer, "key", endpoint) ?? throw new InvalidDataException($"The host service's answer on {endpoint} holds no key in base64.");
        try
        {
            return new HostKeys(key, KeyIn(answer, "other", endpoint));
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
    }

    // the 32 bytes of the field `name` of the answer; null when it is not there
    private static byte[]? KeyIn(JsonObject answer, string name, string endpoint)
    {
        if (answer[name] is null) return null;
        var text = answer[name] is JsonValue k && k.TryGetValue<string>(out var s) ? s : null;
        byte[] key;
        try
        {
            key = Convert.FromBase64String(text ?? "");
        }
        catch (FormatException e)
        {
            throw new InvalidDataException($"The host service's answer on {endpoint} holds no key in base64 as `{name}`.", e);
        }
        if (key.Length != KeyRing.KeyLength)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new InvalidDataException($"The host service's answer on {endpoint} holds a key of {key.Length} bytes as `{name}`, not {KeyRing.KeyLength}.");
        }
        return key;
    }

    /// <summary>
    /// Asks the host for the state database its settings name for this container's service (the call <c>state</c>): the engine and a connection that
    /// names the server and the database, with no login and no password. Null when the host's settings name no state database. Waits for the
    /// endpoint as <see cref="GetKey"/> does.
    /// Design: docs/host-service.md#the-state-database
    /// </summary>
    public static HostGivenState? GetState(string endpoint, TimeSpan wait)
    {
        var answer = Ask(endpoint, new JsonObject { ["api"] = Version, ["call"] = "state" }, wait, "its state database");
        if (answer["state"] is not JsonObject state) return null;
        var engine = state["engine"] is JsonValue e && e.TryGetValue<string>(out var engineText) ? engineText : null;
        var connection = state["connection"] is JsonValue c && c.TryGetValue<string>(out var connectionText) ? connectionText : null;
        if (string.IsNullOrWhiteSpace(engine) || string.IsNullOrWhiteSpace(connection))
            throw new InvalidDataException($"The host service's answer on {endpoint} names a state database without its engine or its connection.");
        return new HostGivenState(engine, connection);
    }

    /// <summary>
    /// Asks the host how the services it runs are (the call <c>health</c>, version 2): this container's own service, or every service the host runs
    /// when the caller is the console's container. Waits for the endpoint as <see cref="GetKey"/> does.
    /// Design: docs/host-service.md#the-host-api
    /// </summary>
    public static IReadOnlyList<HostServiceHealth> GetHealth(string endpoint, TimeSpan wait) => GetHostHealth(endpoint, wait).Services;

    /// <summary>
    /// The answer of the call <c>health</c> as <see cref="GetHealth"/> reads it, with what the host tells the console's container of its master key:
    /// when it was last rotated (<see cref="HostHealth.MasterKeyRotated"/>), and the host's own links (<see cref="HostHealth.Links"/>).
    /// Design: docs/host-service.md#rotating-the-master-key
    /// </summary>
    public static HostHealth GetHostHealth(string endpoint, TimeSpan wait)
    {
        var answer = Ask(endpoint, new JsonObject { ["api"] = Version, ["call"] = "health" }, wait, "the health of its services");
        if (answer["services"] is not JsonArray services)
            throw new InvalidDataException($"The host service's answer on {endpoint} lists no services: {answer.ToJsonString()}");
        var rotated = answer["master_key"] is JsonObject master && Text(master, "rotated") is { } text
            && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var when) ? when : (DateTimeOffset?)null;
        return new HostHealth([.. services.OfType<JsonObject>().Select(s => new HostServiceHealth(Text(s, "service") ?? "", Text(s, "image"), Text(s, "state"), Text(s, "health"), Text(s, "problem"), Text(s, "build")))], rotated)
        {
            Links = answer["links"] is JsonArray links ? [.. links.OfType<JsonObject>().Select(l => (JsonObject)l.DeepClone())] : [],
        };
    }

    /// <summary>
    /// Asks the host for the part <paramref name="part"/> of the suite's policy imported on the machine (the call <c>policy</c>, version 2): the
    /// signed text, or null when none was imported or the host keeps none. Waits for the endpoint as <see cref="GetKey"/> does.
    /// Design: docs/suite-trust.md#a-peer-that-cannot-reach-the-console
    /// </summary>
    public static string? GetPolicy(string endpoint, string part, TimeSpan wait)
    {
        var answer = Ask(endpoint, new JsonObject { ["api"] = Version, ["call"] = "policy", ["part"] = part }, wait, "the policy imported on the machine");
        return answer["policy"] is JsonValue p && p.TryGetValue<string>(out var text) ? text : null;
    }

    /// <summary>
    /// Asks the host for the last <paramref name="lines"/> lines of this container's own output (the call <c>logs</c>, version 2), as the container
    /// platform keeps it. Waits for the endpoint as <see cref="GetKey"/> does.
    /// </summary>
    /// <param name="endpoint">The endpoint, <c>unix:&lt;path&gt;</c>.</param>
    /// <param name="lines">How many of the last lines, from 1 to 1000.</param>
    /// <param name="service">The service whose output is asked for, or null for the caller's own; the host refuses any other.</param>
    /// <param name="wait">How long to wait for the endpoint.</param>
    public static string GetLogs(string endpoint, int lines, string? service, TimeSpan wait)
    {
        var request = new JsonObject { ["api"] = Version, ["call"] = "logs", ["lines"] = lines };
        if (service is not null) request["service"] = service;
        var answer = Ask(endpoint, request, wait, "its output");
        return Text(answer, "logs") ?? throw new InvalidDataException($"The host service's answer on {endpoint} holds no output: {answer.ToJsonString()}");
    }

    /// <summary>
    /// Asks the host where its upgrades stand (the call <c>upgrade</c> with no action, version 2; only the console's container may make it): the way
    /// back it keeps, the work that runs, the outcome of the last one, and whether the console may ask for one. Null when the host runs no upgrades.
    /// Waits for the endpoint as <see cref="GetKey"/> does.
    /// Design: docs/host-service.md#upgrade-from-the-console
    /// </summary>
    public static JsonObject? GetUpgrade(string endpoint, TimeSpan wait)
    {
        var answer = Ask(endpoint, new JsonObject { ["api"] = Version, ["call"] = "upgrade" }, wait, "where its upgrades stand");
        if (answer["unavailable"] is not null) return null;
        return answer["upgrade"] as JsonObject ?? throw new InvalidDataException($"The host service's answer on {endpoint} says nothing of its upgrades: {answer.ToJsonString()}");
    }

    /// <summary>
    /// Asks the host for an upgrade (the call <c>upgrade</c>, version 2): <c>release</c> with the release's <paramref name="version"/>, which the
    /// host fetches and checks itself; <c>rollback</c>, which uses the way back; or <c>finish</c>, which drops it. Returns what the host accepted
    /// (for a release, the services whose image changes); a refusal throws, naming the host's reason.
    /// </summary>
    public static JsonObject AskUpgrade(string endpoint, string action, string? version, TimeSpan wait)
    {
        var request = new JsonObject { ["api"] = Version, ["call"] = "upgrade", ["action"] = action };
        if (version is not null) request["version"] = version;
        var answer = Ask(endpoint, request, wait, action == "release" ? $"the upgrade to release {version}" : $"the {action} of its upgrade");
        if (answer["unavailable"] is JsonValue unavailable) throw new InvalidOperationException(unavailable.GetValue<string>());
        return answer["accepted"] as JsonObject ?? throw new InvalidDataException($"The host service's answer on {endpoint} accepts nothing: {answer.ToJsonString()}");
    }

    /// <summary>
    /// Gives the host the outbound list of <paramref name="service"/> (<c>runner</c>), for the egress sidecar to apply with the gateway network (the call
    /// <c>outbound</c>, version 2, which only the console's container may make); <paramref name="entries"/> null when the service's own list allows every
    /// destination. Answers what the host did: <c>{"service", "changed", "applied", "note"}</c>. Waits for the endpoint as <see cref="GetKey"/> does.
    /// Design: docs/host-service.md#what-each-service-may-reach
    /// </summary>
    public static JsonObject GiveOutbound(string endpoint, string service, IReadOnlyList<string>? entries, TimeSpan wait)
    {
        var request = new JsonObject
        {
            ["api"] = Version, ["call"] = "outbound", ["service"] = service,
            ["entries"] = entries is null ? null : new JsonArray([.. entries.Select(e => (JsonNode)e)]),
        };
        var answer = Ask(endpoint, request, wait, $"the {service}'s outbound list");
        if (answer["unavailable"] is JsonValue unavailable) throw new InvalidOperationException(unavailable.GetValue<string>());
        return answer["outbound"] as JsonObject ?? throw new InvalidDataException($"The host service's answer on {endpoint} says nothing of the list: {answer.ToJsonString()}");
    }

    /// <summary>
    /// Asks the host for its report of the machine and of this container's service (the call <c>config</c>, version 2): the host's settings file, the
    /// platform, the master key's protection, the state database it names, and the service's image, host folder, volume and published ports. The
    /// console's container is told of every service. The answer is the report as the host gives it.
    /// Waits for the endpoint as <see cref="GetKey"/> does.
    /// Design: docs/host-service.md#the-host-api
    /// </summary>
    public static JsonObject GetConfig(string endpoint, TimeSpan wait)
    {
        var answer = Ask(endpoint, new JsonObject { ["api"] = Version, ["call"] = "config" }, wait, "its report of the machine");
        if (answer["unavailable"] is JsonValue unavailable) throw new InvalidOperationException(unavailable.GetValue<string>());
        if (answer["machine"] is not JsonObject)
            throw new InvalidDataException($"The host service's answer on {endpoint} holds no report of the machine: {answer.ToJsonString()}");
        return answer;
    }

    /// <summary>
    /// Asks the host to search the audit log of its machine's vault node (the call <c>vault-audit</c>, version 2, which only the console's container
    /// may make): <paramref name="search"/> holds the search's <c>certificate</c>, <c>from</c>, <c>to</c> and <c>limit</c>, each optional. The answer
    /// is <c>{"audit": {...}}</c> or <c>{"unavailable": why}</c>. Waits for the endpoint as <see cref="GetKey"/> does.
    /// Design: docs/host-service.md#the-host-api
    /// </summary>
    public static JsonObject SearchVaultAudit(string endpoint, JsonObject search, TimeSpan wait)
    {
        var request = (JsonObject)search.DeepClone();
        request["api"] = Version;
        request["call"] = "vault-audit";
        return Ask(endpoint, request, wait, "the search of the vault's audit log");
    }

    private static string? Text(JsonObject node, string name) => node[name] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    /// <summary>
    /// Opens a connection to the suite's signer through the host (the call <c>signer</c>, version 2, which only the console's container may make):
    /// once the host answers, the connection carries the signer's protocol. Null when the host runs no signer (a host started by hand from its
    /// program): the console then keeps the suite's keys in its own process. Throws <see cref="IOException"/> when the host runs a signer that does
    /// not answer now, and <see cref="InvalidOperationException"/> when the host refuses this container the call or is of a release before the
    /// signer's, which the host's own upgrade moves on.
    /// Design: docs/host-service.md#the-signer
    /// </summary>
    public static async Task<Stream?> OpenSignerAsync(string endpoint, CancellationToken cancel)
    {
        var path = SocketPath(endpoint);
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        var stream = (Stream?)null;
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancel);
            stream = new NetworkStream(socket, ownsSocket: true);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(new JsonObject { ["api"] = Version, ["call"] = "signer" }.ToJsonString() + "\n"), cancel);
            var line = await ReadLineAsync(stream, cancel) ?? throw new IOException($"The host service's endpoint {endpoint} closed the connection before it answered the call for the signer.");
            JsonObject answer;
            try
            {
                answer = JsonNode.Parse(line) as JsonObject ?? throw new InvalidDataException("The host service answered with JSON that is not an object.");
            }
            catch (JsonException e)
            {
                throw new InvalidDataException("The host service answered with a line that is not JSON.", e);
            }
            if (answer["signer"] is JsonValue held && held.TryGetValue<bool>(out var answered))
            {
                if (!answered) throw new IOException(Text(answer, "problem") ?? "The host runs the signer, and it does not answer now.");
                var connected = stream;
                stream = null;
                return connected;
            }
            if (answer["unavailable"] is not null) return null;
            if (Text(answer, "error") is { } error)
            {
                // a host of a release before the signer's: version 1, or version 2 without the call
                if (OlderVersion(answer, Version) is not null || error == "the host API has no call 'signer'")
                    throw new InvalidOperationException($"The host service of this machine is of a release before the signer's ({error}); upgrade it, and it runs the signer for the console.");
                throw new InvalidOperationException($"The host service refused this container the signer: {error}");
            }
            throw new InvalidDataException($"The host service's answer on {endpoint} says nothing of the signer: {answer.ToJsonString()}");
        }
        finally
        {
            // a connection that is not handed on is closed here; closing never replaces an error on its way out
            if (stream is not null) await stream.DisposeAsync();
            else if (!socket.Connected) socket.Dispose();
        }
    }

    // one line, read a byte at a time so nothing after it is taken from the stream
    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken cancel)
    {
        var buffer = new MemoryStream();
        var one = new byte[1];
        while (true)
        {
            if (await stream.ReadAsync(one, cancel) == 0) return null;
            if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            if (buffer.Length == MaxLine) throw new InvalidDataException($"A line of the host API is longer than {MaxLine} bytes.");
            buffer.WriteByte(one[0]);
        }
    }

    /// <summary>
    /// One request to the host, and its answer. While the endpoint is not there yet, or closes before it answers, it tries again until
    /// <paramref name="wait"/> has passed; a refusal from the host throws at once, naming <paramref name="what"/> the container asked for.
    /// </summary>
    public static JsonObject Ask(string endpoint, JsonObject request, TimeSpan wait, string what)
    {
        var path = SocketPath(endpoint);
        var until = DateTime.UtcNow + wait;
        Exception? last = null;
        while (true)
        {
            JsonObject? answer = null;
            try
            {
                var version = VersionFor(path);
                request["api"] = version;
                answer = Call(path, request);
                if (answer is not null && OlderVersion(answer, version) is { } older)
                {
                    Remember(path, older);
                    request["api"] = older;
                    answer = Call(path, request);
                }
            }
            catch (Exception e) when (e is SocketException or IOException)
            {
                last = e;
            }
            if (answer is not null)
            {
                if (answer["error"] is JsonValue error)
                    throw new InvalidOperationException($"The host service refused this container {what}: {error.GetValue<string>()}");
                return answer;
            }
            if (DateTime.UtcNow >= until)
                throw new IOException($"The host service's endpoint {endpoint} did not answer within {wait.TotalSeconds:0} seconds ({last?.Message ?? "it closed the connection"}); the host starts it in the container just after the container starts.", last);
            Thread.Sleep(200);
        }
    }

    // one request on a connection of its own; null when the connection closed before a whole answer came
    private static JsonObject? Call(string path, JsonObject request)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Connect(new UnixDomainSocketEndPoint(path));
        using var stream = new NetworkStream(socket, ownsSocket: false);
        stream.Write(Encoding.UTF8.GetBytes(request.ToJsonString() + "\n"));
        var line = ReadLine(stream);
        if (line is null) return null;
        try
        {
            return JsonNode.Parse(line) as JsonObject ?? throw new InvalidDataException("The host service answered with JSON that is not an object.");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException("The host service answered with a line that is not JSON.", e);
        }
    }

    /// <summary>The version to ask the host at <paramref name="path"/> in: <see cref="Version"/>, or the previous one once that host refused it.</summary>
    public static int VersionFor(string path) => Agreed.GetValueOrDefault(path, Version);

    /// <summary>Keeps <paramref name="version"/> as the one the host at <paramref name="path"/> answers, for the rest of this process.</summary>
    public static void Remember(string path, int version) => Agreed[path] = version;

    /// <summary>
    /// The version to ask again in when <paramref name="answer"/> refused a request of version <paramref name="asked"/> because the host speaks only
    /// the version before it; null for any other answer. A host of version 2 or later names the versions it speaks in <c>versions</c>; a host of
    /// version 1 names its one version in its words only (<c>this host speaks version 1 of the host API, and the request names 2</c>).
    /// </summary>
    public static int? OlderVersion(JsonObject answer, int asked)
    {
        if (asked != Version || answer["error"] is not JsonValue error || !error.TryGetValue<string>(out var why)) return null;
        if (answer["versions"] is JsonArray versions)
        {
            var spoken = versions.Select(v => v is JsonValue n && n.TryGetValue<int>(out var number) ? number : 0).ToList();
            return !spoken.Contains(Version) && spoken.Contains(PreviousVersion) ? PreviousVersion : null;
        }
        return why.StartsWith($"this host speaks version {PreviousVersion} of the host API,", StringComparison.Ordinal) ? PreviousVersion : null;
    }

    /// <summary>Reads one line of at most <see cref="MaxLine"/> bytes, without its newline; null when the stream ends first.</summary>
    public static string? ReadLine(Stream stream)
    {
        var buffer = new MemoryStream();
        var one = new byte[1];
        while (true)
        {
            if (stream.Read(one, 0, 1) == 0) return null;
            if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            if (buffer.Length == MaxLine) throw new InvalidDataException($"A line of the host API is longer than {MaxLine} bytes.");
            buffer.WriteByte(one[0]);
        }
    }
}

/// <summary>The keys the host API's call <c>key</c> gives a container.</summary>
/// <param name="Key">The key the container wraps its key ring's files with.</param>
/// <param name="Other">While the host's master key is rotated, the key derived from the other master key: a file wrapped with it still opens. Null otherwise.</param>
public sealed record HostKeys(byte[] Key, byte[]? Other);

/// <summary>The host API's call <c>health</c>: each service, and when the host's master key was last rotated (null when never, or not told).</summary>
public sealed record HostHealth(IReadOnlyList<HostServiceHealth> Services, DateTimeOffset? MasterKeyRotated)
{
    /// <summary>
    /// The host's own links, which the host gives the console's container only: each as <c>GET /api/v1/links</c> answers a link (<c>link</c>,
    /// <c>peer</c>, <c>last_success</c>, ..., <c>severity</c>, <c>finding</c>), its message included.
    /// </summary>
    public IReadOnlyList<JsonObject> Links { get; init; } = [];
}

/// <summary>One service as the host API's call <c>health</c> reports it.</summary>
/// <param name="Service">The service's short name (<c>runner</c>), or <c>state</c> for the state database the host starts.</param>
/// <param name="Image">The image the host's settings name for it, pinned by digest.</param>
/// <param name="State">Its container's state: <c>running</c>, <c>exited</c>, <c>created</c> or <c>other</c>; null when it has no container.</param>
/// <param name="Health">The last result of its image's health check (<c>healthy</c>, <c>unhealthy</c>, <c>starting</c>), or null.</param>
/// <param name="Problem">Why the host did not start it, such as a host folder its check refused, or null.</param>
/// <param name="Build">For a running service whose image no release the host holds attests, <c>unreleased &lt;service&gt; build</c>; else null.</param>
public sealed record HostServiceHealth(string Service, string? Image, string? State, string? Health, string? Problem, string? Build = null);

/// <summary>The state database the host's settings name, as the host API gives it to a service container.</summary>
/// <param name="Engine">The engine as the host's settings write it: <c>postgres</c> or <c>sqlserver</c>.</param>
/// <param name="Connection">The connection string of the server and the database, with no login and no password: the service adds its own login and the reference to its password.</param>
public sealed record HostGivenState(string Engine, string Connection);

/// <summary>
/// Key protection kind 4: a data key of the key ring wrapped with AES-256-GCM under a key the host service gives this container through its endpoint
/// (<see cref="HostApiProtocol"/>). The host derives that key from its master key for this service alone, so the key file in the service's volume
/// opens only in this service's container on this host (or a host that imported the same master key), and the container keeps the key in memory only:
/// it is in no file and no variable. Each store of the service mixes its own purpose into the key, as each product's DPAPI entropy does. While the
/// host's master key is rotated the host also gives the key derived from the other master key, and a file wrapped with either one opens; a file is
/// always wrapped with the first (<see cref="KeyRing.Rewrap"/> writes every file again under it).
/// Design: docs/host-service.md#the-key-of-each-service
/// </summary>
public sealed class HostKeyProtector : IKeyProtector
{
    public const byte KindValue = 4;

    private const byte BlobVersion = 1;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    private readonly string endpoint;
    private readonly byte[] purpose;
    private readonly TimeSpan wait;
    private readonly object gate = new();
    private byte[]? key;
    private byte[]? other;

    /// <param name="endpoint">The host's endpoint in the container, <c>unix:&lt;path&gt;</c>, from <see cref="HostApiProtocol.VariableName"/>.</param>
    /// <param name="purpose">What the key ring is for (the product's DPAPI entropy), mixed into the key so two stores of one service do not share it.</param>
    /// <param name="wait">How long to wait for the endpoint at the first use; a minute by default.</param>
    public HostKeyProtector(string endpoint, ReadOnlySpan<byte> purpose, TimeSpan? wait = null)
    {
        HostApiProtocol.SocketPath(endpoint);
        this.endpoint = endpoint;
        this.purpose = purpose.ToArray();
        this.wait = wait ?? TimeSpan.FromMinutes(1);
    }

    public byte Kind => KindValue;

    public string Description => $"the host service's key for this container ({endpoint})";

    public byte[] Protect(ReadOnlySpan<byte> plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var blob = new byte[1 + NonceBytes + TagBytes + plain.Length];
        blob[0] = BlobVersion;
        nonce.CopyTo(blob, 1);
        using var aes = new AesGcm(Key(), TagBytes);
        aes.Encrypt(nonce, plain, blob.AsSpan(1 + NonceBytes + TagBytes), blob.AsSpan(1 + NonceBytes, TagBytes), purpose);
        return blob;
    }

    public byte[] Unprotect(ReadOnlySpan<byte> blob)
    {
        if (blob.Length < 1 + NonceBytes + TagBytes || blob[0] != BlobVersion)
            throw new InvalidDataException("A key file of kind 4 is not in the form this build reads (version 1, a 12-byte nonce, a 16-byte tag and the key).");
        var plain = new byte[blob.Length - 1 - NonceBytes - TagBytes];
        var wrapKey = Key();
        CryptographicException? failed = null;
        // the key this container wraps with, then, while the host's master key is rotated, the key of the other master key
        foreach (var each in other is null ? [wrapKey] : new[] { wrapKey, other })
        {
            try
            {
                using var aes = new AesGcm(each, TagBytes);
                aes.Decrypt(blob.Slice(1, NonceBytes), blob[(1 + NonceBytes + TagBytes)..], blob.Slice(1 + NonceBytes, TagBytes), plain, purpose);
                return plain;
            }
            catch (CryptographicException e)
            {
                failed ??= e;
            }
        }
        CryptographicOperations.ZeroMemory(plain);
        throw new InvalidDataException(
            "The key file was wrapped with another key than the one the host service gives this container: it comes from another service's volume, or from a host with another master key. Import that host's master key (`dbdatakit key import`) or restore the store's keys from their backup.", failed);
    }

    // asked once; the container keeps it, and the other key of a rotation, in memory for its life
    private byte[] Key()
    {
        lock (gate)
        {
            if (key is not null) return key;
            var given = HostApiProtocol.GetKeys(endpoint, null, wait);
            try
            {
                key = Derive(given.Key);
                if (given.Other is { } previous) other = Derive(previous);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(given.Key);
                if (given.Other is { } previous) CryptographicOperations.ZeroMemory(previous);
            }
            return key;
        }
    }

    private byte[] Derive(byte[] serviceKey) => HKDF.DeriveKey(HashAlgorithmName.SHA256, serviceKey, KeyRing.KeyLength, salt: [], info: [.. "dbdatakit key ring:"u8, .. purpose]);
}
