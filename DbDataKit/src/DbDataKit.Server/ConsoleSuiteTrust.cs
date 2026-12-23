using System.Data.Common;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DbDataKit.Hosting.Certificates;
using DbDataKit.Secrets;
using DbDataKit.Signer;
using DbDataKit.State;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// The <c>suite_trust</c> module of the console's state, as the console kept its trust before the signer: every certificate it issued and the number of
/// the policy it published. The console writes it no more; at its start it hands what the tables hold to a signer that keeps no records yet
/// (<see cref="ConsoleSuiteTrust.EnsureAsync"/>), so the peers it issued keep renewing.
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
/// <param name="RootHeld">Whether the root's key is still in the signer's secret store, waiting to be exported.</param>
/// <param name="Sequence">The number of the policy the signer signs.</param>
/// <param name="RestoredAt">When the signer found its records were restored from a backup; null when they were not, or a person confirmed it.</param>
/// <param name="PolicyProblem">Why <c>trust-policy.yaml</c> does not read; null when it does.</param>
/// <param name="Issued">How many certificates the signer issued that have not ended.</param>
/// <param name="Revoked">How many of them are revoked.</param>
/// <param name="Signer">Where the signer runs, as a sentence names it.</param>
public sealed record SuiteTrustStatus(string Root, bool RootHeld, long Sequence, DateTimeOffset? RestoredAt, string? PolicyProblem, int Issued, int Revoked, string Signer);

/// <summary>A peer's call about its certificate that the console refused; the message is what the peer is told.</summary>
public sealed class SuiteTrustRefusedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The console's side of the suite's trust. The keys are the signer's (<see cref="SuiteSigner"/>), which the console reaches through
/// <see cref="SignerClient"/>: the console records each join token it makes with the signer, hands it each join and renewal to issue, asks it to
/// revoke a forgotten peer's certificates and to sign the policy of <c>trust-policy.yaml</c>, and passes on what it issues and signs. The console
/// keeps its own certificate (kind <c>console</c>) for its listener for peers, and checks a peer that calls it against the last policy the signer
/// signed: its root, issuing key, issued list and revocation list.
/// Design: docs/suite-trust.md
/// </summary>
public sealed class ConsoleSuiteTrust : ISuiteIssuer, IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly StateDatabase _state;
    private readonly SignerClient _signer;
    private readonly ConsoleKeyStore _keys;
    private readonly string _volume;
    private readonly Func<string?> _consoleThumbprint;
    private readonly Func<IReadOnlyList<string>> _addresses;
    private readonly TimeProvider _clock;
    private readonly DbDataKit.Monitoring.INotificationFeed? _alerts;
    private readonly InstanceRegistry? _registry;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _publishing = new(1, 1);
    private readonly IDisposable? _owned;
    private SignerAuthority? _authority;
    private string? _consoleId;
    private (string Fingerprint, SslStreamCertificateContext Context)? _served;
    private PublishedPolicy? _published;
    private bool _adopted;
    private IReadOnlyList<SignerCertificate> _certificates = [];

    /// <param name="state">The console's state: the tables the console kept its trust in before the signer, handed to the signer once.</param>
    /// <param name="signer">The signer.</param>
    /// <param name="secrets">The console's secret store, which keeps the key of its own certificate.</param>
    /// <param name="provider">The same store, read.</param>
    /// <param name="keys">The console's identity: its id names its certificate, and its token key goes into the policy.</param>
    /// <param name="volume">The console's volume: <c>trust-policy.yaml</c> of its configuration repository and its own <c>trust/</c> folder.</param>
    /// <param name="consoleThumbprint">The SHA-256 of the certificate the console presents on its own listener, which a joining server pins for its other calls.</param>
    /// <param name="addresses">The DNS names and addresses the console's own certificate names.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="alerts">Monitoring's feed, which hears of every peer that joins and every policy change that widens a secret or source read.</param>
    /// <param name="owned">What this object disposes with itself: a signer in this process that it opened.</param>
    /// <param name="registry">The servers the console manages: the ODBC proxies among them are published with the policy, and a proxy that joins publishes it again.</param>
    public ConsoleSuiteTrust(StateDatabase state, SignerClient signer, ISecretStore secrets, ISecretProvider provider, ConsoleKeyStore keys, string volume,
        Func<string?> consoleThumbprint, Func<IReadOnlyList<string>> addresses, TimeProvider? clock = null, DbDataKit.Monitoring.INotificationFeed? alerts = null,
        IDisposable? owned = null, InstanceRegistry? registry = null)
    {
        _owned = owned;
        _alerts = alerts;
        _registry = registry;
        if (registry is not null)
            registry.Recorded += instance => { if (instance.Kind == SuiteKinds.Proxy) Changed?.Invoke(); };
        _state = state;
        _signer = signer;
        _keys = keys;
        _volume = volume;
        _consoleThumbprint = consoleThumbprint;
        _addresses = addresses;
        _clock = clock ?? TimeProvider.System;
        Own = new SuiteTrustFolder(SuiteTrustFolder.In(volume), new SecretStoreSuiteKeys(secrets, provider), _clock);
    }

    /// <summary>
    /// The signer in the console's own process, over the console's secret store and the folder <c>signer</c> of its volume: what a console that runs
    /// outside a host service uses, and its command line.
    /// </summary>
    public static SuiteSigner LocalSigner(ISecretStore secrets, ISecretProvider provider, string volume, TimeProvider? clock = null) =>
        new(secrets, provider, Path.Combine(volume, SignerFolder), clock);

    /// <summary>The folder of the console's volume that holds the records of a signer in the console's process.</summary>
    public const string SignerFolder = "signer";

    public void Dispose()
    {
        _gate.Dispose();
        _publishing.Dispose();
        _authority?.Dispose();
        _owned?.Dispose();
    }

    /// <summary>The console's own trust folder: its certificate for its listener for peers.</summary>
    public SuiteTrustFolder Own { get; }

    /// <summary>The signer, as the console reaches it.</summary>
    public SignerClient Signer => _signer;

    /// <summary>
    /// The check of a peer the console calls or is called by: its certificate chains to the suite's root through the issuing key, is on the signer's
    /// list of issued certificates and not on its revocation list, as the last policy the signer signed says.
    /// </summary>
    public SuitePeers Peers() => new(Authority.Root, () => [Authority.Issuing], RevokedList, _clock, IssuedList);

    /// <summary>The console's client for its calls to servers: it presents its own suite certificate and takes only the server it expects.</summary>
    public SuiteClient Client => _client ??= new SuiteClient(Own, Peers);

    private SuiteClient? _client;

    /// <summary>The suite certificates issued to <paramref name="instance"/> (every instance of a group, which shares its id) that have not ended, newest first.</summary>
    public IReadOnlyList<(SuiteName Name, DateTimeOffset IssuedAt, DateTimeOffset NotAfter, bool Revoked)> CertificatesOf(string instance)
    {
        var list = new List<(SuiteName, DateTimeOffset, DateTimeOffset, bool)>();
        foreach (var c in _certificates)
            if (c.Instance == instance && c.NotAfter > _clock.GetUtcNow() && SuiteName.Parse(c.Name) is { } name) list.Add((name, c.IssuedAt, c.NotAfter, c.RevokedAt is not null));
        return list;
    }

    /// <summary>The path of the policy file in the console's configuration repository.</summary>
    public string PolicyPath => Path.Combine(_volume, TrustPolicy.FileName);

    /// <summary>Hears that the policy the peers hold changed: a revocation, new keys, a new policy file. The console pushes it to the servers at once.</summary>
    public event Action? Changed;

    private SignerAuthority Authority => _authority ?? throw new InvalidOperationException("The console has not reached the signer yet.");

    public string RootFingerprint => Authority.Fingerprint;

    public string RootPem => Authority.Root.ExportCertificatePem();

    public string? ConsoleThumbprint => _consoleThumbprint();

    /// <summary>
    /// Reads the suite's root and keys from the signer, hands it what the console kept before the signer when it keeps nothing yet, makes sure the
    /// console's own certificate is current, and has the policy signed once so the console knows the issued and revoked certificates.
    /// </summary>
    public async Task EnsureAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _consoleId ??= (await _keys.GetOrCreateAsync(ct)).Id;
            var authority = await Refused(() => _signer.AuthorityAsync(ct));
            if (_authority is null || _authority.Fingerprint != authority.Fingerprint || !_authority.Issuing.RawData.AsSpan().SequenceEqual(authority.Issuing.RawData))
            {
                var old = _authority;
                _authority = authority;
                old?.Dispose();
            }
            else authority.Dispose();
            if (!_adopted)
            {
                await AdoptAsync(ct);
                _adopted = true;
            }
            await EnsureOwnAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
        if (_published is null) await PublishAsync(null, ct);
    }

    // the certificates and the policy's number the console kept in its state before the signer, handed to a signer that keeps no records yet
    private async Task AdoptAsync(CancellationToken ct)
    {
        var status = await Refused(() => _signer.StatusAsync(ct));
        if (status.AdoptedAt is not null || status.Sequence != 0 || (status.Revoked ?? 0) != 0) return;
        if ((await Refused(() => _signer.CertificatesAsync(null, ct))).Count > 0) return;
        var (certificates, policy) = _state.Retry(() =>
        {
            using var connection = _state.OpenConnection();
            var list = new List<SignerCertificateRow>();
            using (var cmd = _state.Command(SuiteTrustModule.Name, connection, "SELECT serial, fingerprint, name, instance, not_after, issued_at, revoked_at FROM {table:issued_certificate};"))
            using (var reader = cmd.ExecuteReader())
                while (reader.Read())
                    list.Add(new SignerCertificateRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.Time(4), reader.Time(5), reader.NullableTime(6)));
            using var row = _state.Command(SuiteTrustModule.Name, connection, "SELECT sequence, digest, rules_text, restored_at FROM {table:published_policy} WHERE id = 'current';");
            using var read = row.ExecuteReader();
            var kept = read.Read() ? new SignerAdoption(null, read.Int64(0), read.GetString(1), read.IsDBNull(2) ? null : read.GetString(2), read.NullableTime(3)) : null;
            return (list, kept);
        });
        if (certificates.Count == 0 && policy is null) return;
        await Refused(async () =>
        {
            await _signer.AdoptAsync(new SignerAdoption([.. certificates], policy?.Sequence, policy?.Digest, policy?.PolicyText, policy?.RestoredAt), ct);
            return 0;
        });
    }

    // the console's own certificate: issued by the signer the first time, and renewed like a peer's at two thirds of its life, or when the signer's
    // keys were replaced
    private async Task EnsureOwnAsync(CancellationToken ct)
    {
        SuiteCredential? held = null;
        try { held = await Own.CredentialAsync(ct); }
        catch (InvalidDataException) { /* unreadable: a new one is asked for */ }
        using (held)
        {
            var now = _clock.GetUtcNow();
            if (held is not null && !held.RenewalDue(now) && CertificateFingerprint.Of(held.Root) == Authority.Fingerprint
                && CertificateFingerprint.Of(held.Issuing) == CertificateFingerprint.Of(Authority.Issuing))
                return;
            using var key = SuiteCredential.NewKey();
            var request = SuiteCredential.Request(key);
            SuiteIssued issued;
            if (held is not null)
            {
                var text = Convert.ToBase64String(request);
                issued = await Refused(() => _signer.RenewAsync(held.Certificate, text, held.Prove(text, now), ct));
            }
            else issued = await Refused(() => _signer.ConsoleAsync(_consoleId!, request, _addresses(), ct));
            using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Certificate));
            await Own.KeepAsync(key, certificate, Authority.Issuing, Authority.Root, ct);
        }
    }

    // a call to the signer, its refusal turned into the console's: the message is the signer's reason
    private static async Task<T> Refused<T>(Func<Task<T>> call)
    {
        try { return await call(); }
        catch (SignerRefusedException ex) { throw new SuiteTrustRefusedException(ex.Message, ex); }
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
            // knows. Whether the signer issued it and still stands by it is each route's check, which says why to the peer
            RemoteCertificateValidationCallback = (_, certificate, chain, _) => certificate is null
                || SuitePeers.ChainProblem(certificate as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData()), Authority.Root,
                    [Authority.Issuing, .. SuitePeers.SentBy(chain)], _clock.GetUtcNow()) is null,
        };
    }

    public async Task RecordTokenAsync(SuiteToken token, CancellationToken ct)
    {
        if (_authority is null) await EnsureAsync(ct);
        await Refused(async () => { await _signer.RecordTokenAsync(token, ct); return 0; });
    }

    public async Task CancelTokenAsync(string verifier, CancellationToken ct)
    {
        if (_authority is null) await EnsureAsync(ct);
        await Refused(async () => { await _signer.CancelTokenAsync(verifier, ct); return 0; });
    }

    /// <summary>
    /// A certificate for a join: the signer checks the join's proof against the token it recorded and issues for the token's kind, group and ceiling. A
    /// join the signer refuses throws <see cref="SuiteIssueException"/> with its reason.
    /// </summary>
    public async Task<SuiteIssued> IssueAsync(SuiteJoinClaim claim, CancellationToken ct)
    {
        if (_authority is null) await EnsureAsync(ct);
        SuiteIssued issued;
        try
        {
            issued = claim.EvidenceKind switch
            {
                SuiteJoinClaim.ServerJoin => await _signer.JoinAsync(JsonSerializer.Deserialize<DbDataKit.Web.Trust.JoinRequest>(claim.Evidence, Json)!, claim.Name, ct),
                SuiteJoinClaim.HostJoin => await _signer.HostJoinAsync(JsonSerializer.Deserialize<HostJoinRequest>(claim.Evidence, Json)!, claim.Name, ct),
                _ => throw new SuiteIssueException($"the signer issues for a server's or a machine's join, not a {claim.EvidenceKind}"),
            };
        }
        catch (SignerRefusedException ex) { throw new SuiteIssueException("the signer refused it: " + ex.Message, ex); }
        _alerts?.Raise(DbDataKit.Monitoring.NotificationKinds.PeerJoined,
            $"The signer issued a suite certificate to {claim.Name} ({string.Join(", ", claim.Addresses)}{(claim.Ceiling.Count > 0 ? "; roles up to " + string.Join(", ", claim.Ceiling) : "")}).");
        return issued with { Policy = await PublishAsync(null, ct) };
    }

    /// <summary>
    /// A renewal: <paramref name="caller"/>, the certificate the peer presented, must be one the signer issued, not revoked and not ended, and the request
    /// signed with its key; the signer decides. Throws <see cref="SuiteTrustRefusedException"/> saying why not.
    /// </summary>
    public async Task<TrustAnswer> RenewAsync(X509Certificate2? caller, string? request, long? held, RenewalProof? proof, CancellationToken ct)
    {
        _ = Known(caller);
        if (proof is null) throw new SuiteTrustRefusedException("the renewal carries no proof signed with the peer's current key");
        var issued = await Refused(() => _signer.RenewAsync(caller!, request, proof, ct));
        return new TrustAnswer(issued.Certificate, issued.Issuing, issued.Authority, await PublishAsync(held, ct));
    }

    /// <summary>The published policy for a peer that presented <paramref name="caller"/>; throws <see cref="SuiteTrustRefusedException"/> when the signer did not issue it, or revoked it.</summary>
    public async Task<TrustAnswer> PolicyAsync(X509Certificate2? caller, long? held, CancellationToken ct)
    {
        _ = Known(caller);
        return new TrustAnswer(null, null, null, await PublishAsync(held, ct));
    }

    /// <summary>The peer that presented <paramref name="caller"/>; throws <see cref="SuiteTrustRefusedException"/> when the signer did not issue it, revoked it, or it ended.</summary>
    public SuiteName PeerOf(X509Certificate2? caller) => Known(caller);

    // the check of the last policy the signer signed: the certificate's serial on its issued list and not on its revocation list, and not ended
    private SuiteName Known(X509Certificate2? caller)
    {
        if (caller is null) throw new SuiteTrustRefusedException("the call presented no certificate; it is made with the peer's suite certificate");
        var name = SuiteCertificates.NameOf(caller) ?? throw new SuiteTrustRefusedException("its certificate names no peer of the suite");
        if (RevokedList().FirstOrDefault(r => r.Serial == caller.SerialNumber) is { } revoked)
            throw new SuiteTrustRefusedException($"its certificate ({revoked.Name}) was revoked: the peer was forgotten on the console");
        if (!IssuedList().Any(i => i.Serial == caller.SerialNumber)) throw new SuiteTrustRefusedException("its certificate was not issued by this suite's signer; join the peer to the console again");
        if (new DateTimeOffset(caller.NotAfter.ToUniversalTime()) + SuiteClock.Tolerance < _clock.GetUtcNow())
            throw new SuiteTrustRefusedException($"its certificate ({name}) ended at {caller.NotAfter.ToUniversalTime():u}; join the peer to the console again");
        return name;
    }

    /// <summary>
    /// Revokes every certificate of the peer <paramref name="instance"/> (an instance id, a host's id) that has not ended, has the policy signed again
    /// with the new revocation list, and tells <see cref="Changed"/>; the number revoked. The instances of a group share an id, so forgetting the group
    /// revokes them all.
    /// </summary>
    public async Task<int> RevokeAsync(string instance, CancellationToken ct = default)
    {
        if (_authority is null) await EnsureAsync(ct);
        var revoked = await Refused(() => _signer.RevokeAsync(instance, ct));
        if (revoked > 0)
        {
            await PublishAsync(null, ct);
            Changed?.Invoke();
        }
        return revoked;
    }

    /// <summary>The certificates revoked that have not ended, as the last policy the signer signed lists them.</summary>
    public IReadOnlyList<RevokedCertificate> RevokedList() => _published?.Revoked ?? [];

    /// <summary>The certificates issued that have not ended and are not revoked, as the last policy the signer signed lists them.</summary>
    public IReadOnlyList<IssuedCertificate> IssuedList() => _published?.Certificates ?? [];

    /// <summary>
    /// The policy as the signer signs it now, of <c>trust-policy.yaml</c> (or, while the file does not read, the text the signer signed last), with the
    /// console's token key. <paramref name="held"/> is the number a peer holds; one above the signer's own means the signer's records were restored.
    /// </summary>
    public async Task<string> PublishAsync(long? held, CancellationToken ct)
    {
        var consoleKey = Base64Url.Encode((await _keys.GetOrCreateAsync(ct)).Key.PublicKey);
        await _publishing.WaitAsync(ct);
        try
        {
            var (_, text, _) = ReadPolicyFile();
            var signed = await Refused(() => _signer.PublishAsync(text, consoleKey, held, ct, Proxies()));
            _published = PublishedPolicy.Verify(signed.Text, Authority.Root, _signer.Channel.Where, _clock.GetUtcNow());
            _certificates = await Refused(() => _signer.CertificatesAsync(null, ct));
            if (signed.Widened.Count > 0)
                _alerts?.Raise(DbDataKit.Monitoring.NotificationKinds.PolicyWidened, $"The trust policy now lets {string.Join("; ", signed.Widened)}.");
            _restoredAt = signed.RestoredAt;
            return signed.Text;
        }
        finally { _publishing.Release(); }
    }

    private DateTimeOffset? _restoredAt;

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

    /// <summary>Asks for the policy to be published to every peer now: a change the console made to the policy file itself (a link of two groups).</summary>
    public void Republish() => Changed?.Invoke();

    /// <summary>The text of <c>trust-policy.yaml</c> as it is on disk (empty when there is none) and why it does not read, or null when it does.</summary>
    public (string Text, string? Problem) PolicyText()
    {
        var (_, text, problem) = ReadPolicyFile();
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

    // trust-policy.yaml as it reads now: its text when it reads, null when there is none or it does not read, and why not
    private (TrustPolicy Policy, string? Text, string? Problem) ReadPolicyFile()
    {
        if (!File.Exists(PolicyPath)) return (TrustPolicy.Empty, null, null);
        try
        {
            var text = File.ReadAllText(PolicyPath);
            return (TrustPolicy.Read(text, TrustPolicy.FileName), text, null);
        }
        catch (Exception ex) when (ex is TrustPolicyException or IOException)
        {
            return (TrustPolicy.Empty, null, ex.Message);
        }
    }

    /// <summary>When the signer found its records were restored from a backup, until a person confirms it on the signer's machine; null otherwise.</summary>
    public DateTimeOffset? Restored() => _restoredAt;

    /// <summary>What the console's trust says now.</summary>
    public async Task<SuiteTrustStatus> StatusAsync(CancellationToken ct = default)
    {
        if (_authority is null) await EnsureAsync(ct);
        var status = await Refused(() => _signer.StatusAsync(ct));
        var (_, _, problem) = ReadPolicyFile();
        var now = _clock.GetUtcNow();
        var certificates = await Refused(() => _signer.CertificatesAsync(null, ct));
        return new SuiteTrustStatus(Authority.Fingerprint, status.RootHeld == true, status.Sequence ?? 0, status.RestoredAt, problem,
            certificates.Count(c => c.NotAfter > now), certificates.Count(c => c.NotAfter > now && c.RevokedAt is not null), _signer.Channel.Where);
    }

    /// <summary>
    /// The signer in the console's process, for the commands that only the signer's machine runs; throws <see cref="InvalidOperationException"/> when
    /// it runs in its own container, whose commands are the host's (<c>dbdatakit signer ...</c>).
    /// </summary>
    public async Task<SuiteSigner> MachineAsync(CancellationToken ct = default) => _signer.Channel switch
    {
        LocalSignerChannel local => local.Signer,
        ConsoleSignerChannel chosen => await chosen.LocalAsync(ct),
        var other => throw new InvalidOperationException($"The signer runs apart from the console ({other.Where}); run this command on the signer's machine: `dbdatakit signer ...`."),
    };

    /// <summary>
    /// The suite's root sealed under <paramref name="passphrase"/>, and the root's key taken out of the signer's secret store. Throws
    /// <see cref="InvalidOperationException"/> when the signer no longer holds it, or runs apart from the console.
    /// </summary>
    public async Task<string> ExportRootAsync(string passphrase, CancellationToken ct = default) => await (await MachineAsync(ct)).ExportRootAsync(passphrase, ct);

    /// <summary>
    /// Makes a new issuing key and policy key with the root in <paramref name="sealedText"/> (an <see cref="ExportRootAsync"/> file): what a person does
    /// when the keys were stolen. The peers renew at their next check, as their certificates chain through an issuing key the policy no longer lists.
    /// Throws <see cref="InvalidDataException"/> when the file or the passphrase is not right, or the root is another suite's.
    /// </summary>
    public async Task ReplaceKeysAsync(string sealedText, string passphrase, CancellationToken ct = default)
    {
        await (await MachineAsync(ct)).ReplaceKeysAsync(sealedText, passphrase, ct);
        await EnsureAsync(ct);
        await PublishAsync(null, ct);
        Changed?.Invoke();
    }

    /// <summary>A person's word that the signer may renew again after its records were restored; false when they were not.</summary>
    public async Task<bool> ConfirmRestoreAsync(CancellationToken ct = default) => await (await MachineAsync(ct)).ConfirmRestoreAsync(ct);
}
