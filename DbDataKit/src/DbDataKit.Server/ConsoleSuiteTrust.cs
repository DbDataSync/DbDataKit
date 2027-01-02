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
public sealed class ConsoleSuiteTrust : ISuiteIssuer, IConsoleKeys, IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SignerClient _signer;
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
    private IReadOnlyList<SignerCertificate> _certificates = [];

    /// <param name="signer">The signer.</param>
    /// <param name="secrets">The console's secret store, which keeps the key of its own certificate.</param>
    /// <param name="provider">The same store, read.</param>
    /// <param name="volume">The console's volume: <c>trust-policy.yaml</c> of its configuration repository and its own <c>trust/</c> folder.</param>
    /// <param name="consoleThumbprint">The SHA-256 of the certificate the console presents on its own listener, which a joining server pins for its other calls.</param>
    /// <param name="addresses">The DNS names and addresses the console's own certificate names.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="alerts">Monitoring's feed, which hears of every peer that joins and every policy change that widens a secret or source read.</param>
    /// <param name="owned">What this object disposes with itself: a signer in this process that it opened.</param>
    /// <param name="registry">The servers the console manages: the ODBC proxies among them are published with the policy, and a proxy that joins publishes it again.</param>
    public ConsoleSuiteTrust(SignerClient signer, ISecretStore secrets, ISecretProvider provider, string volume,
        Func<string?> consoleThumbprint, Func<IReadOnlyList<string>> addresses, TimeProvider? clock = null, DbDataKit.Monitoring.INotificationFeed? alerts = null,
        IDisposable? owned = null, InstanceRegistry? registry = null)
    {
        _owned = owned;
        _alerts = alerts;
        _registry = registry;
        if (registry is not null)
            registry.Recorded += instance => { if (instance.Kind == SuiteKinds.Proxy) Changed?.Invoke(); };
        _signer = signer;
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
    public const string SignerFolder = DbDataKit.Recovery.RecoveryFiles.ConsoleSignerFolder;

    public void Dispose()
    {
        _keying.Dispose();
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
    /// The check of a peer the console calls or is called by: its certificate chains to the suite's root through the issuing key the key list names, is
    /// on the signer's list of issued certificates and not on its revocation list, as the last policy the signer signed says.
    /// </summary>
    public SuitePeers Peers() => new(Authority.Root, () => [Authority.Issuing], RevokedList, _clock, IssuedList, keys: () => _published?.Keys ?? Own.Keys());

    /// <summary>
    /// The key list of the signer's keys as the last policy the signer signed carries it (<see cref="SuiteKeyList"/>), which the console's listener for
    /// peers gives anyone (<see cref="TrustPaths.Keys"/>); null before the first policy.
    /// </summary>
    public string? KeyListText => _published?.Keys?.Text;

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

    /// <summary>The suite's trust domain, which the signer's root carries.</summary>
    public string TrustDomain => SuiteCertificates.TrustDomainOf(Authority.Root) ?? throw new InvalidDataException("The suite's root names no trust domain.");

    public string RootPem => Authority.Root.ExportCertificatePem();

    public string? ConsoleThumbprint => _consoleThumbprint();

    /// <summary>
    /// Reads the suite's root and keys from the signer, makes sure the console's own certificate is current, and has the policy signed once so the
    /// console knows the issued and revoked certificates. Keys the signer replaced since the last call (<c>dbdatakit signer replace-keys</c>) have the
    /// policy signed and pushed at once, so the peers learn the new key list.
    /// </summary>
    public async Task EnsureAsync(CancellationToken ct = default)
    {
        var replaced = false;
        await _gate.WaitAsync(ct);
        try
        {
            _consoleId ??= OwnId() ?? "console-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
            var authority = await Refused(() => _signer.AuthorityAsync(ct));
            if (_authority is null || _authority.Fingerprint != authority.Fingerprint || !_authority.Issuing.RawData.AsSpan().SequenceEqual(authority.Issuing.RawData)
                || _authority.KeyList != authority.KeyList)
            {
                var old = _authority;
                _authority = authority;
                replaced = old is not null;
                old?.Dispose();
            }
            else authority.Dispose();
            await EnsureOwnAsync(ct);
            // the console's own folder keeps the signer's key list beside the root, so its command line checks a server's certificate against it
            // while the console is stopped
            if (Authority.KeyList is { } keys) Own.KeepKeys(keys, $"from the signer ({_signer.Channel.Where})");
        }
        finally
        {
            _gate.Release();
        }
        if (_published is null || replaced) await PublishAsync(null, ct);
        if (replaced) Changed?.Invoke();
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
                issued = await Refused(() => _signer.RenewAsync(held.Certificate, text, held.Prove(ProofCalls.Renew, text, now), ct));
            }
            else issued = await Refused(() => _signer.ConsoleAsync(_consoleId!, request, _addresses(), ct));
            using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(issued.Certificate));
            await Own.KeepAsync(key, certificate, Authority.Issuing, Authority.Root, ct);
        }
    }

    // the console's id is the instance its own suite certificate names; a console that holds none yet takes a new one at its first certificate
    private string? OwnId()
    {
        using var own = Own.Certificate();
        return own is null ? null : SuiteCertificates.NameOf(own)?.Instance;
    }

    /// <summary>The console's id: the issuer of its tokens and the owner of what it deploys, as its own suite certificate names it.</summary>
    public async Task<string> ConsoleIdAsync(CancellationToken ct = default)
    {
        if (_consoleId is null) await EnsureAsync(ct);
        return _consoleId!;
    }

    public Task<string> IdAsync(CancellationToken ct = default) => ConsoleIdAsync(ct);

    /// <summary>A version's message signed by the suite's signer with its publisher key, which every group's policy names.</summary>
    public DbDataKit.State.Api.VersionSigner Versions => (message, ct) => Refused(() => _signer.SignVersionAsync(message, ct));

    /// <summary>Where the console records its link to the signer, for Monitoring; none in a command line.</summary>
    public DbDataKit.Monitoring.LinkBook? Links { get; init; }

    private readonly SemaphoreSlim _keying = new(1, 1);
    private ConsoleIdentity? _identity;
    private DateTimeOffset _renewAt, _notAfter;

    /// <summary>What happens when the console's management key ends without a new one, as Monitoring says it.</summary>
    public const string AtKeyEnd = "the console's calls to the servers stop";

    /// <summary>
    /// The console's identity for its calls to the servers: a key made in memory and signed by the signer for an hour (<see cref="ManagementKey"/>),
    /// asked for again 40 minutes after the last. A signer that cannot be reached leaves the last key in use until its hour ends, and the link to the
    /// signer says so with that deadline; after it, this throws <see cref="SuiteTrustRefusedException"/>. The key is never written anywhere.
    /// Design: docs/suite-trust.md#the-consoles-management-key
    /// </summary>
    public async Task<ConsoleIdentity> IdentityAsync(CancellationToken ct = default)
    {
        if (_identity is { } current && _clock.GetUtcNow() < _renewAt) return current;
        await _keying.WaitAsync(ct);
        try
        {
            var now = _clock.GetUtcNow();
            if (_identity is { } again && now < _renewAt) return again;
            if (_authority is null) await EnsureAsync(ct);
            var key = ConsoleSigningKey.Generate();
            var peer = _signer.Channel.Where;
            try
            {
                using var credential = await Own.CredentialAsync(ct) ?? throw new SignerRefusedException("the console holds no suite certificate to ask with");
                var text = Base64Url.Encode(key.PublicKey);
                var (signed, notAfter) = await _signer.ManagementKeyAsync(credential.Certificate, text, credential.Prove(ProofCalls.ManagementKey, text, now), ct);
                _identity = new ConsoleIdentity(credential.Name.Instance, key) { ManagementKey = signed };
                _notAfter = notAfter;
                _renewAt = now + ManagementKey.RenewAfter;
                // an error only once a renewal was missed: a key that lasts an hour is always within a day of its end
                Links?.Succeeded(DbDataKit.Monitoring.LinkNames.Signer, peer, notAfter, AtKeyEnd, ManagementKey.Lifetime - ManagementKey.RenewAfter);
                return _identity;
            }
            catch (Exception ex) when (ex is SignerRefusedException or SignerUnreachableException or InvalidDataException)
            {
                Links?.Failed(DbDataKit.Monitoring.LinkNames.Signer, peer,
                    ex is SignerRefusedException ? DbDataKit.Monitoring.LinkFailure.Refused : DbDataKit.Monitoring.LinkBook.Classify(ex), ex.Message);
                // recovery: the last key is taken until its hour ends, so a signer that is away for a while costs nothing; it is asked again in a minute
                if (_identity is { } last && now < _notAfter - TimeSpan.FromMinutes(1))
                {
                    _renewAt = now + TimeSpan.FromMinutes(1);
                    return last;
                }
                throw new SuiteTrustRefusedException($"the signer did not sign the console's management key, so the console cannot call the servers: {ex.Message}", ex);
            }
        }
        finally { _keying.Release(); }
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
        return issued with { Policy = await PublishAsync(null, ct, claim.Name) };
    }

    /// <summary>
    /// A renewal: <paramref name="caller"/>, the certificate the peer presented, must be one the signer issued, not revoked and not ended, and the request
    /// signed with its key; the signer decides. Throws <see cref="SuiteTrustRefusedException"/> saying why not.
    /// </summary>
    public async Task<TrustAnswer> RenewAsync(X509Certificate2? caller, string? request, HeldNumber? held, PeerProof? proof, CancellationToken ct)
    {
        var peer = Known(caller);
        if (proof is null) throw new SuiteTrustRefusedException("the renewal carries no proof signed with the peer's current key");
        var issued = await Refused(() => _signer.RenewAsync(caller!, request, proof, ct));
        var policy = await PublishAsync(Held(caller, held), ct, peer);
        Fetched(peer);
        return new TrustAnswer(issued.Certificate, issued.Issuing, issued.Authority, policy);
    }

    /// <summary>
    /// The host service the console runs under, as the host names itself (<c>spiffe://suite.example.com/host/h-4f2c</c>); null when the console runs under no host, or
    /// the host holds no certificate yet. The host of the console's machine holds the node of a zone that names no machine.
    /// </summary>
    public Func<CancellationToken, Task<string?>>? OwnHost { get; init; }

    /// <summary>
    /// <see cref="OwnHost"/> for a console its host service started: the host's report of the machine (the host API's call <c>config</c>) names it.
    /// Null when no host started the console.
    /// </summary>
    public static Func<CancellationToken, Task<string?>>? OwnHostFromEnvironment(Func<string, string?>? environment = null) =>
        (environment ?? Environment.GetEnvironmentVariable)(DbDataKit.Secrets.Store.HostApiProtocol.VariableName) is { Length: > 0 } endpoint
            ? ct => Task.Run(() => (string?)DbDataKit.Secrets.Store.HostApiProtocol.GetConfig(endpoint, TimeSpan.FromSeconds(10))["machine"]?["host"], ct)
            : null;

    /// <summary>
    /// A vault node's certificate for the host that presented <paramref name="caller"/>: the zone whose node the policy places on the host's machine
    /// (the machine its certificate names; the console's own machine for a zone that names none) names it, <c>spiffe://&lt;trust domain&gt;/vault/&lt;zone&gt;/&lt;machine&gt;</c>.
    /// The request is signed with the host's key, and the signer checks the placement again against the policy it signed. Throws
    /// <see cref="SuiteTrustRefusedException"/> saying why not.
    /// Design: docs/vaults.md#the-nodes-certificate
    /// </summary>
    public async Task<TrustAnswer> VaultAsync(X509Certificate2? caller, string? request, HeldNumber? held, PeerProof? proof, CancellationToken ct)
    {
        var (host, machine, placed, consoleMachine) = await PlacedAsync(caller, request, proof, null, "a vault node's certificate", ct);
        var node = SuiteName.Of(TrustDomain, SuiteKinds.Vault, placed.Zone.Name, machine);
        var issued = await Refused(() => _signer.VaultAsync(caller!, request, proof!, node, consoleMachine, ct));
        _alerts?.Raise(DbDataKit.Monitoring.NotificationKinds.PeerJoined, $"The signer issued a suite certificate to {node}, the vault node of the zone {placed.Zone.Name} on {machine}.");
        return new TrustAnswer(issued.Certificate, issued.Issuing, issued.Authority, await PublishAsync(Held(caller, held), ct, host));
    }

    /// <summary>
    /// The certificate of the zone's reconciler for the host that presented <paramref name="caller"/>, on a machine that holds a node of the zone:
    /// <c>spiffe://&lt;trust domain&gt;/reconciler/&lt;zone&gt;/&lt;machine&gt;</c>, checked as <see cref="VaultAsync"/> checks a node's. Only it signs in at the cluster's role
    /// that writes the zone's rules, and its key stays in the host's key folder. Throws <see cref="SuiteTrustRefusedException"/> saying why not.
    /// Design: docs/vaults.md#the-zones-rules
    /// </summary>
    public async Task<TrustAnswer> ReconcilerAsync(X509Certificate2? caller, string? request, HeldNumber? held, PeerProof? proof, CancellationToken ct)
    {
        var (host, machine, placed, consoleMachine) = await PlacedAsync(caller, request, proof, null, "a zone's reconciler's certificate", ct);
        var name = SuiteName.Of(TrustDomain, SuiteKinds.Reconciler, placed.Zone.Name, machine);
        var issued = await Refused(() => _signer.VaultAsync(caller!, request, proof!, name, consoleMachine, ct));
        _alerts?.Raise(DbDataKit.Monitoring.NotificationKinds.PeerJoined, $"The signer issued a suite certificate to {name}, which writes the OpenBao rules of the zone {placed.Zone.Name} on {machine}.");
        return new TrustAnswer(issued.Certificate, issued.Issuing, issued.Authority, await PublishAsync(Held(caller, held), ct, host));
    }

    /// <summary>
    /// The audit log's settings for the host that presented <paramref name="caller"/>, on a machine the policy places a vault node on. Throws
    /// <see cref="SuiteTrustRefusedException"/> saying why not.
    /// Design: docs/vaults.md#the-audit-log
    /// </summary>
    public async Task<VaultAuditSettings> VaultAuditSettingsAsync(X509Certificate2? caller, Func<VaultAuditSettings> read, CancellationToken ct)
    {
        await PlacedAsync(caller, null, null, null, "the audit log's settings", ct, proven: false);
        return read();
    }

    // the host that presented caller, its machine, and the zone's node the last signed policy places there (the console's own machine holds the node of
    // a zone that names none); refused when the caller is not a host, carries no proof, or the policy places no node on its machine. A call the
    // console answers about its host's own name (call) has its proof checked here too: made for that call, with the host's key, in the clock tolerance;
    // the signer takes each nonce once
    private async Task<(SuiteName Host, string Machine, (TrustZone Zone, TrustVaultNode Node) Placed, bool ConsoleMachine)> PlacedAsync(X509Certificate2? caller,
        string? request, PeerProof? proof, string? call, string what, CancellationToken ct, bool proven = true)
    {
        var host = Known(caller);
        if (host.Kind != SuiteKinds.Host) throw new SuiteTrustRefusedException($"{what} is asked for by the host of the node's machine, and {host} is not a host");
        if (proven && proof is null) throw new SuiteTrustRefusedException("the request carries no proof signed with the host's key");
        if (call is not null && proof!.Problem(caller!, call, host.ToString(), request ?? "", _clock.GetUtcNow()) is { } unproven) throw new SuiteTrustRefusedException(unproven);
        var machine = SuiteCertificates.AddressesOf(caller!).FirstOrDefault() ?? throw new SuiteTrustRefusedException($"the certificate of {host} names no machine");
        if (_authority is null) await EnsureAsync(ct);
        var policy = _published?.Policy ?? throw new SuiteTrustRefusedException("the console holds no signed policy yet");
        string? own;
        try { own = OwnHost is null ? null : await OwnHost(ct); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or TimeoutException)
        {
            throw new SuiteTrustRefusedException($"the console could not ask its own host service which host it is: {ex.Message}", ex);
        }
        var consoleMachine = own is not null && own == host.ToString();
        if (policy.VaultNodeOn(machine, consoleMachine) is not { } placed)
            throw new SuiteTrustRefusedException($"the trust policy places no zone's OpenBao node on the machine {machine}");
        return (host, machine, placed, consoleMachine);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SealPending> _seals = new(StringComparer.Ordinal);

    private sealed record SealPending(string Id, string Zone, string Fingerprint, string Certificate, string Request, string Key, PeerProof Proof, DateTimeOffset At)
    {
        public WrappedSealKey? Wrapped { get; init; }
    }

    /// <summary>
    /// The zone's seal key for the host that presented <paramref name="caller"/>, for the node the policy places on its machine, sealed for the key its
    /// signed <paramref name="request"/> names (<see cref="VaultSealRequest"/>). The signer makes it for the cluster's first node; any other request
    /// waits here, in memory, until a host of the cluster answers it (<see cref="SealGivenAsync"/>), and the answer says so. The console carries the key
    /// sealed for the requesting host and cannot open it. Throws <see cref="SuiteTrustRefusedException"/> saying why not.
    /// Design: docs/vaults.md#the-seal-key
    /// </summary>
    public async Task<SealAnswer> SealAsync(X509Certificate2? caller, string? request, PeerProof? proof, CancellationToken ct)
    {
        var (host, machine, placed, consoleMachine) = await PlacedAsync(caller, request, proof, ProofCalls.Seal, "a zone's seal key", ct);
        var asked = ReadSeal(request, placed.Zone.Name, machine);
        var fingerprint = CertificateFingerprint.Of(caller!);
        if (_seals.TryGetValue(fingerprint, out var pending) && pending.Zone == asked.Zone && pending.Key == asked.Key && pending.Wrapped is { } waiting)
        {
            _seals.TryRemove(fingerprint, out _);
            return new SealAnswer(waiting, Waiting: false);
        }
        var answer = await Refused(() => _signer.SealAsync(caller!, request!, proof!, consoleMachine, ct));
        if (answer.SealKey is { } made)
        {
            _seals.TryRemove(fingerprint, out _);
            _alerts?.Raise(DbDataKit.Monitoring.NotificationKinds.PeerJoined, $"The signer made the seal key of the zone {asked.Zone}'s OpenBao cluster for {host} on {machine}.");
            return new SealAnswer(made, Waiting: false);
        }
        Sweep();
        _seals[fingerprint] = new SealPending(Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)), asked.Zone, fingerprint,
            Convert.ToBase64String(caller!.RawData), request!, asked.Key, proof!, _clock.GetUtcNow());
        return new SealAnswer(null, Waiting: true);
    }

    /// <summary>
    /// The requests for the seal key of the zone whose node the policy places on <paramref name="caller"/>'s machine that wait for a host of the
    /// cluster, other than its own; <paramref name="request"/> names the zone and is signed with the host's key.
    /// </summary>
    public async Task<SealWaiting> SealWaitingAsync(X509Certificate2? caller, string? request, PeerProof? proof, CancellationToken ct)
    {
        var (_, _, placed, _) = await PlacedAsync(caller, request, proof, ProofCalls.SealWaiting, "the requests for a zone's seal key", ct);
        if (request != placed.Zone.Name) throw new SuiteTrustRefusedException($"the host's node is of the zone '{placed.Zone.Name}', and it asked for the requests of '{request}'");
        Sweep();
        var own = CertificateFingerprint.Of(caller!);
        return new SealWaiting([.. _seals.Values.Where(p => p.Zone == placed.Zone.Name && p.Wrapped is null && p.Fingerprint != own)
            .Select(p => new SealAsked(p.Id, p.Certificate, p.Request, p.Proof))]);
    }

    /// <summary>
    /// A host of the cluster's answer to a waiting request (<see cref="SealGiven"/>, as JSON in <paramref name="request"/>): kept for the requesting host
    /// to take at its next ask. The answering host's node must be of the same zone.
    /// </summary>
    public async Task<SealWaiting> SealGivenAsync(X509Certificate2? caller, string? request, PeerProof? proof, CancellationToken ct)
    {
        var (host, _, placed, _) = await PlacedAsync(caller, request, proof, ProofCalls.SealGiven, "a zone's seal key", ct);
        SealGiven? given;
        try { given = JsonSerializer.Deserialize<SealGiven>(request ?? "", Json); }
        catch (JsonException ex) { throw new SuiteTrustRefusedException("the answer is not JSON of a request's id and a sealed key: " + ex.Message, ex); }
        if (given?.Wrapped is null) throw new SuiteTrustRefusedException("the answer names no request or no sealed key");
        if (_seals.Values.FirstOrDefault(p => p.Id == given.Id) is not { } pending)
            throw new SuiteTrustRefusedException("no request for a seal key with that id waits here; the requesting host asks again at its next look");
        if (pending.Zone != placed.Zone.Name || given.Wrapped.Zone != pending.Zone)
            throw new SuiteTrustRefusedException($"the request is for the zone '{pending.Zone}', and {host}'s node is of the zone '{placed.Zone.Name}'");
        _seals[pending.Fingerprint] = pending with { Wrapped = given.Wrapped };
        _alerts?.Raise(DbDataKit.Monitoring.NotificationKinds.PeerJoined, $"{host} gave the seal key of the zone {pending.Zone}'s OpenBao cluster to a host that asked for it.");
        return new SealWaiting([]);
    }

    /// <summary>
    /// The host that presented <paramref name="caller"/> set up the cluster of the zone <paramref name="request"/> names (a <see cref="VaultSetUpReport"/>
    /// with the cluster's id), whose node the policy places on its machine; the signer records it with the id and checks again that the node is the
    /// zone's first.
    /// Design: docs/vaults.md#setting-up-the-cluster
    /// </summary>
    public async Task<SealWaiting> SealSetUpAsync(X509Certificate2? caller, string? request, PeerProof? proof, CancellationToken ct)
    {
        var (host, _, placed, consoleMachine) = await PlacedAsync(caller, request, proof, ProofCalls.SealSetUp, "the record of a cluster's set-up", ct);
        VaultSetUpReport report;
        try { report = VaultSetUpReport.Read(request); }
        catch (ArgumentException ex) { throw new SuiteTrustRefusedException(ex.Message, ex); }
        if (report.Zone != placed.Zone.Name) throw new SuiteTrustRefusedException($"the host's node is of the zone '{placed.Zone.Name}', and it says it set up '{report.Zone}'");
        await Refused(async () => { await _signer.SealSetUpAsync(caller!, request!, proof!, consoleMachine, ct); return 0; });
        _alerts?.Raise(DbDataKit.Monitoring.NotificationKinds.PeerJoined, $"{host} set up the OpenBao cluster {report.Cluster} of the zone {report.Zone} and revoked its root token.");
        return new SealWaiting([]);
    }

    /// <summary>
    /// Whether the cluster of the zone <paramref name="request"/> names, whose node the policy places on <paramref name="caller"/>'s machine, was set up
    /// by the host of its first node, and the id of that cluster, as the signer recorded it.
    /// Design: docs/vaults.md#a-cluster-someone-else-initialised
    /// </summary>
    public async Task<SealState> SealStateAsync(X509Certificate2? caller, string? request, PeerProof? proof, CancellationToken ct)
    {
        var (_, _, placed, consoleMachine) = await PlacedAsync(caller, request, proof, ProofCalls.SealState, "whether a zone's cluster is set up", ct);
        if (request != placed.Zone.Name) throw new SuiteTrustRefusedException($"the host's node is of the zone '{placed.Zone.Name}', and it asked about '{request}'");
        return await Refused(() => _signer.SealStateAsync(caller!, request, proof!, consoleMachine, ct));
    }

    private static VaultSealRequest ReadSeal(string? request, string zone, string machine)
    {
        VaultSealRequest asked;
        try { asked = VaultSealRequest.Read(request); }
        catch (ArgumentException ex) { throw new SuiteTrustRefusedException(ex.Message, ex); }
        if (asked.Zone != zone || !string.Equals(asked.Node, machine, StringComparison.OrdinalIgnoreCase))
            throw new SuiteTrustRefusedException($"the request is for the node {asked.Node} of the zone '{asked.Zone}', and the policy places the node of the zone '{zone}' on {machine}");
        return asked;
    }

    private void Sweep()
    {
        var now = _clock.GetUtcNow();
        foreach (var (key, pending) in _seals)
            if (now - pending.At > VaultSealRequest.Waits) _seals.TryRemove(key, out _);
    }

    /// <summary>The published policy for a peer that presented <paramref name="caller"/>; throws <see cref="SuiteTrustRefusedException"/> when the signer did not issue it, or revoked it.</summary>
    public async Task<TrustAnswer> PolicyAsync(X509Certificate2? caller, HeldNumber? held, CancellationToken ct)
    {
        var peer = Known(caller);
        var policy = await PublishAsync(Held(caller, held), ct, peer);
        Fetched(peer);
        return new TrustAnswer(null, null, null, policy);
    }

    // the number a peer holds as the signer is asked to weigh it: with the certificate the peer presented, which the peer's proof was made with
    private static SignerHeld? Held(X509Certificate2? caller, HeldNumber? held) =>
        held is null ? null : new SignerHeld(held.Number, caller is null ? null : Convert.ToBase64String(caller.RawData), held.Proof);

    /// <summary>The peer that presented <paramref name="caller"/>; throws <see cref="SuiteTrustRefusedException"/> when the signer did not issue it, revoked it, or it ended.</summary>
    public SuiteName PeerOf(X509Certificate2? caller) => Known(caller);

    // the check of the last policy the signer signed: the certificate on its issued list (fingerprint, serial, kind and group) and not on its revocation list, and not ended
    private SuiteName Known(X509Certificate2? caller)
    {
        if (caller is null) throw new SuiteTrustRefusedException("the call presented no certificate; it is made with the peer's suite certificate");
        var name = SuiteCertificates.NameOf(caller) ?? throw new SuiteTrustRefusedException("its certificate names no peer of the suite");
        if (RevokedList().FirstOrDefault(r => r.Serial == caller.SerialNumber) is { } revoked)
            throw new SuiteTrustRefusedException($"its certificate ({revoked.Name}) was revoked: the peer was forgotten on the console");
        if (!IssuedCertificate.Lists(IssuedList(), caller, name)) throw new SuiteTrustRefusedException("its certificate was not issued by this suite's signer; join the peer to the console again");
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

    /// <summary>How the console's link book names a server it sends the policy to: its name and address.</summary>
    public static string PolicyPeer(RegisteredInstance instance) => $"{instance.Name} ({instance.Url.GetLeftPart(UriPartial.Authority)})";

    /// <summary>
    /// Records in the console's own link book that a server sent the policy now holds it, with the deadline of the part it holds: Monitoring then shows
    /// when each server last had the policy even when the server itself stops answering.
    /// Design: docs/suite-trust.md#link-health
    /// </summary>
    public void Delivered(RegisteredInstance instance) =>
        Links?.Succeeded(DbDataKit.Monitoring.LinkNames.Policy, PolicyPeer(instance), PartExpires(instance.Kind, instance.Group), SuiteTrustKeeper.PolicyStops);

    // a peer that fetched the policy or renewed with it: the server of its instance id, when the console manages it (a host is not a server here)
    private void Fetched(SuiteName peer)
    {
        if (_registry is null || peer.Kind is SuiteKinds.Host or SuiteKinds.Console) return;
        try
        {
            if (_registry.All().FirstOrDefault(i => i.InstanceId == peer.Instance) is { } instance) Delivered(instance);
        }
        catch (InvalidDataException)
        {
            // recovery: an instances.yaml the console cannot read is named by its server list and its start; the fetch is still answered
        }
    }

    /// <summary>
    /// The policy as the signer signs it now, of <c>trust-policy.yaml</c> (or, while the file does not read, the text the signer signed last), and the
    /// part of it each server the console manages and every host is sent (<see cref="PolicyParts"/>). <paramref name="held"/> is the number a peer
    /// holds, with its certificate and its proof; one above the signer's own, which the peer proved, means the signer's records were restored. A number
    /// the signer did not take raises an alert on Monitoring. Returns the part for <paramref name="peer"/>, or the whole policy for none.
    /// Design: docs/suite-trust.md#each-peers-part-of-the-policy
    /// </summary>
    public async Task<string> PublishAsync(SignerHeld? held, CancellationToken ct, SuiteName? peer = null)
    {
        await _publishing.WaitAsync(ct);
        try
        {
            var (_, text, _) = ReadPolicyFile();
            var keys = PartKeys();
            if (peer is not null && PolicyParts.KeyOf(peer) is { } own) keys.Add(own);
            var signed = await Refused(() => _signer.PublishAsync(text, held, ct, Proxies(), keys));
            var now = _clock.GetUtcNow();
            // a key list below the one the console last saw is refused, as a peer refuses it
            var published = PublishedPolicy.Verify(signed.Text, Authority.Root, _signer.Channel.Where, now, _published?.Keys);
            _parts = signed.Parts.ToDictionary(p => p.Key, p => new SignedPart(p.Value, PublishedPolicy.Verify(p.Value, Authority.Root, _signer.Channel.Where, now, published.Keys).ExpiresAt), StringComparer.Ordinal);
            _published = published;
            _certificates = await Refused(() => _signer.CertificatesAsync(null, ct));
            if (signed.HeldRefused is { } refused)
                _alerts?.Raise(DbDataKit.Monitoring.NotificationKinds.PolicyNumberRefused, $"The signer did not take the policy number a peer holds: {refused}.");
            if (signed.Widened.Count > 0)
                _alerts?.Raise(DbDataKit.Monitoring.NotificationKinds.PolicyWidened, $"The trust policy now lets {string.Join("; ", signed.Widened)}.");
            _restoredAt = signed.RestoredAt;
            return peer is not null && PolicyParts.KeyOf(peer) is { } key ? _parts[key].Text : signed.Text;
        }
        finally { _publishing.Release(); }
    }

    // a part of the policy as the signer signed it, and when a peer that holds it stops its secret reads, source reads and calls from peers
    private sealed record SignedPart(string Text, DateTimeOffset Expires);

    private Dictionary<string, SignedPart> _parts = new(StringComparer.Ordinal);

    /// <summary>The part of the last policy the signer signed that <paramref name="peer"/> is sent; null when none was signed for it yet.</summary>
    public string? PartFor(SuiteName peer) => PartFor(peer.Kind, peer.Group);

    /// <summary>The part of the last policy the signer signed that a peer of <paramref name="kind"/> in <paramref name="group"/> is sent; null when none was signed for it yet.</summary>
    public string? PartFor(string kind, string? group) => PolicyParts.KeyOf(kind, group) is { } key ? _parts.GetValueOrDefault(key)?.Text : null;

    /// <summary>When a peer that holds the part <paramref name="peer"/> was last sent stops its secret reads, source reads and calls from peers.</summary>
    public DateTimeOffset? PartExpires(SuiteName peer) => PartExpires(peer.Kind, peer.Group);

    // when a peer of the kind and group stops, by the part it holds
    private DateTimeOffset? PartExpires(string kind, string? group) => PolicyParts.KeyOf(kind, group) is { } key ? _parts.GetValueOrDefault(key)?.Expires : null;

    // the parts the console signs with every policy: one for each group of the servers it manages, and the hosts'
    private HashSet<string> PartKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal) { PolicyParts.Hosts };
        if (_registry is null) return keys;
        try
        {
            foreach (var instance in _registry.All())
                if (SuiteKinds.All.Contains(instance.Kind) && PolicyParts.KeyOf(instance.Kind, instance.Group) is { } key) keys.Add(key);
        }
        catch (InvalidDataException)
        {
            // recovery: an instances.yaml the console cannot read is named by its server list and its start; the hosts' part is still signed
        }
        return keys;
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

    /// <summary>The policy of <c>trust-policy.yaml</c> as it reads now (<see cref="TrustPolicy.Empty"/> when there is none or it does not read), and why it does not read.</summary>
    public (TrustPolicy Policy, string? Problem) Policy()
    {
        var (policy, _, problem) = ReadPolicyFile();
        return (policy, problem);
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
    /// when the keys were stolen. The root signs a key list naming the new keys, which the next policy carries; the peers renew at their next check,
    /// as their certificates chain through an issuing key the list no longer names.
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
