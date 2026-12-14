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
/// Design: docs/host-service.md#the-host-api
/// </summary>
public static class HostApiProtocol
{
    /// <summary>The version of the host API this build speaks; a request names it as <c>api</c> (docs/formats.json: <c>host-api</c>).</summary>
    public const int Version = 1;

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
        var request = new JsonObject { ["api"] = Version, ["call"] = "key" };
        if (service is not null) request["service"] = service;
        var answer = Ask(endpoint, request, wait, "its key");
        var text = answer["key"] is JsonValue k && k.TryGetValue<string>(out var s) ? s : null;
        byte[] key;
        try
        {
            key = Convert.FromBase64String(text ?? "");
        }
        catch (FormatException e)
        {
            throw new InvalidDataException($"The host service's answer on {endpoint} holds no key in base64.", e);
        }
        if (key.Length != KeyRing.KeyLength)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new InvalidDataException($"The host service's answer on {endpoint} holds a key of {key.Length} bytes, not {KeyRing.KeyLength}.");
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
                answer = Call(path, request);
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

/// <summary>The state database the host's settings name, as the host API gives it to a service container.</summary>
/// <param name="Engine">The engine as the host's settings write it: <c>postgres</c> or <c>sqlserver</c>.</param>
/// <param name="Connection">The connection string of the server and the database, with no login and no password: the service adds its own login and the reference to its password.</param>
public sealed record HostGivenState(string Engine, string Connection);

/// <summary>
/// Key protection kind 4: a data key of the key ring wrapped with AES-256-GCM under a key the host service gives this container through its endpoint
/// (<see cref="HostApiProtocol"/>). The host derives that key from its master key for this service alone, so the key file in the service's volume
/// opens only in this service's container on this host (or a host that imported the same master key), and the container keeps the key in memory only:
/// it is in no file and no variable. Each store of the service mixes its own purpose into the key, as each product's DPAPI entropy does.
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
        try
        {
            using var aes = new AesGcm(Key(), TagBytes);
            aes.Decrypt(blob.Slice(1, NonceBytes), blob[(1 + NonceBytes + TagBytes)..], blob.Slice(1 + NonceBytes, TagBytes), plain, purpose);
        }
        catch (CryptographicException e)
        {
            CryptographicOperations.ZeroMemory(plain);
            throw new InvalidDataException(
                "The key file was wrapped with another key than the one the host service gives this container: it comes from another service's volume, or from a host with another master key. Import that host's master key (`dbdatakit key import`) or restore the store's keys from their backup.", e);
        }
        return plain;
    }

    // asked once; the container keeps it in memory for its life
    private byte[] Key()
    {
        lock (gate)
        {
            if (key is not null) return key;
            var given = HostApiProtocol.GetKey(endpoint, null, wait);
            try
            {
                key = HKDF.DeriveKey(HashAlgorithmName.SHA256, given, KeyRing.KeyLength, salt: [], info: [.. "dbdatakit key ring:"u8, .. purpose]);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(given);
            }
            return key;
        }
    }
}
