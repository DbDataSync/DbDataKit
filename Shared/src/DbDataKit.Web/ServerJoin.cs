using System.Net;
using System.Text.Json;
using DbDataKit.State;

namespace DbDataKit.Web.Trust;

/// <summary>A join the server's join step could not make: <see cref="Console"/> is the console's address from the join request, <see cref="Answer"/> what it said when it refused (null when it did not answer).</summary>
public sealed class ServerJoinException(string console, string message, string? answer, Exception inner) : Exception(message, inner)
{
    public string Console { get; } = console;

    public string? Answer { get; } = answer;
}

/// <summary>
/// The consoles a server joined, kept in its group's settings (the <c>setting</c> table of the <c>trust</c> module): each console's address and its trust
/// list, the certificates of the console this server accepts (the one the join command named, then each one the console adds before it renews its own,
/// <see cref="Trust"/>). The console's signing key and ceiling are the paired client the join made. A value with no list of certificates is refused,
/// naming the setting.
/// Design: docs/install.md#renewing-the-management-certificates
/// </summary>
public sealed class JoinedConsoles(IGroupSettings settings, TimeProvider? clock = null)
{
    private const string Prefix = "joined-console:";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>A console as kept: its address, the certificates it is trusted with and when it joined. <see cref="CertificateFingerprint"/> is the one it presents now as far as is known.</summary>
    public sealed record Pin(string ConsoleId, Uri Url, IReadOnlyList<TrustedCertificate> Certificates, DateTimeOffset JoinedAt)
    {
        public string CertificateFingerprint => TrustedCertificates.Current(Certificates)!.Fingerprint;
    }

    private sealed record StoredCertificate(string? Thumbprint, DateTimeOffset Added, DateTimeOffset? Expires = null, DateTimeOffset? Seen = null);

    private sealed record Stored(string? Url, DateTimeOffset JoinedAt, StoredCertificate[]? Certificates = null);

    public void Save(JoinedConsole console) =>
        Write(console.ConsoleId, _ => new Pin(console.ConsoleId, console.Url, [new TrustedCertificate(console.CertificateFingerprint, console.JoinedAt, Seen: console.JoinedAt)], console.JoinedAt));

    /// <summary>
    /// Adds <paramref name="fingerprint"/> to the trust list of the console <paramref name="consoleId"/> (the console's next certificate, before it switches
    /// to it) and removes the entries that ended. False when this server has not joined that console.
    /// </summary>
    public bool Trust(string consoleId, string fingerprint, DateTimeOffset? expires)
    {
        var now = _clock.GetUtcNow();
        return Write(consoleId, pin => pin is null ? null : pin with { Certificates = TrustedCertificates.Prune(TrustedCertificates.Add(pin.Certificates, fingerprint, expires, now), now) }) is not null;
    }

    private Pin? Write(string consoleId, Func<Pin?, Pin?> change)
    {
        var name = Prefix + consoleId;
        // another instance of the group may write at the same moment: each try starts again from what is there
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var was = settings.Get(name);
            if (change(Writable(consoleId, was)) is not { } pin) return null;
            var value = JsonSerializer.Serialize(new Stored(JoinRequestFile.Text(pin.Url), pin.JoinedAt,
                [.. pin.Certificates.Select(c => new StoredCertificate(Thumbprints.Format(c.Fingerprint), c.Added, c.Expires, c.Seen))]), Json);
            if (settings.Put(name, value, was) == value) return pin;
        }
        return null;
    }

    public Pin? Find(string consoleId) => Read(consoleId, settings.Get(Prefix + consoleId));

    /// <summary>What a write starts from: a value this server cannot read counts as none, so a new join replaces it.</summary>
    private static Pin? Writable(string consoleId, string? text)
    {
        try { return Read(consoleId, text); }
        catch (InvalidDataException) { return null; }
    }

    private static Pin? Read(string consoleId, string? text)
    {
        if (text is null) return null;
        try
        {
            if (JsonSerializer.Deserialize<Stored>(text, Json) is not { Url: { } url } stored || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
            if (stored.Certificates is not { } list)
                throw new InvalidDataException($"The setting {Prefix}{consoleId} of this server has no list of the console's certificates; this server cannot read it. Join this server to the console again with a new command from the console's Add a server screen.");
            IReadOnlyList<TrustedCertificate> certificates = [.. list.Select(c => (Fingerprint: Thumbprints.Parse(c.Thumbprint ?? ""), Entry: c)).Where(c => c.Fingerprint is not null)
                .Select(c => new TrustedCertificate(c.Fingerprint!, c.Entry.Added, c.Entry.Expires, c.Entry.Seen))];
            return certificates.Count == 0 ? null : new Pin(consoleId, uri, certificates, stored.JoinedAt);
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// The join step of a server's start: when <c>join-request.yaml</c> is in its data folder, the server joins the console it names (<see cref="JoinClient"/>),
/// keeps the suite certificate the console issued for a key it made (<see cref="DbDataKit.Trust.SuiteTrustFolder"/>), keeps the console as a paired client
/// and its certificate's thumbprint (<see cref="JoinedConsoles"/>), and deletes the request. The server's HTTPS listener
/// is already up, so it answers the console's callback (<see cref="JoinCallbackEndpoint"/>) during the join. A join that is refused or cannot be made
/// leaves the request in place and throws <see cref="ServerJoinException"/>, so the start fails naming the console and its answer.
/// Design: docs/install.md#pairing
/// </summary>
public static class ServerJoin
{
    /// <summary>Where the join request of a server whose data folder is <paramref name="dataFolder"/> is.</summary>
    public static string RequestPath(string dataFolder) => Path.Combine(dataFolder, JoinRequestFile.FileName);

    /// <summary>
    /// The address the console calls a server back at, from the address it listens on: a listener on every address (<c>0.0.0.0</c>, <c>[::]</c>,
    /// <c>*</c>, <c>+</c>) is called at this machine's name; any other is called as it is.
    /// </summary>
    public static Uri AddressFor(Uri listen) =>
        listen.Host is "0.0.0.0" or "[::]" or "::" or "*" or "+" ? new UriBuilder(listen) { Host = Dns.GetHostName(), Path = "" }.Uri : new Uri(listen.GetLeftPart(UriPartial.Authority));

    /// <summary>
    /// Joins the console when a join request waits; null when there is none. <paramref name="self"/> is asked only when there is a request, so a server
    /// that has none does not make a key for nothing. <c>keep</c> keeps what the console handed over about the server's group (its key, its ports) before the console
    /// becomes a client; when it fails, the token is spent, so the request is deleted and the join fails naming what could not be kept. With
    /// <c>trust</c>, the server makes the key of its suite certificate and keeps the certificate the console issues in that folder.
    /// </summary>
    /// <exception cref="JoinRequestFileException">The request cannot be used; the message names the file.</exception>
    /// <exception cref="ServerJoinException">The console refused the join, or could not be reached.</exception>
    public static async Task<JoinedConsole?> RunAsync(string dataFolder, Func<JoiningServer> self, PendingJoins pending, IPairedClientStore clients, JoinedConsoles consoles,
        CancellationToken ct = default, TimeSpan? timeout = null, Action<JoinedConsole>? keep = null, DbDataKit.Outbound.OutboundGate? outbound = null,
        DbDataKit.Trust.SuiteTrustFolder? trust = null)
    {
        var path = RequestPath(dataFolder);
        if (outbound is not null) AddJoinedConsoles(outbound, clients, consoles);
        if (JoinRequestFile.Read(path) is not { } file) return null;
        JoinedConsole joined;
        var console = JoinRequestFile.Text(file.Console);
        // the console a server joins is on its outbound list without being listed: the join goes through the gate, and the list shows it
        outbound?.Add(DbDataKit.Outbound.OutboundReasons.Console, file.Console);
        var me = self();
        // the key of the server's suite certificate is made here and never leaves the server; only its request is sent
        using var suiteKey = trust is null ? null : DbDataKit.Trust.SuiteCredential.NewKey();
        if (suiteKey is not null) me = me with { CertificateRequest = DbDataKit.Trust.SuiteCredential.Request(suiteKey) };
        try { joined = await JoinClient.JoinAsync(file, me, pending, ct, timeout: timeout, outbound: outbound).ConfigureAwait(false); }
        catch (JoinFailedException ex) { throw new ServerJoinException(console, ex.Message, ex.Answer, ex); }
        try
        {
            if (trust is not null && suiteKey is not null && joined.Suite is { } issued) await trust.KeepIssuedAsync(suiteKey, issued, "from the console's answer to the join", file.Console, ct).ConfigureAwait(false);
            keep?.Invoke(joined);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            JoinRequestFile.Delete(path);
            throw new ServerJoinException(console, $"{console} accepted the join, but this server could not keep what it handed over about its group {joined.Group ?? me.InstanceId}, so it does not take the console as a client: {ex.Message} " +
                "The join token is used; make a new command on the console once this is fixed.", null, ex);
        }
        clients.Upsert(joined.AsPairedClient());
        consoles.Save(joined);
        JoinRequestFile.Delete(path);
        return joined;
    }

    /// <summary>Adds the address of each console this server joined earlier (a paired console with a kept pin) to the server's outbound list.</summary>
    public static void AddJoinedConsoles(DbDataKit.Outbound.OutboundGate outbound, IPairedClientStore clients, JoinedConsoles consoles)
    {
        foreach (var client in clients.All().Where(c => c.Kind == ClientKind.Console))
            if (consoles.Find(client.Id) is { } pin) outbound.Add(DbDataKit.Outbound.OutboundReasons.Console, pin.Url);
    }
}
