using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DbDataKit.Hosting.Certificates;

namespace DbDataKit.Trust;

/// <summary>The console's routes a peer calls about its trust, on the console's listener for peers.</summary>
public static class TrustPaths
{
    /// <summary>A new certificate for the caller's name, over mutual TLS with its current one.</summary>
    public const string Renew = "/api/v1/trust/renew";

    /// <summary>The newest published policy, over mutual TLS with the caller's certificate.</summary>
    public const string Policy = "/api/v1/trust/policy";

    /// <summary>A certificate for the vault node the policy places on the caller's machine, over mutual TLS with the certificate of the machine's host.</summary>
    public const string Vault = "/api/v1/trust/vault";

    /// <summary>
    /// A certificate of the kind <c>reconciler</c> for the zone whose vault node the policy places on the caller's machine, over mutual TLS with the
    /// certificate of the machine's host.
    /// </summary>
    public const string Reconciler = "/api/v1/trust/vault/reconciler";

    /// <summary>
    /// The settings of the audit logs (<see cref="VaultAuditSettings"/>) for the host of a machine that holds a vault node, over mutual TLS with the
    /// certificate of the machine's host.
    /// </summary>
    public const string VaultAuditSettings = "/api/v1/trust/vault/audit-settings";

    /// <summary>The zone's seal key for the vault node the policy places on the caller's machine, sealed for a key the host made for the request.</summary>
    public const string Seal = "/api/v1/trust/vault/seal";

    /// <summary>The requests for the caller's zone's seal key that wait for a host of the cluster to answer them.</summary>
    public const string SealWaiting = "/api/v1/trust/vault/seal/waiting";

    /// <summary>A host of the cluster's answer to one waiting request: the seal key sealed for the request's key.</summary>
    public const string SealGiven = "/api/v1/trust/vault/seal/given";

    /// <summary>The first node's host says the zone's cluster is set up, after which the signer makes no second seal key for it.</summary>
    public const string SealSetUp = "/api/v1/trust/vault/seal/set-up";

    /// <summary>Whether the caller's zone's cluster was set up by the host of its first node, as the signer recorded it.</summary>
    public const string SealState = "/api/v1/trust/vault/seal/state";

    /// <summary>A server's route the console pushes a new policy to: the policy is signed, so the route takes it from anyone and keeps only a good one.</summary>
    public const string Push = "/api/v1/trust/policy";

    /// <summary>
    /// The suite's key list (<see cref="SuiteKeyList"/>), which the console's listener for peers gives anyone, as it gives the root: the root's
    /// signature proves it, so a peer that holds an older list reads the new one here before its check of the console's certificate takes the console.
    /// </summary>
    public const string Keys = "/api/v1/trust/keys";
}

/// <summary>A peer's call about its trust.</summary>
/// <param name="Request">For a renewal: a PKCS#10 request (base64 DER) for the peer's new key.</param>
/// <param name="Held">The number of the published policy the peer holds, with the peer's proof of it; null when it holds none. A signer that sees a
/// number above its own was restored from a backup.</param>
/// <param name="Proof">For every call but the policy's fetch: the request signed with the peer's current key for the call (<see cref="PeerProof"/>).</param>
public sealed record TrustCall(string? Request, HeldNumber? Held, PeerProof? Proof = null);

/// <summary>
/// The number of the published policy a peer holds, signed with its suite certificate's key (<see cref="ProofCalls.Held"/>, the number in decimal as
/// the request): the signer takes a number above its own only with this proof, so the console cannot raise the next policy's number or stop the
/// signer's renewals on its own word.
/// Design: docs/suite-trust.md#a-restored-console
/// </summary>
/// <param name="Number">The policy's number.</param>
/// <param name="Proof">The peer's proof of it; null from a caller that signs none, whose number is not taken.</param>
public sealed record HeldNumber(long Number, PeerProof? Proof)
{
    /// <summary>The request a held number's proof signs: the number in decimal.</summary>
    public static string Text(long number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>The console's answer: a renewed certificate with the issuing key's certificate and the root (for a renewal), and the published policy.</summary>
/// <param name="Certificate">The new certificate, base64 DER; null for a policy call.</param>
/// <param name="Issuing">The issuing key's certificate it was issued under, base64 DER.</param>
/// <param name="Authority">The suite's root, base64 DER.</param>
/// <param name="Policy">The published policy, as <see cref="PublishedPolicy.Sign"/> made it; null while the console has none to give.</param>
public sealed record TrustAnswer(string? Certificate, string? Issuing, string? Authority, string? Policy);

/// <summary>A certificate the console issued, with the issuing key's certificate and the suite's root it chains to. Disposing it disposes all three.</summary>
public sealed record SuiteIssuedChain(X509Certificate2 Certificate, X509Certificate2 Issuing, X509Certificate2 Root) : IDisposable
{
    public void Dispose()
    {
        Certificate.Dispose();
        Issuing.Dispose();
        Root.Dispose();
    }
}

/// <summary>A call to the console about the peer's certificate that did not succeed; <see cref="Refused"/> when the console answered no.</summary>
public sealed class SuiteTrustException(string message, bool refused, Exception? inner = null) : Exception(message, inner)
{
    public bool Refused { get; } = refused;

    /// <summary>The class of the failure for link health: refused by the console, or what the inner exception says.</summary>
    public DbDataKit.Monitoring.LinkFailure Failure => Refused ? DbDataKit.Monitoring.LinkFailure.Refused
        : InnerException is { } inner ? DbDataKit.Monitoring.LinkBook.Classify(inner) : DbDataKit.Monitoring.LinkFailure.Answer;
}

/// <summary>
/// The peer's half of keeping its trust: it renews its certificate two thirds of the way through its life, with a new key, and fetches the newest
/// published policy, both from the console it joined, over mutual TLS with its certificate. <see cref="RunOnceAsync"/> is one pass; the peer's host
/// runs it at the start and every <see cref="Interval"/>. The console pushes the policy every hour; a peer asks for it when the one it holds was issued
/// more than <see cref="FetchAfter"/> ago. Each call is recorded in <paramref name="links"/> (the links <c>policy</c> and <c>renewal</c>), with the
/// deadline each sets: the policy's staleness ceiling, the certificate's end.
/// Design: docs/suite-trust.md#renewal
/// </summary>
/// <param name="folder">The peer's trust folder.</param>
/// <param name="console">The console's listener for peers; null while the peer has joined none.</param>
/// <param name="handler">The HTTP handler a call goes through, made for the peer's credential; null: one that presents the credential and takes only
/// the suite's console (<see cref="Handler"/>).</param>
/// <param name="clock">The clock.</param>
/// <param name="links">The peer's link health, which hears of each call to the console.</param>
/// <param name="fetchAfter">How old the policy held may be before a pass fetches a newer one; <see cref="FetchAfter"/> when null. A host fetches at
/// each pass, so a zone's vault node it is given starts within <see cref="Interval"/>.</param>
/// <param name="imported">The peer's part of the policy imported on its machine from a file (<see cref="PolicyParts.KeyOf(SuiteName)"/> in, the signed text
/// out, null for none): a peer that cannot reach the console takes it when it is newer than the one it holds. Null for a peer with no such source.</param>
public sealed class SuiteTrustKeeper(SuiteTrustFolder folder, Func<Uri?> console, Func<SuiteCredential, HttpMessageHandler>? handler = null, TimeProvider? clock = null,
    DbDataKit.Monitoring.LinkBook? links = null, TimeSpan? fetchAfter = null, Func<string, CancellationToken, Task<string?>>? imported = null)
{
    /// <summary>How often a peer checks whether its certificate is due and its policy needs fetching.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    /// <summary>How old the policy a peer holds may be before it asks the console for a newer one: the console signs it again every hour.</summary>
    public static readonly TimeSpan FetchAfter = PublishedPolicy.UpdateEvery;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The peer's trust folder.</summary>
    public SuiteTrustFolder Folder => folder;

    /// <summary>What the last pass found: null when it finished with a current policy, else why not.</summary>
    public string? Problem { get; private set; }

    /// <summary>A handler that presents <paramref name="credential"/> and takes only a console of the suite whose root the peer holds.</summary>
    public HttpMessageHandler Handler(SuiteCredential credential) => new SocketsHttpHandler
    {
        SslOptions = (folder.Peers() ?? throw new InvalidDataException("This peer holds no suite root.")).ClientOptions(credential, SuiteExpectation.Exactly(SuiteKinds.Console, null)),
    };

    /// <summary>
    /// One pass: reads the console's key list (<see cref="TrustPaths.Keys"/>) and keeps it when it is newer than the one held, renews when due or when
    /// its issuing key was replaced, and fetches the policy when the one held was issued more than <see cref="FetchAfter"/> ago or was signed with keys
    /// the newer list replaced. Nothing when the peer has no certificate or no console.
    /// </summary>
    public async Task RunOnceAsync(CancellationToken ct)
    {
        Uri? target = null;
        var link = DbDataKit.Monitoring.LinkNames.Policy;
        try
        {
            using var credential = await folder.CredentialAsync(ct);
            if (credential is null || (target = console()) is null) return;
            Deadlines(credential, target);
            using var through = (handler ?? Handler)(credential);
            await KeepConsoleKeysAsync(target, through, ct);
            var now = _clock.GetUtcNow();
            if (credential.RenewalDue(now))
            {
                link = DbDataKit.Monitoring.LinkNames.Renewal;
                await RenewAsync(credential, target, through, ct);
            }
            else
            {
                if (HeldPolicy() is not { } held || now - held.Issued >= (fetchAfter ?? FetchAfter))
                {
                    await TakeImportedAsync(credential, ct);
                    await FetchPolicyAsync(credential, target, through, ct);
                }
                // issued by a key that was replaced: peers refuse it once their key list no longer names that key, so it is renewed at once
                if (HeldKeys() is { } keys && !keys.ListsIssuing(credential.Issuing))
                {
                    link = DbDataKit.Monitoring.LinkNames.Renewal;
                    await RenewAsync(credential, target, through, ct);
                }
            }
            Problem = folder.PolicyProblem();
        }
        catch (Exception ex) when (ex is SuiteTrustException or PublishedPolicyException or InvalidDataException or IOException)
        {
            Problem = ex.Message;
            if (target is not null)
                links?.Failed(link, Peer(target), ex is SuiteTrustException trust ? trust.Failure : DbDataKit.Monitoring.LinkFailure.Answer, ex.Message);
            throw;
        }
    }

    /// <summary>Keeps a policy the console pushed, as a fetched one is kept, and records it on the policy link.</summary>
    public PublishedPolicy KeepPushed(string text, Uri? from)
    {
        var kept = folder.KeepPolicy(text, "pushed by the console");
        if ((from ?? console()) is { } target) links?.Succeeded(DbDataKit.Monitoring.LinkNames.Policy, Peer(target), kept.ExpiresAt, PolicyStops);
        return kept;
    }

    /// <summary>What stops on a peer at its policy link's deadline, as Monitoring says it.</summary>
    public const string PolicyStops = "secret reads, source reads and calls from peers stop";

    // the console's key list, read from its listener for peers with a client that takes any server: the root's signature proves the list, and a peer
    // that holds an older one could not take the console's certificate made with the new issuing key. The list is kept when it is newer; a console
    // out of reach, or a list that is older or not the root's, leaves the one held, and the calls after it say what is wrong
    private async Task KeepConsoleKeysAsync(Uri console, HttpMessageHandler through, CancellationToken ct)
    {
        using var reader = handler is null ? SuiteRootPin.Reader() : null;
        using var http = new HttpClient(reader ?? through, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
        try
        {
            using var response = await http.GetAsync(new Uri(console, TrustPaths.Keys), ct);
            if (!response.IsSuccessStatusCode) return;
            var text = await response.Content.ReadAsStringAsync(ct);
            folder.KeepKeys(text.Length > SuiteKeyList.MaxText ? text[..SuiteKeyList.MaxText] : text, $"from {Text(console)}");
        }
        catch (Exception ex) when (ex is HttpRequestException or SuiteKeyListException or IOException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            // recovery: the key list held stays; the policy's fetch and the renewal that follow record the console's link
        }
    }

    private SuiteKeyList? HeldKeys()
    {
        try { return folder.Keys(); }
        // recovery: a key list that does not read is no list; the peer's check of a policy then says what is wrong, naming the file
        catch (SuiteKeyListException) { return null; }
    }

    // the peer's part imported on its machine, kept when it is newer than the policy held: what a peer that cannot reach the console lives on
    private async Task TakeImportedAsync(SuiteCredential credential, CancellationToken ct)
    {
        if (imported is null || SuiteCertificates.NameOf(credential.Certificate) is not { } own || PolicyParts.KeyOf(own) is not { } part) return;
        if (await imported(part, ct) is not { } text || folder.Root() is not { } root) return;
        PublishedPolicy offered;
        try { offered = PublishedPolicy.Verify(text, root, "imported on this machine", _clock.GetUtcNow(), HeldKeys()); }
        // recovery: a part signed with keys that were replaced is passed over; the console's policy is fetched after it
        catch (PublishedPolicyException) { return; }
        if (HeldPolicy() is { } held && (offered.Sequence < held.Sequence || (offered.Sequence == held.Sequence && offered.Issued <= held.Issued))) return;
        folder.KeepPolicy(text, "imported on this machine");
    }

    private static string Peer(Uri console) => console.GetLeftPart(UriPartial.Authority);

    // the deadlines the peer holds now, so a link that never worked still shows them
    private void Deadlines(SuiteCredential credential, Uri target)
    {
        if (links is null) return;
        links.Deadline(DbDataKit.Monitoring.LinkNames.Renewal, Peer(target), new DateTimeOffset(credential.Certificate.NotAfter.ToUniversalTime()), "this peer's certificate ends and every call between peers stops");
        if (HeldPolicy() is { } held) links.Deadline(DbDataKit.Monitoring.LinkNames.Policy, Peer(target), held.ExpiresAt, PolicyStops);
    }

    private PublishedPolicy? HeldPolicy()
    {
        try { return folder.Policy(); }
        catch (PublishedPolicyException) { return null; }
    }

    private async Task RenewAsync(SuiteCredential credential, Uri console, HttpMessageHandler through, CancellationToken ct)
    {
        using var key = SuiteCredential.NewKey();
        var request = Convert.ToBase64String(SuiteCredential.Request(key));
        var answer = await PostAsync(console, through, TrustPaths.Renew, new TrustCall(request, Held(credential), credential.Prove(ProofCalls.Renew, request, _clock.GetUtcNow())), ct);
        X509Certificate2 issued, issuing, root;
        try
        {
            issued = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(answer.Certificate ?? ""));
            issuing = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(answer.Issuing ?? ""));
            root = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(answer.Authority ?? ""));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            throw new SuiteTrustException($"{Text(console)} answered the renewal with something that is not a certificate.", refused: false, ex);
        }
        using (issued)
        using (issuing)
        using (root)
        {
            if (CertificateFingerprint.Of(root) != CertificateFingerprint.Of(credential.Root))
                throw new SuiteTrustException($"{Text(console)} renewed the certificate under another root than this peer's; join the peer to the console again.", refused: false);
            if (!new SuitePeers(root, () => [issuing], clock: _clock).Check(issued).Ok || SuiteCertificates.NameOf(issued) != credential.Name)
                throw new SuiteTrustException($"{Text(console)} answered the renewal with a certificate that is not this peer's.", refused: false);
            await folder.KeepAsync(key, issued, issuing, root, ct);
            links?.Succeeded(DbDataKit.Monitoring.LinkNames.Renewal, Peer(console), new DateTimeOffset(issued.NotAfter.ToUniversalTime()), "this peer's certificate ends and every call between peers stops");
        }
        if (answer.Policy is { } policy) KeepFetched(policy, console);
    }

    /// <summary>
    /// A certificate of the vault node <paramref name="node"/> for <paramref name="key"/>, for a host whose machine the policy places the node on: asked of
    /// the console (<see cref="TrustPaths.Vault"/>) over mutual TLS with the host's certificate, the request signed with the host's key. A name of the kind
    /// <see cref="SuiteKinds.Reconciler"/> asks for the certificate of the zone's reconciler on the same machine (<see cref="TrustPaths.Reconciler"/>). The answer is
    /// checked: it chains to the root the host holds and names <paramref name="node"/>. Throws <see cref="SuiteTrustException"/> when the host holds no
    /// certificate or no console, the console refused or could not be reached, or the answer is not that certificate.
    /// Design: docs/vaults.md#the-nodes-certificate
    /// </summary>
    public async Task<SuiteIssuedChain> VaultCertificateAsync(ECDsa key, SuiteName node, CancellationToken ct)
    {
        var path = node.Kind switch
        {
            SuiteKinds.Vault => TrustPaths.Vault,
            SuiteKinds.Reconciler => TrustPaths.Reconciler,
            _ => throw new ArgumentException($"{node} is neither a vault node nor a zone's reconciler.", nameof(node)),
        };
        using var credential = await folder.CredentialAsync(ct) ?? throw new SuiteTrustException($"The host holds no suite certificate, so it cannot ask for the certificate of {node}.", refused: false);
        var target = console() ?? throw new SuiteTrustException($"The host has joined no console, so it cannot ask for the certificate of {node}.", refused: false);
        using var through = (handler ?? Handler)(credential);
        var request = Convert.ToBase64String(SuiteCredential.Request(key));
        var answer = await PostAsync(target, through, path, new TrustCall(request, Held(credential), credential.Prove(ProofCalls.Vault, request, _clock.GetUtcNow(), node.ToString())), ct);
        X509Certificate2 issued, issuing, root;
        try
        {
            issued = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(answer.Certificate ?? ""));
            issuing = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(answer.Issuing ?? ""));
            root = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(answer.Authority ?? ""));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            throw new SuiteTrustException($"{Text(target)} answered the request for the certificate of {node} with something that is not a certificate.", refused: false, ex);
        }
        var chain = new SuiteIssuedChain(issued, issuing, root);
        if (CertificateFingerprint.Of(root) != CertificateFingerprint.Of(credential.Root) || !new SuitePeers(root, () => [issuing], clock: _clock).Check(issued).Ok
            || SuiteCertificates.NameOf(issued) != node)
        {
            chain.Dispose();
            throw new SuiteTrustException($"{Text(target)} answered the request for the certificate of {node} with a certificate that is not it.", refused: false);
        }
        if (answer.Policy is { } policy) KeepFetched(policy, target);
        return chain;
    }

    /// <summary>
    /// Asks the console for the zone's seal key for <paramref name="request"/>, signed with the host's key (<see cref="TrustPaths.Seal"/>): the answer
    /// is the key sealed for the request's key, from the signer for the cluster's first node or from a host of the cluster, or says the request waits
    /// for a host of the cluster. Throws <see cref="SuiteTrustException"/> when the host holds no certificate or no console, or the console refused.
    /// Design: docs/vaults.md#the-seal-key
    /// </summary>
    public Task<SealAnswer> SealKeyAsync(VaultSealRequest request, CancellationToken ct) => SealCallAsync<SealAnswer>(TrustPaths.Seal, ProofCalls.Seal, request.Text(), "the zone's seal key", ct);

    /// <summary>The requests for <paramref name="zone"/>'s seal key that wait for a host of its cluster (<see cref="TrustPaths.SealWaiting"/>).</summary>
    public Task<SealWaiting> SealWaitingAsync(string zone, CancellationToken ct) => SealCallAsync<SealWaiting>(TrustPaths.SealWaiting, ProofCalls.SealWaiting, zone, "the requests for the seal key", ct);

    /// <summary>Gives the console the seal key sealed for one waiting request (<see cref="TrustPaths.SealGiven"/>).</summary>
    public Task GiveSealKeyAsync(SealGiven given, CancellationToken ct) =>
        SealCallAsync<SealWaiting>(TrustPaths.SealGiven, ProofCalls.SealGiven, JsonSerializer.Serialize(given, Json), "the seal key for a waiting request", ct);

    /// <summary>
    /// Tells the console that the cluster of <paramref name="zone"/>, whose id is <paramref name="cluster"/>, is set up (<see cref="TrustPaths.SealSetUp"/>),
    /// for the signer to record.
    /// </summary>
    public Task SealSetUpAsync(string zone, string cluster, CancellationToken ct) =>
        SealCallAsync<SealWaiting>(TrustPaths.SealSetUp, ProofCalls.SealSetUp, new VaultSetUpReport(zone, cluster).Text(), "the record of the cluster's set-up", ct);

    /// <summary>
    /// Whether the cluster of <paramref name="zone"/> was set up by the host of its first node, and the id of that cluster, as the signer recorded it
    /// (<see cref="TrustPaths.SealState"/>).
    /// Throws <see cref="SuiteTrustException"/> when the host holds no certificate or no console, or the console refused.
    /// Design: docs/vaults.md#a-cluster-someone-else-initialised
    /// </summary>
    public Task<SealState> SealStateAsync(string zone, CancellationToken ct) =>
        SealCallAsync<SealState>(TrustPaths.SealState, ProofCalls.SealState, zone, "whether the zone's cluster is set up", ct);

    private async Task<T> SealCallAsync<T>(string path, string call, string request, string what, CancellationToken ct) where T : class
    {
        using var credential = await folder.CredentialAsync(ct) ?? throw new SuiteTrustException($"The host holds no suite certificate, so it cannot ask for {what}.", refused: false);
        var target = console() ?? throw new SuiteTrustException($"The host has joined no console, so it cannot ask for {what}.", refused: false);
        using var through = (handler ?? Handler)(credential);
        return await PostAsync<T>(target, through, path, new TrustCall(request, Held(credential), credential.Prove(call, request, _clock.GetUtcNow())), ct);
    }

    /// <summary>
    /// The settings of the audit logs, asked of the console over mutual TLS with the host's certificate (<see cref="TrustPaths.VaultAuditSettings"/>).
    /// Throws <see cref="SuiteTrustException"/> when the host holds no certificate or no console, the console refused or could not be reached, or the
    /// settings it answered cannot be used.
    /// Design: docs/vaults.md#the-audit-log
    /// </summary>
    public async Task<VaultAuditSettings> VaultAuditSettingsAsync(CancellationToken ct)
    {
        using var credential = await folder.CredentialAsync(ct) ?? throw new SuiteTrustException("The host holds no suite certificate, so it cannot ask for the audit log's settings.", refused: false);
        var target = console() ?? throw new SuiteTrustException("The host has joined no console, so it cannot ask for the audit log's settings.", refused: false);
        using var through = (handler ?? Handler)(credential);
        var settings = await PostAsync<VaultAuditSettings>(target, through, TrustPaths.VaultAuditSettings, new TrustCall(null, null), ct);
        return settings.Problem() is { } problem ? throw new SuiteTrustException($"{Text(target)} answered the audit log's settings, and {problem}.", refused: false) : settings;
    }

    /// <summary>
    /// The zone's part of the policy (<c>reconciler/&lt;zone&gt;</c>, <see cref="PolicyParts"/>), fetched from the console over mutual TLS with
    /// <paramref name="reconciler"/>, the certificate of the zone's reconciler the host keeps. It is checked against the suite's root this host holds and must
    /// be that zone's part, with a number no lower than the policy the host holds; it is not kept, since the reconciler only writes the cluster's rules
    /// from it. Throws <see cref="SuiteTrustException"/> when the console refused or could not be reached, or the answer is not that part or is older.
    /// Design: docs/vaults.md#the-zones-rules
    /// </summary>
    public async Task<PublishedPolicy> ZonePartAsync(SuiteCredential reconciler, CancellationToken ct)
    {
        var key = PolicyParts.KeyOf(reconciler.Name);
        if (reconciler.Name.Kind != SuiteKinds.Reconciler || key is null) throw new ArgumentException($"{reconciler.Name} is not a zone's reconciler.", nameof(reconciler));
        var target = console() ?? throw new SuiteTrustException("The host has joined no console, so it cannot fetch its zone's part of the policy.", refused: false);
        using var root = folder.Root() ?? throw new SuiteTrustException("The host holds no suite root, so it cannot check its zone's part of the policy.", refused: false);
        using var through = (handler ?? Handler)(reconciler);
        var answer = await PostAsync(target, through, TrustPaths.Policy, new TrustCall(null, null), ct);
        try
        {
            var part = PublishedPolicy.Verify(answer.Policy ?? throw new PublishedPolicyException($"{Text(target)} answered with no policy."), root, $"from {Text(target)}", _clock.GetUtcNow(), HeldKeys());
            if (part.For != key) throw new PublishedPolicyException($"{Text(target)} answered with the part for {part.For ?? "the console"}, not {key}.");
            // every part is signed with the same number as the whole, so a lower number than the host's own is an older policy: a console restored
            // from a backup, or an answer replayed, must not take back a revocation or a rule the cluster already holds
            if (HeldPolicy() is { } held && part.Sequence < held.Sequence)
                throw new PublishedPolicyException($"{Text(target)} answered with the zone's part of policy number {part.Sequence}, older than number {held.Sequence}, which this host holds.");
            return part;
        }
        catch (PublishedPolicyException ex)
        {
            throw new SuiteTrustException(ex.Message, refused: false, ex);
        }
    }

    private async Task FetchPolicyAsync(SuiteCredential credential, Uri console, HttpMessageHandler through, CancellationToken ct)
    {
        var answer = await PostAsync(console, through, TrustPaths.Policy, new TrustCall(null, Held(credential)), ct);
        if (answer.Policy is { } policy) KeepFetched(policy, console);
    }

    private void KeepFetched(string text, Uri console)
    {
        var kept = folder.KeepPolicy(text, $"from {Text(console)}");
        links?.Succeeded(DbDataKit.Monitoring.LinkNames.Policy, Peer(console), kept.ExpiresAt, PolicyStops);
    }

    // the number of the policy this peer holds, signed with its key: a signer whose records were restored learns it from the peer, not the console
    private HeldNumber? Held(SuiteCredential credential)
    {
        long? number;
        try { number = folder.Policy()?.Sequence; }
        catch (PublishedPolicyException) { return null; }
        return number is { } held ? new HeldNumber(held, credential.Prove(ProofCalls.Held, HeldNumber.Text(held), _clock.GetUtcNow())) : null;
    }

    private static Task<TrustAnswer> PostAsync(Uri console, HttpMessageHandler through, string path, TrustCall call, CancellationToken ct) =>
        PostAsync<TrustAnswer>(console, through, path, call, ct);

    private static async Task<T> PostAsync<T>(Uri console, HttpMessageHandler through, string path, TrustCall call, CancellationToken ct) where T : class
    {
        using var http = new HttpClient(through, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
        HttpResponseMessage response;
        try { response = await http.PostAsJsonAsync(new Uri(console, path), call, Json, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new SuiteTrustException($"{Text(console)} could not be reached: {ex.Message}", refused: false, ex);
        }
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                string? said = null;
                try { said = (await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct)).GetProperty("error").GetString(); }
                catch (Exception ex) when (ex is JsonException or NotSupportedException or KeyNotFoundException or InvalidOperationException) { /* the status says enough */ }
                throw new SuiteTrustException($"{Text(console)} refused: {said ?? $"it answered {(int)response.StatusCode}"}", refused: true);
            }
            try { return await response.Content.ReadFromJsonAsync<T>(Json, ct) ?? throw new JsonException("empty"); }
            catch (JsonException ex) { throw new SuiteTrustException($"{Text(console)} answered with something that is not a trust answer.", refused: false, ex); }
        }
    }

    private static string Text(Uri console) => "The console at " + console.GetLeftPart(UriPartial.Authority);
}
