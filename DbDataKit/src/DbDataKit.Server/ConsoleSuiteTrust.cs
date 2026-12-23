using System.Data.Common;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using DbDataKit.Hosting.Certificates;
using DbDataKit.Secrets;
using DbDataKit.State;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// The <c>suite_trust</c> module of the console's state: every certificate the console issued, by its serial, with when it ends and when it was
/// revoked; and the number of the policy the console publishes, with the policy file's text it was last read from.
/// </summary>
public static class SuiteTrustModule
{
    public const string Name = "suite_trust";

    public static StateModule Module { get; } = new(
        Name,
        StateScopeKind.Install,
        [
            """
            -- A certificate the console issued: its serial (upper-case hex), the SHA-256 of the certificate, the peer's name (dbdatakit:<kind>:<group>:<instance>)
            -- and instance, when it ends, when it was issued and, once its peer was forgotten, when it was revoked.
            CREATE TABLE {table:issued_certificate} (
                serial       {{key}} PRIMARY KEY,
                fingerprint  {{key}} NOT NULL,
                name         {{text}} NOT NULL,
                instance     {{key}} NOT NULL,
                not_after    {{time}} NOT NULL,
                issued_at    {{time}} NOT NULL,
                revoked_at   {{time}} NULL
            );
            CREATE UNIQUE INDEX {index:issued_certificate_by_fingerprint} ON {table:issued_certificate}(fingerprint);
            CREATE INDEX {index:issued_certificate_by_instance} ON {table:issued_certificate}(instance);

            -- The policy the console publishes (one row, id 'current'): its number, the digest of what it says, the text of trust-policy.yaml it was
            -- last read from (published again while the file does not read), and when the console found it was restored from a backup, until a person
            -- confirms the peers it may renew again.
            CREATE TABLE {table:published_policy} (
                id           {{key}} PRIMARY KEY,
                sequence     {{int}} NOT NULL,
                digest       {{key}} NOT NULL,
                rules_text   {{text}} NULL,
                restored_at  {{time}} NULL
            );
            """,
        ]);
}

/// <summary>What the console's trust says now, for its status command and its Monitoring page.</summary>
/// <param name="Root">The SHA-256 of the suite's root.</param>
/// <param name="RootHeld">Whether the root's key is still in the console's secret store, waiting to be exported.</param>
/// <param name="Sequence">The number of the policy the console publishes.</param>
/// <param name="RestoredAt">When the console found it was restored from a backup; null when it was not, or a person confirmed it.</param>
/// <param name="PolicyProblem">Why <c>trust-policy.yaml</c> does not read; null when it does.</param>
/// <param name="Issued">How many certificates the console issued that have not ended.</param>
/// <param name="Revoked">How many of them are revoked.</param>
public sealed record SuiteTrustStatus(string Root, bool RootHeld, long Sequence, DateTimeOffset? RestoredAt, string? PolicyProblem, int Issued, int Revoked);

/// <summary>A peer's call about its certificate that the console refused; the message is what the peer is told.</summary>
public sealed class SuiteTrustRefusedException(string message) : Exception(message);

/// <summary>
/// The console as the suite's authority. At its first start it makes the suite's root, which signs an issuing key and a policy key, and keeps the root's
/// key in its secret store only until a person exports it sealed (<see cref="ExportRootAsync"/>); with that export a person replaces a stolen issuing or
/// policy key (<see cref="ReplaceKeysAsync"/>) and no peer joins again. It issues each peer's certificate at its join and its renewal, records each in
/// its state, revokes the certificates of a peer that is forgotten, and publishes the policy of <c>trust-policy.yaml</c>, numbered and signed with the
/// policy key, with the revocation list, the console's token key and the issuing key's certificate. It holds a certificate of its own (kind
/// <c>console</c>) for its listener for peers.
/// Design: docs/suite-trust.md
/// </summary>
public sealed class ConsoleSuiteTrust : ISuiteIssuer, IDisposable
{
    public static readonly SecretName AuthorityName = new("server", "trust", "authority");
    public static readonly SecretName RootName = new("server", "trust", "root");

    private const string Current = "current";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly StateDatabase _state;
    private readonly ISecretStore _secrets;
    private readonly ISecretProvider _provider;
    private readonly ConsoleKeyStore _keys;
    private readonly string _volume;
    private readonly Func<string?> _consoleThumbprint;
    private readonly Func<IReadOnlyList<string>> _addresses;
    private readonly TimeProvider _clock;
    private readonly RenewalNonces _nonces = new();
    private readonly DbDataKit.Monitoring.INotificationFeed? _alerts;
    private readonly InstanceRegistry? _registry;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SuiteAuthority? _authority;
    private string? _consoleId;
    private (string Fingerprint, SslStreamCertificateContext Context)? _served;

    /// <param name="state">The console's state.</param>
    /// <param name="secrets">The console's secret store, which keeps the suite's keys.</param>
    /// <param name="provider">The same store, read.</param>
    /// <param name="keys">The console's identity: its id names the root, and its token key goes into the policy.</param>
    /// <param name="volume">The console's volume: <c>trust-policy.yaml</c> of its configuration repository and its own <c>trust/</c> folder.</param>
    /// <param name="consoleThumbprint">The SHA-256 of the certificate the console presents on its own listener, which a joining server pins for its other calls.</param>
    /// <param name="addresses">The DNS names and addresses the console's own certificate names.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="alerts">Monitoring's feed, which hears of every peer that joins and every policy change that widens a secret or source read.</param>
    /// <param name="registry">The servers the console manages: the ODBC proxies among them are published with the policy, and a proxy that joins publishes it again.</param>
    public ConsoleSuiteTrust(StateDatabase state, ISecretStore secrets, ISecretProvider provider, ConsoleKeyStore keys, string volume, Func<string?> consoleThumbprint,
        Func<IReadOnlyList<string>> addresses, TimeProvider? clock = null, DbDataKit.Monitoring.INotificationFeed? alerts = null, InstanceRegistry? registry = null)
    {
        _alerts = alerts;
        _registry = registry;
        if (registry is not null)
            registry.Recorded += instance => { if (instance.Kind == SuiteKinds.Proxy) Changed?.Invoke(); };
        _state = state;
        _secrets = secrets;
        _provider = provider;
        _keys = keys;
        _volume = volume;
        _consoleThumbprint = consoleThumbprint;
        _addresses = addresses;
        _clock = clock ?? TimeProvider.System;
        Own = new SuiteTrustFolder(SuiteTrustFolder.In(volume), new SecretStoreSuiteKeys(secrets, provider), _clock);
    }

    public void Dispose()
    {
        _gate.Dispose();
        _publishing.Dispose();
        _authority?.Dispose();
    }

    /// <summary>The console's own trust folder: its certificate for its listener for peers.</summary>
    public SuiteTrustFolder Own { get; }

    /// <summary>
    /// The check of a peer the console calls: its certificate chains to the suite's root through the issuing key, the console issued it, and it is not
    /// revoked, all read from the console's own records.
    /// </summary>
    public SuitePeers Peers() => new(Authority.Root, () => [Authority.Issuing], RevokedList, _clock, IssuedList);

    /// <summary>The console's client for its calls to servers: it presents its own suite certificate and takes only the server it expects.</summary>
    public SuiteClient Client => _client ??= new SuiteClient(Own, Peers);

    private SuiteClient? _client;

    /// <summary>The suite certificates issued to <paramref name="instance"/> (every instance of a group, which shares its id) that have not ended, newest first.</summary>
    public IReadOnlyList<(SuiteName Name, DateTimeOffset IssuedAt, DateTimeOffset NotAfter, bool Revoked)> CertificatesOf(string instance)
    {
        var now = _clock.GetUtcNow();
        return _state.Retry(() =>
        {
            using var connection = _state.OpenConnection();
            using var cmd = _state.Command(SuiteTrustModule.Name, connection,
                "SELECT name, issued_at, not_after, revoked_at FROM {table:issued_certificate} WHERE instance = $instance AND not_after > $now ORDER BY issued_at DESC;");
            using var reader = cmd.Bind(_state, "instance", instance).Bind(_state, "now", now).ExecuteReader();
            var list = new List<(SuiteName, DateTimeOffset, DateTimeOffset, bool)>();
            while (reader.Read())
                if (SuiteName.Parse(reader.GetString(0)) is { } name) list.Add((name, reader.Time(1), reader.Time(2), !reader.IsDBNull(3)));
            return (IReadOnlyList<(SuiteName, DateTimeOffset, DateTimeOffset, bool)>)list;
        });
    }

    /// <summary>The path of the policy file in the console's configuration repository.</summary>
    public string PolicyPath => Path.Combine(_volume, TrustPolicy.FileName);

    /// <summary>Hears that the policy the peers hold changed: a revocation, new keys, a new policy file. The console pushes it to the servers at once.</summary>
    public event Action? Changed;

    private SuiteAuthority Authority => _authority ?? throw new InvalidOperationException("The console's suite authority is not open yet.");

    public string RootFingerprint => Authority.Fingerprint;

    public string RootPem => Authority.Root.ExportCertificatePem();

    public string? ConsoleThumbprint => _consoleThumbprint();

    /// <summary>
    /// Opens the suite's keys, making the root, the issuing key and the policy key at the first start, and makes sure the console's own certificate is
    /// current.
    /// </summary>
    public async Task EnsureAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _consoleId ??= (await _keys.GetOrCreateAsync(ct)).Id;
            if (_authority is null)
            {
                if (await ReadAsync(AuthorityName, ct) is { } stored) _authority = SuiteAuthority.Load(stored);
                else
                {
                    using var root = SuiteRoot.Create(_consoleId, _clock.GetUtcNow());
                    var made = root.MakeAuthority(_clock.GetUtcNow());
                    // the root first: a start that stops between the two writes makes both again, and nothing was issued under the first
                    await WriteAsync(RootName, root.Export(), ct);
                    await WriteAsync(AuthorityName, made.Export(), ct);
                    _authority = made;
                }
            }
            await EnsureOwnAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    // the console's own certificate: issued here, as a peer's is at its join, and renewed at two thirds of its life
    private async Task EnsureOwnAsync(CancellationToken ct)
    {
        SuiteCredential? held = null;
        try { held = await Own.CredentialAsync(ct); }
        catch (InvalidDataException) { /* unreadable: a new one is issued */ }
        using (held)
        {
            var now = _clock.GetUtcNow();
            if (held is not null && !held.RenewalDue(now) && CertificateFingerprint.Of(held.Root) == Authority.Fingerprint
                && CertificateFingerprint.Of(held.Issuing) == CertificateFingerprint.Of(Authority.Issuing))
                return;
        }
        using var key = SuiteCredential.NewKey();
        var name = SuiteName.Of(SuiteKinds.Console, null, _consoleId!);
        using var certificate = Authority.Issue(SuiteCredential.Request(key), name, _addresses(), [], _clock.GetUtcNow());
        Record(certificate, name);
        await Own.KeepAsync(key, certificate, Authority.Issuing, Authority.Root, ct);
    }

    /// <summary>The TLS options of the console's listener for peers: its own certificate with the issuing key's after it, and a client certificate asked for and checked by each route.</summary>
    public async ValueTask<SslServerAuthenticationOptions> ServerOptionsAsync(CancellationToken ct)
    {
        if (_authority is null) await EnsureAsync(ct);
        var current = File.Exists(Path.Combine(Own.Folder, SuiteTrustFolder.CertificateFile))
            ? CertificateFingerprint.Of(X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(Own.Folder, SuiteTrustFolder.CertificateFile))))
            : "";
        if (_served is not { } served || served.Fingerprint != current)
        {
            using var credential = await Own.CredentialAsync(ct) ?? throw new InvalidOperationException("The console holds no suite certificate.");
            _served = served = (CertificateFingerprint.Of(credential.Certificate), credential.ServerContext());
        }
        return new SslServerAuthenticationOptions
        {
            ServerCertificateContext = served.Context,
            ClientCertificateRequired = true,
            // a joining peer has no certificate yet, so none is taken; one that is presented must chain to the suite's root through an issuing key it
            // knows. Whether the console issued it and still stands by it is each route's check, which says why to the peer
            RemoteCertificateValidationCallback = (_, certificate, chain, _) => certificate is null
                || SuitePeers.ChainProblem(certificate as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData()), Authority.Root,
                    [Authority.Issuing, .. SuitePeers.SentBy(chain)], _clock.GetUtcNow()) is null,
        };
    }

    public async Task<SuiteIssued> IssueAsync(byte[] request, SuiteName name, IReadOnlyList<string> addresses, IReadOnlyList<string> ceiling, CancellationToken ct)
    {
        if (_authority is null) await EnsureAsync(ct);
        using var certificate = Authority.Issue(request, name, addresses, ceiling, _clock.GetUtcNow());
        Record(certificate, name);
        _alerts?.Raise(DbDataKit.Monitoring.NotificationKinds.PeerJoined,
            $"The console issued a suite certificate to {name} ({string.Join(", ", addresses)}{(ceiling.Count > 0 ? "; roles up to " + string.Join(", ", ceiling) : "")}), serial {certificate.SerialNumber}.");
        return new SuiteIssued(Convert.ToBase64String(certificate.RawData), Convert.ToBase64String(Authority.Issuing.RawData), Convert.ToBase64String(Authority.Root.RawData),
            await PublishAsync(null, ct));
    }

    /// <summary>
    /// A renewal: <paramref name="caller"/>, the certificate the peer presented, must be one this console issued, not revoked and not ended; the new one
    /// names the same peer, addresses and ceiling. Throws <see cref="SuiteTrustRefusedException"/> saying why not.
    /// </summary>
    public async Task<TrustAnswer> RenewAsync(X509Certificate2? caller, string? request, long? held, RenewalProof? proof, CancellationToken ct)
    {
        var (_, name) = Known(caller);
        if (proof is null) throw new SuiteTrustRefusedException("the renewal carries no proof signed with the peer's current key");
        if (proof.Problem(caller!, request ?? "", _clock.GetUtcNow(), _nonces) is { } unproven) throw new SuiteTrustRefusedException(unproven);
        if (Restored() is { } restored)
            throw new SuiteTrustRefusedException($"the console was restored from a backup (found at {restored:u}), and renews no certificate until a person confirms it with `dbdatakit-console trust restore confirm`");
        if (SuiteAuthority.RequestProblem(request) is { } problem) throw new SuiteTrustRefusedException(problem);
        using var certificate = Authority.Issue(Convert.FromBase64String(request!), name, SuiteCertificates.AddressesOf(caller!), SuiteCertificates.CeilingOf(caller!), _clock.GetUtcNow());
        Record(certificate, name);
        return new TrustAnswer(Convert.ToBase64String(certificate.RawData), Convert.ToBase64String(Authority.Issuing.RawData), Convert.ToBase64String(Authority.Root.RawData),
            await PublishAsync(held, ct));
    }

    /// <summary>The published policy for a peer that presented <paramref name="caller"/>; throws <see cref="SuiteTrustRefusedException"/> when the console did not issue it, or revoked it.</summary>
    public async Task<TrustAnswer> PolicyAsync(X509Certificate2? caller, long? held, CancellationToken ct)
    {
        _ = Known(caller);
        return new TrustAnswer(null, null, null, await PublishAsync(held, ct));
    }

    /// <summary>The peer that presented <paramref name="caller"/>; throws <see cref="SuiteTrustRefusedException"/> when the console did not issue it, revoked it, or it ended.</summary>
    public SuiteName PeerOf(X509Certificate2? caller) => Known(caller).Name;

    private (string Serial, SuiteName Name) Known(X509Certificate2? caller)
    {
        if (caller is null) throw new SuiteTrustRefusedException("the call presented no certificate; it is made with the peer's suite certificate");
        var fingerprint = CertificateFingerprint.Of(caller);
        var row = _state.Retry(() =>
        {
            using var connection = _state.OpenConnection();
            using var cmd = _state.Command(SuiteTrustModule.Name, connection, "SELECT serial, name, not_after, revoked_at FROM {table:issued_certificate} WHERE fingerprint = $f;");
            using var reader = cmd.Bind(_state, "f", fingerprint).ExecuteReader();
            return reader.Read() ? (reader.GetString(0), reader.GetString(1), reader.Time(2), reader.NullableTime(3)) : ((string, string, DateTimeOffset, DateTimeOffset?)?)null;
        });
        if (row is not { } found) throw new SuiteTrustRefusedException("its certificate was not issued by this console; join the peer to the console again");
        if (found.Item4 is { } revoked) throw new SuiteTrustRefusedException($"its certificate ({found.Item2}) was revoked at {revoked:u}: the peer was forgotten on the console");
        if (found.Item3 + SuiteClock.Tolerance < _clock.GetUtcNow()) throw new SuiteTrustRefusedException($"its certificate ({found.Item2}) ended at {found.Item3:u}; join the peer to the console again");
        return (found.Item1, SuiteName.Parse(found.Item2)!);
    }

    private void Record(X509Certificate2 certificate, SuiteName name) => _state.Retry(() =>
    {
        using var connection = _state.OpenConnection();
        using var cmd = _state.Command(SuiteTrustModule.Name, connection,
            "INSERT INTO {table:issued_certificate} (serial, fingerprint, name, instance, not_after, issued_at) VALUES ($serial, $f, $name, $instance, $not_after, $issued_at);");
        cmd.Bind(_state, "serial", certificate.SerialNumber).Bind(_state, "f", CertificateFingerprint.Of(certificate)).Bind(_state, "name", name.ToString())
            .Bind(_state, "instance", name.Instance).Bind(_state, "not_after", new DateTimeOffset(certificate.NotAfter.ToUniversalTime()))
            .Bind(_state, "issued_at", _clock.GetUtcNow()).ExecuteNonQuery();
    });

    /// <summary>
    /// Revokes every certificate of the peer <paramref name="instance"/> (an instance id, a host's id) that has not ended, and tells
    /// <see cref="Changed"/>; the number revoked. The instances of a group share an id, so forgetting the group revokes them all.
    /// </summary>
    public int Revoke(string instance)
    {
        var now = _clock.GetUtcNow();
        var revoked = _state.Retry(() =>
        {
            using var connection = _state.OpenConnection();
            using var cmd = _state.Command(SuiteTrustModule.Name, connection,
                "UPDATE {table:issued_certificate} SET revoked_at = $now WHERE instance = $instance AND revoked_at IS NULL AND not_after > $now;");
            return cmd.Bind(_state, "now", now).Bind(_state, "instance", instance).ExecuteNonQuery();
        });
        if (revoked > 0) Changed?.Invoke();
        return revoked;
    }

    /// <summary>The certificates revoked that have not ended.</summary>
    public IReadOnlyList<RevokedCertificate> RevokedList()
    {
        var now = _clock.GetUtcNow() - SuiteClock.Tolerance;
        return _state.Retry(() =>
        {
            using var connection = _state.OpenConnection();
            using var cmd = _state.Command(SuiteTrustModule.Name, connection,
                "SELECT serial, name, not_after FROM {table:issued_certificate} WHERE revoked_at IS NOT NULL AND not_after > $now ORDER BY serial;");
            using var reader = cmd.Bind(_state, "now", now).ExecuteReader();
            var list = new List<RevokedCertificate>();
            while (reader.Read()) list.Add(new RevokedCertificate(reader.GetString(0), reader.GetString(1), reader.Time(2)));
            return (IReadOnlyList<RevokedCertificate>)list;
        });
    }

    /// <summary>The certificates issued that have not ended and are not revoked: the list every peer checks a peer's certificate against.</summary>
    public IReadOnlyList<IssuedCertificate> IssuedList()
    {
        var now = _clock.GetUtcNow() - SuiteClock.Tolerance;
        return _state.Retry(() =>
        {
            using var connection = _state.OpenConnection();
            using var cmd = _state.Command(SuiteTrustModule.Name, connection,
                "SELECT serial, name FROM {table:issued_certificate} WHERE revoked_at IS NULL AND not_after > $now ORDER BY serial;");
            using var reader = cmd.Bind(_state, "now", now).ExecuteReader();
            var list = new List<IssuedCertificate>();
            while (reader.Read())
                if (SuiteName.Parse(reader.GetString(1)) is { } name) list.Add(new IssuedCertificate(reader.GetString(0), name.Kind, name.Group));
            return (IReadOnlyList<IssuedCertificate>)list;
        });
    }

    /// <summary>
    /// The policy as published now, signed with the policy key. Its number grows whenever what it says changes, and is never below the current time in
    /// seconds since 1970, so a console restored from a backup publishes above anything published before it. <paramref name="held"/> is the number a peer
    /// holds; one above the console's own means the console was restored, so it asks a person before it renews any certificate.
    /// </summary>
    public async Task<string> PublishAsync(long? held, CancellationToken ct)
    {
        var consoleKey = Base64Url.Encode((await _keys.GetOrCreateAsync(ct)).Key.PublicKey);
        // one publish at a time: two that both find no row would both insert it
        await _publishing.WaitAsync(ct);
        try { return Publish(held, consoleKey); }
        finally { _publishing.Release(); }
    }

    private readonly SemaphoreSlim _publishing = new(1, 1);

    private string Publish(long? held, string consoleKey)
    {
        var row = ReadRow();
        var (policy, text, _) = ReadPolicyFile(row?.RulesText);
        var revoked = RevokedList();
        var issued = IssuedList();
        var proxies = Proxies();
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new { zones = policy.Zones, rules = policy.Rules, stale = policy.StaleDays, revoked = revoked.Select(r => r.Serial), issued = issued.Select(i => i.Serial), consoleKey,
                issuing = CertificateFingerprint.Of(Authority.Issuing), proxies }, Json)))).ToLowerInvariant();
        var now = _clock.GetUtcNow();
        var sequence = row?.Sequence ?? 0;
        var restored = row?.RestoredAt;
        var changed = row is null || row.Value.Digest != digest || row.Value.RulesText != text;
        if (row is null || row.Value.Digest != digest) sequence = Math.Max(sequence + 1, now.ToUnixTimeSeconds());
        if (held is { } h && h >= sequence)
        {
            sequence = Math.Max(h + 1, now.ToUnixTimeSeconds());
            restored ??= now;
            changed = true;
        }
        if (row is { RulesText: var before } && before != text && text is not null) AlertWidened(before, policy);
        if (changed) WriteRow(sequence, digest, text, restored, insert: row is null);
        return PublishedPolicy.Sign(Authority, sequence, now, policy, revoked, consoleKey, issued, proxies);
    }

    /// <summary>The ODBC proxies the console manages whose join told their Flight listener: the list a connection names its proxy from.</summary>
    public IReadOnlyList<JoinedProxy> Proxies()
    {
        if (_registry is null) return [];
        IReadOnlyList<RegisteredInstance> all;
        try { all = _registry.All(); }
        // an instances.yaml the console cannot read is named by its server list and its start; the policy is still published, without proxies
        catch (InvalidDataException) { return []; }
        return [.. all.Select(i => i.AsProxy()).OfType<JoinedProxy>().OrderBy(p => p.Instance, StringComparer.Ordinal)];
    }

    // a Monitoring alert naming each secret or source read the new policy grants that the one before did not
    private void AlertWidened(string? before, TrustPolicy after)
    {
        if (_alerts is null) return;
        TrustPolicy old;
        try { old = before is null ? TrustPolicy.Empty : TrustPolicy.Read(before, TrustPolicy.FileName); }
        catch (TrustPolicyException) { old = TrustPolicy.Empty; }
        var widened = Grants(after).Except(Grants(old)).ToList();
        if (widened.Count > 0)
            _alerts.Raise(DbDataKit.Monitoring.NotificationKinds.PolicyWidened, $"The trust policy now lets {string.Join("; ", widened)}.");
    }

    private static IEnumerable<string> Grants(TrustPolicy policy) => policy.Rules.SelectMany(r =>
        r.ReadSecrets is { } paths ? paths.Select(p => $"{r.Caller} read the secret {p}")
        : r.ReadSource is { } source ? [$"{r.Caller} read the source {source} through {r.Proxy?.ToString() ?? "any proxy"}"]
        : []);

    /// <summary>Asks for the policy to be published to every peer now: a change the console made to the policy file itself (a link of two groups).</summary>
    public void Republish() => Changed?.Invoke();

    /// <summary>The text of <c>trust-policy.yaml</c> as it is on disk (empty when there is none) and why it does not read, or null when it does.</summary>
    public (string Text, string? Problem) PolicyText()
    {
        var (_, text, problem) = ReadPolicyFile(null);
        return (problem is null ? text ?? "" : File.ReadAllText(PolicyPath), problem);
    }

    /// <summary>
    /// Replaces <c>trust-policy.yaml</c> with <paramref name="text"/> when it reads as a policy, and publishes it to every peer; returns why not
    /// otherwise, naming the line, and writes nothing.
    /// </summary>
    public string? SavePolicy(string text)
    {
        try { TrustPolicy.Read(text, TrustPolicy.FileName); }
        catch (TrustPolicyException ex) { return ex.Message; }
        File.WriteAllText(PolicyPath, text);
        Changed?.Invoke();
        return null;
    }

    // trust-policy.yaml as it reads now; while it does not read, the text it last read from
    private (TrustPolicy Policy, string? Text, string? Problem) ReadPolicyFile(string? lastGood)
    {
        if (!File.Exists(PolicyPath)) return (TrustPolicy.Empty, null, null);
        try
        {
            var text = File.ReadAllText(PolicyPath);
            return (TrustPolicy.Read(text, TrustPolicy.FileName), text, null);
        }
        catch (Exception ex) when (ex is TrustPolicyException or IOException)
        {
            var kept = lastGood is null ? TrustPolicy.Empty : TrustPolicy.Read(lastGood, TrustPolicy.FileName);
            return (kept, lastGood, ex.Message);
        }
    }

    private (long Sequence, string Digest, string? RulesText, DateTimeOffset? RestoredAt)? ReadRow() => _state.Retry(() =>
    {
        using var connection = _state.OpenConnection();
        using var cmd = _state.Command(SuiteTrustModule.Name, connection, "SELECT sequence, digest, rules_text, restored_at FROM {table:published_policy} WHERE id = $id;");
        using var reader = cmd.Bind(_state, "id", Current).ExecuteReader();
        return reader.Read()
            ? (reader.Int64(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.NullableTime(3))
            : ((long, string, string?, DateTimeOffset?)?)null;
    });

    private void WriteRow(long sequence, string digest, string? text, DateTimeOffset? restored, bool insert) => _state.Retry(() =>
    {
        using var connection = _state.OpenConnection();
        using var cmd = _state.Command(SuiteTrustModule.Name, connection, insert
            ? "INSERT INTO {table:published_policy} (id, sequence, digest, rules_text, restored_at) VALUES ($id, $sequence, $digest, $text, $restored);"
            : "UPDATE {table:published_policy} SET sequence = $sequence, digest = $digest, rules_text = $text, restored_at = $restored WHERE id = $id;");
        cmd.Bind(_state, "id", Current).Bind(_state, "sequence", sequence).Bind(_state, "digest", digest).Bind(_state, "text", text, System.Data.DbType.String)
            .Bind(_state, "restored", restored, System.Data.DbType.DateTimeOffset).ExecuteNonQuery();
    });

    /// <summary>When the console found it was restored from a backup, until a person confirms it; null otherwise.</summary>
    public DateTimeOffset? Restored() => ReadRow()?.RestoredAt;

    /// <summary>A person's word that the peers the console renews after a restore may be renewed: anything forgotten since the backup is forgotten again first.</summary>
    public bool ConfirmRestore()
    {
        if (ReadRow() is not { RestoredAt: not null } row) return false;
        WriteRow(row.Sequence, row.Digest, row.RulesText, null, insert: false);
        return true;
    }

    /// <summary>What the console's trust says now.</summary>
    public async Task<SuiteTrustStatus> StatusAsync(CancellationToken ct = default)
    {
        if (_authority is null) await EnsureAsync(ct);
        var row = ReadRow();
        var (_, _, problem) = ReadPolicyFile(row?.RulesText);
        var now = _clock.GetUtcNow();
        var (issued, revoked) = _state.Retry(() =>
        {
            using var connection = _state.OpenConnection();
            using var cmd = _state.Command(SuiteTrustModule.Name, connection,
                "SELECT revoked_at FROM {table:issued_certificate} WHERE not_after > $now;");
            using var reader = cmd.Bind(_state, "now", now).ExecuteReader();
            int all = 0, gone = 0;
            while (reader.Read())
            {
                all++;
                if (!reader.IsDBNull(0)) gone++;
            }
            return (all, gone);
        });
        return new SuiteTrustStatus(Authority.Fingerprint, await ReadAsync(RootName, ct) is not null, row?.Sequence ?? 0, row?.RestoredAt, problem, issued, revoked);
    }

    /// <summary>
    /// The suite's root sealed under <paramref name="passphrase"/>, and the root's key taken out of the console's secret store. Throws
    /// <see cref="InvalidOperationException"/> when the console no longer holds it.
    /// </summary>
    public async Task<string> ExportRootAsync(string passphrase, CancellationToken ct = default)
    {
        if (await ReadAsync(RootName, ct) is not { } held)
            throw new InvalidOperationException("This console no longer holds the suite's root: it was exported. The export file is where it is kept.");
        using var root = SuiteRoot.Load(held);
        var sealedText = root.ExportSealed(passphrase);
        await _secrets.DeleteAsync(RootName, ct);
        return sealedText;
    }

    /// <summary>
    /// Makes a new issuing key and policy key with the root in <paramref name="sealedText"/> (an <see cref="ExportRootAsync"/> file): what a person does
    /// when the console's keys were stolen. The peers renew at their next check, as their certificates chain through an issuing key the policy no longer
    /// lists. Throws <see cref="InvalidDataException"/> when the file or the passphrase is not right, or the root is another suite's.
    /// </summary>
    public async Task ReplaceKeysAsync(string sealedText, string passphrase, CancellationToken ct = default)
    {
        using var root = SuiteRoot.Load(sealedText, passphrase);
        if (_authority is null) await EnsureAsync(ct);
        if (root.Fingerprint != Authority.Fingerprint)
            throw new InvalidDataException($"The root in the file is {Thumbprints.Format(root.Fingerprint)}; this suite's is {Thumbprints.Format(Authority.Fingerprint)}.");
        var made = root.MakeAuthority(_clock.GetUtcNow());
        await WriteAsync(AuthorityName, made.Export(), ct);
        var old = _authority;
        _authority = made;
        old?.Dispose();
        await EnsureAsync(ct);
        Changed?.Invoke();
    }

    private async Task<string?> ReadAsync(SecretName name, CancellationToken ct)
    {
        using var value = await _provider.TryResolveAsync(name.ToRef(), ct);
        return value is null || value.IsEmpty ? null : value.RevealString();
    }

    private async Task WriteAsync(SecretName name, string text, CancellationToken ct)
    {
        using var value = SecretValue.From(text);
        await _secrets.SetAsync(name, value, ct);
    }
}
