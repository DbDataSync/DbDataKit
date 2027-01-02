using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using DbDataKit.Hosting.Certificates;
using DbDataKit.Secrets;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.Signer;

/// <summary>A call the signer's rules refused; the message says why, and is what the console is told.</summary>
public sealed class SignerRefusedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What the signer's records say now.</summary>
/// <param name="Root">The SHA-256 of the suite's root.</param>
/// <param name="RootHeld">Whether the root's key is still in the signer's secret store, waiting to be exported.</param>
/// <param name="Sequence">The number of the policy the signer signs.</param>
/// <param name="RestoredAt">When the signer found its records were restored from a backup; null when they were not, or a person confirmed it.</param>
/// <param name="Issued">How many certificates the signer issued that have not ended.</param>
/// <param name="Revoked">How many of them are revoked.</param>
/// <param name="Publisher">The id of the publisher key the signer signs versions with.</param>
/// <param name="KeyList">The number of the key list of the signer's keys; null when its keys have none (they were made before the signer kept one).</param>
public sealed record SignerStatus(string Root, bool RootHeld, long Sequence, DateTimeOffset? RestoredAt, int Issued, int Revoked, string Publisher, long? KeyList = null);

/// <summary>
/// The suite's signer: it holds the keys that make the suite's trust (the issuing key and the policy key, and the root's key until it is exported) and
/// the publisher key that signs the versions the console deploys, in its own secret store, keeps its own records (<see cref="SignerRecords"/>), and answers the console's requests (<see cref="HandleAsync"/>, the
/// protocol <c>signer/1</c>) by its own rules, never by the console's word:
/// <list type="bullet">
/// <item>it issues a certificate at a join only for a token it recorded when the console made it, still waiting, and checks the join's proof itself
/// with the token's key; the certificate's kind, group and ceiling are the token's;</item>
/// <item>a host's certificate names the machine its token names: a join that states another machine is refused, and so is a join for a machine
/// that holds a host's certificate that has not ended and is not revoked;</item>
/// <item>it renews a certificate only against a request signed with that certificate's key, and only one it issued and did not revoke; every request
/// a peer signs names its call and the name asked for, and each of its nonces is taken once, also across a restart;</item>
/// <item>it signs a policy only when its text reads as a policy, numbers it above every policy it signed before, and lists the certificates it issued
/// and revoked from its own records and the publisher keys it holds, with the key list the root signed for its keys beside it, and signs none while
/// its keys have no key list;</item>
/// <item>it signs the console's management key for an hour only against a request signed with the key of the console's current certificate, and names
/// the console that certificate names;</item>
/// <item>it signs with its publisher key only a version's message.</item>
/// </list>
/// The root ceremonies (<see cref="ExportRootAsync"/>, <see cref="ReplaceKeysAsync"/>) and <see cref="ConfirmRestoreAsync"/> are commands on the
/// signer's machine; no request of the protocol reaches them.
/// Design: docs/suite-trust.md#the-signer
/// </summary>
public sealed class SuiteSigner : IDisposable
{
    /// <summary>The issuing key, the policy key and the three certificates, in the signer's secret store.</summary>
    public static readonly SecretName AuthorityName = new("server", "trust", "authority");

    /// <summary>The root's key and certificate, in the signer's secret store until a person exports them.</summary>
    public static readonly SecretName RootName = new("server", "trust", "root");

    /// <summary>The publisher key that signs versions, and the public halves of the keys it replaced, in the signer's secret store.</summary>
    public static readonly SecretName PublisherName = new("server", "trust", "publisher");

    private readonly ISecretStore _secrets;
    private readonly ISecretProvider _provider;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SuiteAuthority? _authority;
    private SignerPublisher? _publisher;

    /// <param name="secrets">The signer's secret store, which keeps its keys.</param>
    /// <param name="provider">The same store, read.</param>
    /// <param name="folder">The signer's folder, where its records are kept.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="trustDomain">The trust domain the administrator gave at setup, which the signer writes into the root it makes at its first start;
    /// null for one it makes (<see cref="SuiteTrustDomain.Generate"/>). A signer that holds its keys already keeps the trust domain of its root.</param>
    public SuiteSigner(ISecretStore secrets, ISecretProvider provider, string folder, TimeProvider? clock = null, string? trustDomain = null)
    {
        if (trustDomain is not null && SuiteTrustDomain.Problem(trustDomain) is { } problem) throw new ArgumentException(char.ToUpperInvariant(problem[0]) + problem[1..] + ".", nameof(trustDomain));
        _secrets = secrets;
        _provider = provider;
        _clock = clock ?? TimeProvider.System;
        _trustDomain = trustDomain;
        Records = new SignerRecords(folder, _clock);
    }

    private readonly string? _trustDomain;

    /// <summary>The suite's trust domain, which the root carries and every name the signer issues for is in.</summary>
    public string TrustDomain => Authority.TrustDomain;

    /// <summary>The signer's records.</summary>
    public SignerRecords Records { get; }

    private SuiteAuthority Authority => _authority ?? throw new InvalidOperationException("The signer's keys are not open yet.");

    private SignerPublisher Publisher => _publisher ?? throw new InvalidOperationException("The signer's keys are not open yet.");

    public void Dispose()
    {
        _gate.Dispose();
        Records.Dispose();
        _authority?.Dispose();
    }

    /// <summary>
    /// Opens the signer's keys, making the root, the issuing key, the policy key, the publisher key and their key list 1 at the first start, and the
    /// publisher key when it holds none.
    /// </summary>
    public async Task EnsureAsync(CancellationToken ct = default)
    {
        if (_authority is not null && _publisher is not null) return;
        await _gate.WaitAsync(ct);
        try
        {
            if (_publisher is null)
            {
                if (await ReadAsync(PublisherName, ct) is { } held) _publisher = SignerPublisher.Load(held, PublisherName.ToString());
                else
                {
                    var made = SignerPublisher.Make(_clock.GetUtcNow(), []);
                    await WriteAsync(PublisherName, made.Export(), ct);
                    _publisher = made;
                }
            }
            if (_authority is null)
            {
                if (await ReadAsync(AuthorityName, ct) is { } stored) _authority = SuiteAuthority.Load(stored);
                else
                {
                    var now = _clock.GetUtcNow();
                    using var root = SuiteRoot.Create("s-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(), now, _trustDomain ?? SuiteTrustDomain.Generate());
                    var made = root.MakeAuthority(now, SuiteKeyList.NumberAt(now, null), _publisher.KeyId);
                    // the root first: a start that stops between the two writes makes both again, and nothing was issued under the first
                    await WriteAsync(RootName, root.Export(), ct);
                    await WriteAsync(AuthorityName, made.Export(), ct);
                    _authority = made;
                }
            }
        }
        finally { _gate.Release(); }
    }

    // the key list of the signer's keys, which every policy carries; keys made before the signer kept one sign no policy and no management key, and
    // the refusal says how to make them again with one
    // Design: docs/suite-trust.md#the-key-list
    private string KeyListOrRefuse() => Authority.KeyList ?? throw new SignerRefusedException(
        "the signer's keys have no key list signed by the suite's root (they were made before the signer kept one), so no peer would take what they sign: " +
        "run `dbdatakit signer replace-keys <root export>` on the signer's machine, which makes the keys again with their key list");

    /// <summary>Answers one request line with one answer line. A request the rules refuse is answered with <c>refused</c>; one that is not a request with <c>error</c>.</summary>
    public async Task<string> HandleAsync(string line, CancellationToken ct = default)
    {
        SignerRequest? request;
        try { request = line.Length > SignerProtocol.MaxLine ? null : SignerProtocol.Read<SignerRequest>(line); }
        catch (JsonException ex) { return SignerProtocol.Write(SignerAnswer.Fail("the request is not valid JSON: " + ex.Message)); }
        if (request is null) return SignerProtocol.Write(SignerAnswer.Fail("the request is empty or longer than " + SignerProtocol.MaxLine + " characters"));
        if (request.Schema != SignerProtocol.Schema)
            return SignerProtocol.Write(SignerAnswer.Fail($"the request is {request.Schema ?? "of no schema"}; this signer speaks {SignerProtocol.Schema}"));
        await EnsureAsync(ct);
        try
        {
            return SignerProtocol.Write(request.Call switch
            {
                SignerProtocol.Authority => await AuthorityAsync(ct),
                SignerProtocol.Token => await RecordTokenAsync(request.Token, ct),
                SignerProtocol.Cancel => await CancelTokenAsync(request.Verifier, ct),
                SignerProtocol.Join => await JoinAsync(request, ct),
                SignerProtocol.HostJoin => await HostJoinAsync(request, ct),
                SignerProtocol.Console => await ConsoleAsync(request, ct),
                SignerProtocol.Renew => await RenewAsync(request, ct),
                SignerProtocol.Vault => await VaultAsync(request, ct),
                SignerProtocol.Seal => await SealAsync(request, ct),
                SignerProtocol.SealSetUp => await SealSetUpAsync(request, ct),
                SignerProtocol.SealState => await SealStateAsync(request, ct),
                SignerProtocol.Revoke => await RevokeAsync(request.Instance, ct),
                SignerProtocol.Publish => await PublishAsync(request, ct),
                SignerProtocol.Certificates => await CertificatesAsync(request.Instance, ct),
                SignerProtocol.Status => await StatusAnswerAsync(ct),
                SignerProtocol.ManagementKey => await ManagementKeyAsync(request, ct),
                SignerProtocol.SignVersion => SignVersion(request.Request),
                _ => SignerAnswer.Fail($"the signer has no call '{request.Call}'"),
            });
        }
        catch (SignerRefusedException ex) { return SignerProtocol.Write(SignerAnswer.Refuse(ex.Message)); }
    }

    private async Task<SignerAnswer> AuthorityAsync(CancellationToken ct) => SignerAnswer.Ok() with
    {
        Root = Convert.ToBase64String(Authority.Root.RawData),
        Issuing = Convert.ToBase64String(Authority.Issuing.RawData),
        PolicyKey = Convert.ToBase64String(Authority.Policy.RawData),
        RootHeld = await ReadAsync(RootName, ct) is not null,
        KeyList = Authority.KeyList,
    };

    // a join token, as the console made it: recorded once, for a product the suite joins, a group that is a group name, and a life of at most a day; a
    // machine's token names its machine, which the host's certificate will carry, and a server's names none
    private async Task<SignerAnswer> RecordTokenAsync(SignerToken? token, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        if (token?.Verifier is not { } verifier || Base64Url.Decode(verifier) is not { Length: ConsoleSigningKey.PublicKeyLength })
            throw new SignerRefusedException("the token's verifier is missing or not a 32-byte key");
        if (token.Product is not { } product || (product != HostJoinPaths.Product && SuiteKinds.ForProduct(product) is null))
            throw new SignerRefusedException($"the token is for '{token.Product}', which is not a server or a machine that joins the suite");
        if (PublishedPolicy.CeilingProblem(token.Ceiling ?? []) is { } roles) throw new SignerRefusedException($"the token's ceiling: {roles}");
        if (token.Group is { } group && !SuiteName.IsGroup(group))
            throw new SignerRefusedException($"the token's group '{group}' is not a group name (letters, digits and . _ -)");
        if (token.ExpiresAt is not { } expires || expires <= now || expires > now + JoinTokenText.MaxLifetime + SuiteClock.Tolerance)
            throw new SignerRefusedException($"a join token lives at most {JoinTokenText.MaxLifetime.TotalHours:0} hours from now");
        var machine = token.Machine?.Trim();
        if (product == HostJoinPaths.Product && !MachineName.Is(machine))
            throw new SignerRefusedException($"a machine's token names the machine it joins, a DNS name or an address, and '{token.Machine}' is not one");
        if (product != HostJoinPaths.Product && token.Machine is not null)
            throw new SignerRefusedException($"a {product}'s token names no machine; a machine's token is for the product {HostJoinPaths.Product}");
        await Records.ChangeAsync(book =>
        {
            if (book.Tokens.Any(t => t.Verifier == verifier)) throw new SignerRefusedException("the signer recorded a token with this verifier before");
            book.Tokens.Add(new SignerTokenRow(verifier, product, token.Group, token.Ceiling ?? [], expires, now, Machine: machine));
            return 0;
        }, ct);
        return SignerAnswer.Ok();
    }


    private async Task<SignerAnswer> CancelTokenAsync(string? verifier, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        await Records.ChangeAsync(book =>
        {
            var index = book.Tokens.FindIndex(t => t.Verifier == verifier);
            if (index >= 0 && book.Tokens[index] is { SpentAt: null, CancelledAt: null } waiting) book.Tokens[index] = waiting with { CancelledAt = now };
            return 0;
        }, ct);
        return SignerAnswer.Ok();
    }

    // a server's join: the token must be one this signer recorded and still waiting, the proof must verify with its key over the suite's root, and the
    // certificate names the token's kind and group and the instance and address the proof covers; the token's ceiling is kept on the certificate's row
    private async Task<SignerAnswer> JoinAsync(SignerRequest request, CancellationToken ct)
    {
        var join = request.ServerJoin ?? throw new SignerRefusedException("the join carries no join request");
        var verifier = join.TokenKey ?? "";
        var token = await WaitingTokenAsync(verifier, ct);
        if (join.Proof is null || Base64Url.Decode(join.Proof) is not { } proof || !ConsoleSigningKey.Verify(Base64Url.Decode(verifier), JoinProof.Request(Authority.Fingerprint, join), proof))
            throw new SignerRefusedException("the join's proof does not verify with the token's key over this suite's root");
        if (join.Product != token.Product) throw new SignerRefusedException($"the token is for a {token.Product}, and the join is a {join.Product}'s");
        var kind = SuiteKinds.ForProduct(token.Product);
        if (!SuiteKinds.IsServer(kind))
            throw new SignerRefusedException($"the token is for a {token.Product}, and a server's join issues only the kinds {string.Join(", ", SuiteKinds.Servers)}, not {kind ?? "no kind"}; a machine joins by its host's join");
        if (join.Group is { } asked && asked != token.Group) throw new SignerRefusedException($"the token is for {(token.Group is null ? "no group" : "group " + token.Group)}, and the server is in group {asked}");
        // a token that names no group lets the console place the server; a token that names one decides
        var expected = Expected(request.Name);
        var group = token.Group ?? (expected?.Kind == kind ? expected.Group : null) ?? SuiteKinds.DefaultGroup(kind);
        if (join.InstanceId is null || join.Address is null || !Uri.TryCreate(join.Address, UriKind.Absolute, out var address))
            throw new SignerRefusedException("the join names no instance or no address");
        SuiteName name;
        try { name = SuiteName.Of(TrustDomain, kind, SuiteKinds.NameGroup(kind, group), join.InstanceId); }
        catch (ArgumentException ex) { throw new SignerRefusedException(ex.Message, ex); }
        if (expected is not null && expected != name) throw new SignerRefusedException($"the console asked for a certificate for {expected}, and the token and the join give {name}");
        return Issued(await IssueAsync(join.CertificateRequest, name, [address.IdnHost], token.Ceiling, null, ct, spend: verifier));
    }

    // a machine's join: as a server's, with the host's proof; the certificate names the host id the console gives it and the machine the token names. A
    // host that states another machine is refused, and so is a join for a machine that holds a host's certificate that has not ended and is not revoked,
    // so one token cannot take the name of a machine the policy places a zone's vault node on
    // Design: docs/suite-trust.md#a-machines-name
    private async Task<SignerAnswer> HostJoinAsync(SignerRequest request, CancellationToken ct)
    {
        var join = request.MachineJoin ?? throw new SignerRefusedException("the join carries no host's join request");
        var verifier = join.TokenKey ?? "";
        var token = await WaitingTokenAsync(verifier, ct);
        if (join.Proof is null || Base64Url.Decode(join.Proof) is not { } proof || !ConsoleSigningKey.Verify(Base64Url.Decode(verifier), HostJoinProof.Join(Authority.Fingerprint, join), proof))
            throw new SignerRefusedException("the join's proof does not verify with the token's key over this suite's root");
        if (token.Product != HostJoinPaths.Product) throw new SignerRefusedException($"the token is for a {token.Product}, not a machine");
        if (Expected(request.Name) is not { Kind: SuiteKinds.Host } name) throw new SignerRefusedException("the console names no host for the machine");
        if (token.Machine is not { } machine)
            throw new SignerRefusedException("the token names no machine: it was recorded before a machine's token named its machine; make a new token for the machine on the console");
        if (!MachineName.Same(join.Machine, machine))
            throw new SignerRefusedException($"the token was made for the machine {machine}, and the host joins as {join.Machine ?? "no machine"}");
        var certificate = await IssueAsync(join.CertificateRequest, name, [machine], [], join.PublicKey, ct, spend: verifier, machine: machine);
        return Issued(certificate);
    }

    private SuiteName? Expected(string? text)
    {
        if (text is null) return null;
        var name = SuiteName.Read(text, out var problem) ?? throw new SignerRefusedException(problem!);
        return name.Domain == TrustDomain ? name : throw new SignerRefusedException($"{name} is not in the suite's trust domain {TrustDomain}");
    }

    private async Task<SignerTokenRow> WaitingTokenAsync(string verifier, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        var token = await Records.ReadAsync(book => book.Tokens.FirstOrDefault(t => t.Verifier == verifier), ct)
            ?? throw new SignerRefusedException("the signer recorded no join token with this verifier");
        if (token.SpentAt is { } spent) throw new SignerRefusedException($"the token was spent at {spent:u}");
        if (token.CancelledAt is { } cancelled) throw new SignerRefusedException($"the token was cancelled at {cancelled:u}");
        if (token.ExpiresAt <= now) throw new SignerRefusedException($"the token expired at {token.ExpiresAt:u}");
        return token;
    }

    // the console's own certificate: issued when the signer holds no current one for a console; after that the console renews like any peer
    private async Task<SignerAnswer> ConsoleAsync(SignerRequest request, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        if (request.Instance is not { } instance) throw new SignerRefusedException("the request names no console");
        SuiteName name;
        try { name = SuiteName.Of(TrustDomain, SuiteKinds.Console, null, instance); }
        catch (ArgumentException ex) { throw new SignerRefusedException(ex.Message, ex); }
        var current = await Records.ReadAsync(book => book.Certificates.FirstOrDefault(c => c.RevokedAt is null && c.NotAfter > now
            && SuiteName.Parse(c.Name) is { Kind: SuiteKinds.Console }), ct);
        if (current is not null)
            throw new SignerRefusedException($"the signer holds a current certificate for {current.Name} (serial {current.Serial}, until {current.NotAfter:u}); the console renews it with its key");
        return Issued(await IssueAsync(request.Request, name, request.Addresses ?? [], [], null, ct));
    }

    // the console's management key: asked with the console's current certificate, which the signer issued and did not revoke, and signed with its key,
    // so a copy of the console's volume without that key gets none; the key names the console the certificate names, for an hour
    // Design: docs/suite-trust.md#the-consoles-management-key
    private async Task<SignerAnswer> ManagementKeyAsync(SignerRequest request, CancellationToken ct)
    {
        if (request.Certificate is null || request.Proof is null) throw new SignerRefusedException("the request carries no console certificate or no proof signed with its key");
        using var caller = Load(request.Certificate);
        var row = await KnownAsync(caller, ct);
        if (SuiteName.Parse(row.Name) is not { Kind: SuiteKinds.Console } console)
            throw new SignerRefusedException($"a management key is the console's, and {row.Name} is not a console");
        var now = _clock.GetUtcNow();
        await ProvenAsync(request.Proof, caller, ProofCalls.ManagementKey, row.Name, request.Request, ct);
        if (Base64Url.Decode(request.Request ?? "") is not { Length: ConsoleSigningKey.PublicKeyLength } key)
            throw new SignerRefusedException("the management key is not a 32-byte Ed25519 public key in base64url");
        KeyListOrRefuse();
        return SignerAnswer.Ok() with { ManagementKey = DbDataKit.Trust.ManagementKey.Sign(Authority, console.Instance, key, now), NotAfter = now + DbDataKit.Trust.ManagementKey.Lifetime };
    }

    // a version's message signed with the publisher key; any other bytes are refused, so the key that vouches for versions signs nothing else
    // Design: docs/publishing.md#who-signs-a-version
    private SignerAnswer SignVersion(string? message)
    {
        byte[] bytes;
        try { bytes = Convert.FromBase64String(message ?? ""); }
        catch (FormatException ex) { throw new SignerRefusedException("the message to sign is not base64: " + ex.Message, ex); }
        if (bytes.Length > VersionMessage.MaxLength)
            throw new SignerRefusedException($"the version's message is {bytes.Length} bytes, longer than the {VersionMessage.MaxLength} bytes the signer signs");
        if (!VersionMessage.Is(bytes))
            throw new SignerRefusedException($"the signer signs with its publisher key only a version's message, which starts with {VersionMessage.Plain} or {VersionMessage.WithBuild}");
        return SignerAnswer.Ok() with { Signature = Publisher.Sign(bytes) };
    }

    private async Task<SignerAnswer> RenewAsync(SignerRequest request, CancellationToken ct)
    {
        if (request.Certificate is null || request.Proof is null) throw new SignerRefusedException("the renewal carries no certificate or no proof signed with the peer's current key");
        using var caller = Load(request.Certificate);
        var row = await KnownAsync(caller, ct);
        await ProvenAsync(request.Proof, caller, ProofCalls.Renew, row.Name, request.Request, ct);
        if (await Records.ReadAsync(book => book.Policy?.RestoredAt, ct) is { } restored)
            throw new SignerRefusedException($"the signer's records were restored from a backup (found at {restored:u}), and it renews no certificate until a person confirms it on the signer's machine");
        var name = SuiteName.Parse(row.Name)!;
        var addresses = SuiteCertificates.AddressesOf(caller);
        // a host's certificate recorded before the signer kept its machine takes the one machine the certificate names, so the renewed certificate
        // counts as that machine's at its next join
        var machine = row.Machine ?? (name.Kind == SuiteKinds.Host && addresses.Count == 1 && MachineName.Is(addresses[0]) ? addresses[0] : null);
        return Issued(await IssueAsync(request.Request, name, addresses, row.Ceiling ?? [], row.HostKey, ct, machine: machine));
    }

    // a vault node's certificate, or the certificate of the zone's reconciler on the node's machine: the caller is a host whose certificate the signer
    // issued, the request is signed with that certificate's key, the name the console expects is the vault node (or the reconciler) of the machine the
    // host's certificate names, and the policy the signer signed last places that zone's node on that machine (a zone that names no machine has its node
    // on the console's machine, which the console says the host is). The certificate names the machine, and is revoked with the host.
    // Design: docs/vaults.md#the-nodes-certificate
    private async Task<SignerAnswer> VaultAsync(SignerRequest request, CancellationToken ct)
    {
        if (request.Certificate is null || request.Proof is null) throw new SignerRefusedException("the request carries no host's certificate or no proof signed with the host's key");
        using var caller = Load(request.Certificate);
        var row = await KnownAsync(caller, ct);
        if (SuiteName.Parse(row.Name)?.Kind != SuiteKinds.Host)
            throw new SignerRefusedException($"a vault node's or a zone's reconciler's certificate is asked for by the host of the node's machine, and {row.Name} is not a host");
        // the proof names the certificate asked for, so a proof made for one node or for the reconciler is refused for another
        await ProvenAsync(request.Proof, caller, ProofCalls.Vault, request.Name ?? "", request.Request, ct);
        if (Expected(request.Name) is not { Kind: SuiteKinds.Vault or SuiteKinds.Reconciler, Group: { } zone } name)
            throw new SignerRefusedException("the console names no vault node or reconciler of a zone");
        var machine = SuiteCertificates.AddressesOf(caller).FirstOrDefault() ?? throw new SignerRefusedException($"the certificate of {row.Name} names no machine");
        if (!string.Equals(name.Instance, machine, StringComparison.OrdinalIgnoreCase))
            throw new SignerRefusedException($"the console asked for {name}, and the host's certificate is of the machine {machine}");
        var (text, restored) = await Records.ReadAsync(book => (book.Policy?.Text, book.Policy?.RestoredAt), ct);
        if (restored is { } at)
            throw new SignerRefusedException($"the signer's records were restored from a backup (found at {at:u}), and it issues no certificate until a person confirms it on the signer's machine");
        TrustPolicy policy;
        try { policy = text is null ? TrustPolicy.Empty : TrustPolicy.Read(text, TrustPolicy.FileName); }
        catch (TrustPolicyException ex) { throw new SignerRefusedException(ex.Message, ex); }
        if (policy.VaultNodeOn(machine, request.ConsoleMachine == true) is not { } placed || placed.Zone.Name != zone)
            throw new SignerRefusedException($"the policy the signer signed last places no node of the zone '{zone}' on the machine {machine}");
        return Issued(await IssueAsync(request.Request, name, [machine], [], row.HostKey, ct));
    }

    // the zone's seal key for the host of its cluster's first node, made here and sealed for the request's key; the signer keeps that it gave it, and
    // makes a new one for the first node's host while the cluster is not set up (an answer lost on its way leaves the host without one)
    // Design: docs/vaults.md#the-seal-key
    private async Task<SignerAnswer> SealAsync(SignerRequest request, CancellationToken ct)
    {
        if (request.Certificate is null || request.Proof is null) throw new SignerRefusedException("the request carries no host's certificate or no proof signed with the host's key");
        using var caller = Load(request.Certificate);
        var row = await KnownAsync(caller, ct);
        if (SuiteName.Parse(row.Name)?.Kind != SuiteKinds.Host)
            throw new SignerRefusedException($"a zone's seal key is asked for by the host of a node's machine, and {row.Name} is not a host");
        await ProvenAsync(request.Proof, caller, ProofCalls.Seal, row.Name, request.Request, ct);
        VaultSealRequest asked;
        try { asked = VaultSealRequest.Read(request.Request); }
        catch (ArgumentException ex) { throw new SignerRefusedException(ex.Message, ex); }
        var machine = SuiteCertificates.AddressesOf(caller).FirstOrDefault() ?? throw new SignerRefusedException($"the certificate of {row.Name} names no machine");
        if (!string.Equals(asked.Node, machine, StringComparison.OrdinalIgnoreCase))
            throw new SignerRefusedException($"the request names the node {asked.Node}, and the host's certificate is of the machine {machine}");
        using var recipient = Refuse(() => VaultSealKey.ReadRequest(asked.Key));
        var now = _clock.GetUtcNow();
        return await Records.ChangeAsync(book =>
        {
            if (book.Policy?.RestoredAt is { } at)
                throw new SignerRefusedException($"the signer's records were restored from a backup (found at {at:u}), and it makes no seal key until a person confirms it on the signer's machine");
            TrustPolicy policy;
            try { policy = book.Policy?.Text is { } text ? TrustPolicy.Read(text, TrustPolicy.FileName) : TrustPolicy.Empty; }
            catch (TrustPolicyException ex) { throw new SignerRefusedException(ex.Message, ex); }
            if (policy.VaultNodeOn(machine, request.ConsoleMachine == true) is not { } placed || placed.Zone.Name != asked.Zone)
                throw new SignerRefusedException($"the policy the signer signed last places no node of the zone '{asked.Zone}' on the machine {machine}");
            var given = book.Seals.FindIndex(s => s.Zone == asked.Zone);
            if (given >= 0 && book.Seals[given].SetUpAt is not null) return SignerAnswer.Ok() with { SealHeld = true };
            if (!placed.Zone.Keeps.IsFirst(placed.Node))
                return SignerAnswer.Ok() with { SealHeld = true };
            var key = RandomNumberGenerator.GetBytes(VaultSealKey.Length);
            try
            {
                var wrapped = VaultSealKey.Wrap(key, asked.Zone, recipient);
                var seal = new SignerSealRow(asked.Zone, machine, now);
                if (given >= 0) book.Seals[given] = seal;
                else book.Seals.Add(seal);
                return SignerAnswer.Ok() with { SealKey = wrapped };
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }, ct);
    }

    // the host of the zone's first node set the cluster up: recorded with the cluster's id, so the signer makes no second seal key for the zone and
    // every host of the zone can tell its cluster from another; a later report of that host (after a person reset the cluster) replaces the id
    // Design: docs/vaults.md#setting-up-the-cluster
    private async Task<SignerAnswer> SealSetUpAsync(SignerRequest request, CancellationToken ct)
    {
        if (request.Certificate is null || request.Proof is null) throw new SignerRefusedException("the request carries no host's certificate or no proof signed with the host's key");
        using var caller = Load(request.Certificate);
        var row = await KnownAsync(caller, ct);
        if (SuiteName.Parse(row.Name)?.Kind != SuiteKinds.Host)
            throw new SignerRefusedException($"a cluster's set-up is recorded for the host of its first node, and {row.Name} is not a host");
        await ProvenAsync(request.Proof, caller, ProofCalls.SealSetUp, row.Name, request.Request, ct);
        var report = Refuse(() => VaultSetUpReport.Read(request.Request));
        var zone = report.Zone;
        var machine = SuiteCertificates.AddressesOf(caller).FirstOrDefault() ?? throw new SignerRefusedException($"the certificate of {row.Name} names no machine");
        var now = _clock.GetUtcNow();
        return await Records.ChangeAsync(book =>
        {
            TrustPolicy policy;
            try { policy = book.Policy?.Text is { } text ? TrustPolicy.Read(text, TrustPolicy.FileName) : TrustPolicy.Empty; }
            catch (TrustPolicyException ex) { throw new SignerRefusedException(ex.Message, ex); }
            if (policy.VaultNodeOn(machine, request.ConsoleMachine == true) is not { } placed || placed.Zone.Name != zone || !placed.Zone.Keeps.IsFirst(placed.Node))
                throw new SignerRefusedException($"the policy the signer signed last places no first node of the zone '{zone}' on the machine {machine}");
            var given = book.Seals.FindIndex(s => s.Zone == zone);
            if (given < 0) book.Seals.Add(new SignerSealRow(zone, machine, now, now, report.Cluster));
            else if (book.Seals[given].Cluster != report.Cluster || book.Seals[given].SetUpAt is null)
                book.Seals[given] = book.Seals[given] with { SetUpAt = now, Cluster = report.Cluster };
            return SignerAnswer.Ok();
        }, ct);
    }

    // whether the zone's cluster was set up by the host of its first node, for a host whose node the policy places in the zone: a host writes the
    // zone's rules only into a cluster set up so, and the first node's host refuses a cluster someone else initialised
    // Design: docs/vaults.md#a-cluster-someone-else-initialised
    private async Task<SignerAnswer> SealStateAsync(SignerRequest request, CancellationToken ct)
    {
        if (request.Certificate is null || request.Proof is null) throw new SignerRefusedException("the request carries no host's certificate or no proof signed with the host's key");
        using var caller = Load(request.Certificate);
        var row = await KnownAsync(caller, ct);
        if (SuiteName.Parse(row.Name)?.Kind != SuiteKinds.Host)
            throw new SignerRefusedException($"whether a cluster is set up is asked by the host of one of its nodes, and {row.Name} is not a host");
        await ProvenAsync(request.Proof, caller, ProofCalls.SealState, row.Name, request.Request, ct);
        var zone = request.Request ?? "";
        var machine = SuiteCertificates.AddressesOf(caller).FirstOrDefault() ?? throw new SignerRefusedException($"the certificate of {row.Name} names no machine");
        return await Records.ReadAsync(book =>
        {
            TrustPolicy policy;
            try { policy = book.Policy?.Text is { } text ? TrustPolicy.Read(text, TrustPolicy.FileName) : TrustPolicy.Empty; }
            catch (TrustPolicyException ex) { throw new SignerRefusedException(ex.Message, ex); }
            if (policy.VaultNodeOn(machine, request.ConsoleMachine == true) is not { } placed || placed.Zone.Name != zone)
                throw new SignerRefusedException($"the policy the signer signed last places no node of the zone '{zone}' on the machine {machine}");
            var setUp = book.Seals.FirstOrDefault(s => s.Zone == zone && s.SetUpAt is not null);
            return SignerAnswer.Ok() with { SetUp = setUp is not null, Cluster = setUp?.Cluster };
        }, ct);
    }

    private static T Refuse<T>(Func<T> read)
    {
        try { return read(); }
        catch (ArgumentException ex) { throw new SignerRefusedException(ex.Message, ex); }
    }

    private static X509Certificate2 Load(string base64)
    {
        try { return X509CertificateLoader.LoadCertificate(Convert.FromBase64String(base64)); }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { throw new SignerRefusedException("the certificate is not base64 DER of a certificate: " + ex.Message, ex); }
    }

    // a certificate this signer issued, not revoked and not ended
    private async Task<SignerCertificateRow> KnownAsync(X509Certificate2 caller, CancellationToken ct)
    {
        var fingerprint = CertificateFingerprint.Of(caller);
        var row = await Records.ReadAsync(book => book.Certificates.FirstOrDefault(c => c.Fingerprint == fingerprint), ct)
            ?? throw new SignerRefusedException("its certificate was not issued by this suite's signer; join the peer to the console again");
        if (row.RevokedAt is { } revoked) throw new SignerRefusedException($"its certificate ({row.Name}) was revoked at {revoked:u}: the peer was forgotten on the console");
        if (row.NotAfter + SuiteClock.Tolerance < _clock.GetUtcNow()) throw new SignerRefusedException($"its certificate ({row.Name}) ended at {row.NotAfter:u}; join the peer to the console again");
        return row;
    }

    // the proof of a call signed with the caller's certificate key, for this call and this name, within the clock tolerance, with a nonce the signer
    // has not taken before: the nonce is kept in the records for its life, so a proof replayed after the signer restarts is refused too
    private async Task ProvenAsync(PeerProof? proof, X509Certificate2 caller, string call, string name, string? request, CancellationToken ct)
    {
        if (proof is null) throw new SignerRefusedException($"the {call} request carries no proof signed with the key of the certificate it was made with");
        var now = _clock.GetUtcNow();
        if (proof.Problem(caller, call, name, request ?? "", now) is { } unproven) throw new SignerRefusedException(unproven);
        await Records.ChangeAsync(book =>
        {
            if (book.Nonces.Any(n => n.Nonce == proof.Nonce)) throw new SignerRefusedException($"the {call} request's nonce was used before; a signed request is never replayed");
            book.Nonces.Add(new SignerNonceRow(proof.Nonce, now));
            return 0;
        }, ct);
    }

    // issues and records the certificate with its ceiling, which every policy signed from then on lists by its name; spend: the verifier of the token
    // the join spends; machine: a host's machine, which a join may take only while no other host's certificate of that machine stands (checked under
    // the records' lock, with the spending)
    private async Task<X509Certificate2> IssueAsync(string? request, SuiteName name, IReadOnlyList<string> addresses, IReadOnlyList<string> ceiling, string? hostKey,
        CancellationToken ct, string? spend = null, string? machine = null)
    {
        if (SuiteAuthority.RequestProblem(request) is { } problem) throw new SignerRefusedException(problem);
        var now = _clock.GetUtcNow();
        X509Certificate2 certificate;
        try { certificate = Authority.Issue(Convert.FromBase64String(request!), name, addresses, now); }
        catch (Exception ex) when (ex is SuiteIssueException or ArgumentException) { throw new SignerRefusedException(ex.Message, ex); }
        try
        {
            await Records.ChangeAsync(book =>
            {
                if (spend is not null && machine is not null && book.Certificates.FirstOrDefault(c => c.RevokedAt is null && c.NotAfter > now && MachineName.Same(c.Machine, machine)
                    && SuiteName.Parse(c.Name)?.Kind == SuiteKinds.Host) is { } held)
                    throw new SignerRefusedException($"the machine {machine} holds a host's certificate already ({held.Name}, serial {held.Serial}, until {held.NotAfter:u}): " +
                        $"forget the machine first (sudo dbdatakit host forget {machine} on the console's machine), which revokes it");
                if (spend is not null)
                {
                    // the token is spent under the records' lock, so two joins with one token cannot both be issued a certificate
                    var index = book.Tokens.FindIndex(t => t.Verifier == spend);
                    if (index < 0 || book.Tokens[index] is not { SpentAt: null, CancelledAt: null } waiting || waiting.ExpiresAt <= now)
                        throw new SignerRefusedException("the token was spent by another join at the same time");
                    book.Tokens[index] = waiting with { SpentAt = now };
                }
                book.Certificates.Add(new SignerCertificateRow(certificate.SerialNumber, CertificateFingerprint.Of(certificate), name.ToString(), name.Instance,
                    new DateTimeOffset(certificate.NotAfter.ToUniversalTime()), now, null, hostKey, machine, ceiling.Count > 0 ? [.. ceiling] : null));
                return 0;
            }, ct);
        }
        catch
        {
            certificate.Dispose();
            throw;
        }
        return certificate;
    }

    private SignerAnswer Issued(X509Certificate2 certificate)
    {
        using (certificate)
            return SignerAnswer.Ok() with
            {
                Certificate = Convert.ToBase64String(certificate.RawData),
                Issuing = Convert.ToBase64String(Authority.Issuing.RawData),
                Root = Convert.ToBase64String(Authority.Root.RawData),
            };
    }

    private async Task<SignerAnswer> RevokeAsync(string? instance, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(instance)) throw new SignerRefusedException("the revocation names no instance");
        var now = _clock.GetUtcNow();
        var revoked = await Records.ChangeAsync(book =>
        {
            var count = 0;
            var hostKeys = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < book.Certificates.Count; i++)
                if (book.Certificates[i] is { RevokedAt: null } c && c.Instance == instance && c.NotAfter > now)
                {
                    book.Certificates[i] = c with { RevokedAt = now };
                    if (c.HostKey is { } key && SuiteName.Parse(c.Name)?.Kind == SuiteKinds.Host) hostKeys.Add(key);
                    count++;
                }
            // a forgotten host's vault node and the zone's reconciler on its machine go with it: their certificates carry the host's key
            for (var i = 0; i < book.Certificates.Count; i++)
                if (book.Certificates[i] is { RevokedAt: null, HostKey: { } key } c && hostKeys.Contains(key) && c.NotAfter > now
                    && SuiteName.Parse(c.Name)?.Kind is SuiteKinds.Vault or SuiteKinds.Reconciler)
                {
                    book.Certificates[i] = c with { RevokedAt = now };
                    count++;
                }
            return count;
        }, ct);
        return SignerAnswer.Ok() with { Revoked = revoked };
    }

    /// <summary>
    /// How far above the signer's time, in seconds, a held number may be. A policy's number is the time in seconds when it was signed, or one above the
    /// number before when policies change faster than once a second, so a number the signer signed is never much above the time.
    /// </summary>
    public static readonly TimeSpan HeldAhead = TimeSpan.FromHours(1);

    // the policy, numbered and signed: its text must read; its number grows whenever what it says changes and is never below the current time in seconds,
    // and a peer that proves it holds a number at or above the signer's own means the signer's records were restored, so it renews nothing until a person
    // confirms it. A held number the peer did not prove, or one far above the time, is not taken: it changes neither the number nor the signer's mode,
    // and the answer says why
    // Design: docs/suite-trust.md#a-restored-console
    private async Task<SignerAnswer> PublishAsync(SignerRequest request, CancellationToken ct)
    {
        KeyListOrRefuse();
        var now = _clock.GetUtcNow();
        string? heldRefused = null;
        var (sequence, restored, policy, widened, parts) = await Records.ChangeAsync(book =>
        {
            var row = book.Policy;
            var text = request.PolicyText ?? row?.Text;
            TrustPolicy policy;
            try { policy = text is null ? TrustPolicy.Empty : TrustPolicy.Read(text, TrustPolicy.FileName); }
            catch (TrustPolicyException ex) { throw new SignerRefusedException(ex.Message, ex); }
            RevokeUnplaced(book, policy, now);
            // a zone the suite no longer runs a cluster for has no seal key: one named again starts a new cluster with a new key
            book.Seals.RemoveAll(s => policy.ZonesOrDefault.FirstOrDefault(z => z.Name == s.Zone)?.Keeps is not { RunBySuite: true });
            var revoked = Revoked(book, now);
            var issued = IssuedList(book, now);
            var ceilings = Ceilings(book, now);
            var proxies = Proxies(book, request.Proxies, now);
            var publishers = Publisher.Named;
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                new { zones = policy.Zones, rules = policy.Rules, stale = policy.StaleDays, groups = policy.GroupStaleDays, revoked = revoked.Select(r => r.Serial), issued = issued.Select(i => i.Fingerprint),
                    ceilings, publishers, issuing = CertificateFingerprint.Of(Authority.Issuing), proxies }, SignerProtocol.Json)))).ToLowerInvariant();
            var sequence = row?.Sequence ?? 0;
            var restoredAt = row?.RestoredAt;
            if (row is null || row.Digest != digest) sequence = Math.Max(sequence + 1, now.ToUnixTimeSeconds());
            if (request.Held is { } held && held.Number >= sequence)
            {
                if (HeldProblem(book, held, now) is { } why) heldRefused = why;
                else
                {
                    sequence = Math.Max(held.Number + 1, now.ToUnixTimeSeconds());
                    restoredAt ??= now;
                }
            }
            var widened = row?.Text != text ? Widened(row?.Text, policy) : [];
            book.Policy = new SignerPolicyRow(sequence, digest, text, restoredAt) { Proxies = [.. proxies] };
            // each part asked for, with the same number: a peer is sent only what concerns its zones
            var parts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var key in (request.Parts ?? []).Distinct(StringComparer.Ordinal))
            {
                PolicyPart part;
                try { part = PolicyParts.For(key, policy, revoked, issued, proxies, ceilings); }
                catch (ArgumentException ex) { throw new SignerRefusedException(ex.Message, ex); }
                parts[key] = PublishedPolicy.Sign(Authority, sequence, now, part.Policy, part.Revoked, publishers, part.Certificates, part.Proxies, key, part.Ceilings);
            }
            return (sequence, restoredAt, PublishedPolicy.Sign(Authority, sequence, now, policy, revoked, publishers, issued, proxies, ceilings: ceilings), widened, parts);
        }, ct);
        return SignerAnswer.Ok() with
        {
            Policy = policy, Sequence = sequence, RestoredAt = restored, Widened = widened.Count > 0 ? [.. widened] : null, Parts = parts.Count > 0 ? parts : null,
            HeldRefused = heldRefused,
        };
    }

    // why a held number at or above the signer's own is not taken; null when it is, and its proof's nonce is taken then. The peer's certificate must
    // chain to the suite's root through the signer's issuing key and not be one it revoked; it need not be in the records, since a certificate renewed
    // after the copy the records were restored from is not
    private string? HeldProblem(SignerBook book, SignerHeld held, DateTimeOffset now)
    {
        var ceiling = now.ToUnixTimeSeconds() + (long)HeldAhead.TotalSeconds;
        if (held.Number > ceiling)
            return $"a peer says it holds policy number {held.Number}, more than {HeldAhead.TotalMinutes:0} minutes above the signer's time ({now.ToUnixTimeSeconds()}); the signer signed no such number";
        if (held.Certificate is null || held.Proof is null) return $"a peer says it holds policy number {held.Number} with no certificate or no proof signed with its key";
        X509Certificate2 caller;
        try { caller = Load(held.Certificate); }
        catch (SignerRefusedException ex)
        {
            // recovery: a certificate that does not read proves nothing; the number is not taken, and the answer says why
            return $"a peer says it holds policy number {held.Number}, and {ex.Message}";
        }
        using (caller)
        {
            if (SuitePeers.ChainProblem(caller, Authority.Root, [Authority.Issuing], now) is { } chain) return $"a peer says it holds policy number {held.Number}, and {chain}";
            if (SuiteCertificates.NameOf(caller) is not { } name) return $"a peer says it holds policy number {held.Number}, and its certificate names no peer of the suite";
            var fingerprint = CertificateFingerprint.Of(caller);
            if (book.Certificates.FirstOrDefault(c => c.Fingerprint == fingerprint && c.RevokedAt is not null) is { } revoked)
                return $"{name} says it holds policy number {held.Number}, and its certificate was revoked at {revoked.RevokedAt:u}";
            if (held.Proof.Problem(caller, ProofCalls.Held, name.ToString(), HeldNumber.Text(held.Number), now) is { } unproven)
                return $"{name} says it holds policy number {held.Number}, and {unproven}";
            if (book.Nonces.Any(n => n.Nonce == held.Proof.Nonce)) return $"{name} says it holds policy number {held.Number} with a proof whose nonce was used before";
            book.Nonces.Add(new SignerNonceRow(held.Proof.Nonce, now));
            return null;
        }
    }

    // the proxies the console named that hold a current certificate of the signer's for the same instance and group: a caller takes a proxy's address
    // from the policy, so the signer lists no address for a peer it did not issue
    private static List<JoinedProxy> Proxies(SignerBook book, JoinedProxy[]? named, DateTimeOffset now)
    {
        if (named is null) return [];
        var current = book.Certificates.Where(c => c.RevokedAt is null && c.NotAfter > now - SuiteClock.Tolerance).Select(c => SuiteName.Parse(c.Name))
            .OfType<SuiteName>().Where(n => n.Kind == SuiteKinds.Proxy).Select(n => (n.Instance, n.Group)).ToHashSet();
        return [.. named.Where(p => current.Contains((p.Instance, p.Group))).DistinctBy(p => p.Instance).OrderBy(p => p.Instance, StringComparer.Ordinal)];
    }

    // a vault node's certificate, or a zone's reconciler's, whose zone no longer places a node on its machine is revoked by the policy that drops it, so
    // the machine reads none of the zone's secrets and writes none of its rules from then on; a zone that names no machine keeps its node on the
    // console's machine
    private static void RevokeUnplaced(SignerBook book, TrustPolicy policy, DateTimeOffset now)
    {
        for (var i = 0; i < book.Certificates.Count; i++)
            if (book.Certificates[i] is { RevokedAt: null } c && c.NotAfter > now && SuiteName.Parse(c.Name) is { Kind: SuiteKinds.Vault or SuiteKinds.Reconciler } node
                && !(policy.ZonesOrDefault.FirstOrDefault(z => z.Name == node.Group)?.Keeps is { RunBySuite: true } vault
                    && (vault.OnConsoleMachine || vault.Nodes.Any(n => string.Equals(n.Machine, node.Instance, StringComparison.OrdinalIgnoreCase)))))
                book.Certificates[i] = c with { RevokedAt = now };
    }

    private static List<RevokedCertificate> Revoked(SignerBook book, DateTimeOffset now) =>
        [.. book.Certificates.Where(c => c.RevokedAt is not null && c.NotAfter > now - SuiteClock.Tolerance).OrderBy(c => c.Serial, StringComparer.Ordinal)
            .Select(c => new RevokedCertificate(c.Serial, c.Name, c.NotAfter))];

    private static List<IssuedCertificate> IssuedList(SignerBook book, DateTimeOffset now) =>
        [.. book.Certificates.Where(c => c.RevokedAt is null && c.NotAfter > now - SuiteClock.Tolerance).OrderBy(c => c.Serial, StringComparer.Ordinal)
            .Select(c => SuiteName.Parse(c.Name) is { } name ? new IssuedCertificate(c.Serial, name.Kind, name.Group, c.Fingerprint) : null).OfType<IssuedCertificate>()];

    // each peer's role ceiling, by its name, from its newest certificate that stands (the last recorded of those issued at the same time): a renewal
    // keeps the ceiling and a new join of the name replaces it, so the console's policy text never sets one
    // Design: docs/suite-trust.md#a-peers-role-ceiling
    private static Dictionary<string, IReadOnlyList<string>> Ceilings(SignerBook book, DateTimeOffset now) =>
        book.Certificates.Where(c => c.RevokedAt is null && c.NotAfter > now - SuiteClock.Tolerance).GroupBy(c => c.Name, StringComparer.Ordinal)
            .Select(g => g.OrderBy(c => c.IssuedAt).Last()).Where(c => c.Ceiling is { Length: > 0 })
            .ToDictionary(c => c.Name, c => (IReadOnlyList<string>)c.Ceiling!, StringComparer.Ordinal);

    // each secret or source read, zone's vault and vault node the new policy grants that the one before did not
    private static List<string> Widened(string? before, TrustPolicy after)
    {
        TrustPolicy old;
        try { old = before is null ? TrustPolicy.Empty : TrustPolicy.Read(before, TrustPolicy.FileName); }
        catch (TrustPolicyException) { old = TrustPolicy.Empty; }
        return [.. Grants(after).Except(Grants(old))];
    }

    // a zone's vault widens too: a new node is a machine that will hold the zone's secrets, and a new provider is another place that holds them
    private static IEnumerable<string> Grants(TrustPolicy policy) => policy.Rules.SelectMany(r =>
        r.ReadSecrets is { } paths ? paths.Select(p => $"{r.Caller} read the secret {p}")
        : r.ReadSource is { } source ? [$"{r.Caller} read the source {source} through {r.Proxy?.ToString() ?? "any proxy"}"]
        : []).Concat(policy.Zones.SelectMany(z => z.Vault is null ? [] : (IEnumerable<string>)[
            $"the zone {z.Name} keep its secrets in {z.Vault.Provider}",
            .. z.Vault.Nodes.Select(n => $"the machine {n.Machine} hold a vault node of the zone {z.Name}")]));

    private async Task<SignerAnswer> CertificatesAsync(string? instance, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        var list = await Records.ReadAsync(book => book.Certificates.Where(c => (instance is null || c.Instance == instance) && c.NotAfter > now)
            .OrderByDescending(c => c.IssuedAt).Select(c => new SignerCertificate(c.Serial, c.Name, c.Instance, c.IssuedAt, c.NotAfter, c.RevokedAt)).ToArray(), ct);
        return SignerAnswer.Ok() with { Certificates = list };
    }

    /// <summary>What the signer's records say now.</summary>
    public async Task<SignerStatus> StatusAsync(CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        var now = _clock.GetUtcNow();
        var held = await ReadAsync(RootName, ct) is not null;
        var keys = Authority.KeyList is { } text ? SuiteKeyList.Verify(text, Authority.Root, "of the signer's keys").Number : (long?)null;
        return await Records.ReadAsync(book => new SignerStatus(Authority.Fingerprint, held, book.Policy?.Sequence ?? 0, book.Policy?.RestoredAt,
            book.Certificates.Count(c => c.NotAfter > now), book.Certificates.Count(c => c.NotAfter > now && c.RevokedAt is not null), Publisher.KeyId, keys), ct);
    }

    private async Task<SignerAnswer> StatusAnswerAsync(CancellationToken ct)
    {
        var status = await StatusAsync(ct);
        return SignerAnswer.Ok() with
        {
            Root = Convert.ToBase64String(Authority.Root.RawData), RootHeld = status.RootHeld, Sequence = status.Sequence, RestoredAt = status.RestoredAt,
            Revoked = status.Revoked, Publisher = status.Publisher,
        };
    }

    /// <summary>
    /// The suite's root sealed under <paramref name="passphrase"/>, and the root's key taken out of the signer's secret store: a command on the signer's
    /// machine. Throws <see cref="InvalidOperationException"/> when the signer no longer holds it.
    /// </summary>
    public async Task<string> ExportRootAsync(string passphrase, CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        if (await ReadAsync(RootName, ct) is not { } held)
            throw new InvalidOperationException("This signer no longer holds the suite's root: it was exported. The export file is where it is kept.");
        using var root = SuiteRoot.Load(held);
        var sealedText = root.ExportSealed(passphrase);
        await _secrets.DeleteAsync(RootName, ct);
        return sealedText;
    }

    /// <summary>
    /// The root sealed under <paramref name="passphrase"/>, still held: the first half of the root's export when the file is written by another process
    /// than the signer's. <see cref="ForgetRootAsync"/> with the file's digest then takes the root out of the store, so a file that could not be written
    /// never costs the root.
    /// </summary>
    public async Task<string> SealRootAsync(string passphrase, CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        if (await ReadAsync(RootName, ct) is not { } held)
            throw new InvalidOperationException("This signer no longer holds the suite's root: it was exported. The export file is where it is kept.");
        using var root = SuiteRoot.Load(held);
        var sealedText = root.ExportSealed(passphrase);
        lock (_sealed) _sealed.Add(Digest(sealedText));
        return sealedText;
    }

    /// <summary>
    /// Takes the root out of the store once the export <see cref="SealRootAsync"/> made, whose sha256 is <paramref name="digest"/>, was written where
    /// the person keeps it; false when this signer made no such export since it started.
    /// </summary>
    public async Task<bool> ForgetRootAsync(string digest, CancellationToken ct = default)
    {
        lock (_sealed)
            if (!_sealed.Contains(digest)) return false;
        await _secrets.DeleteAsync(RootName, ct);
        lock (_sealed) _sealed.Clear();
        return true;
    }

    /// <summary>The digest <see cref="ForgetRootAsync"/> takes: the lower-case hex sha256 of the export's text in UTF-8.</summary>
    public static string Digest(string sealedText) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sealedText)));

    private readonly HashSet<string> _sealed = new(StringComparer.Ordinal);

    /// <summary>
    /// Makes a new issuing key, policy key and publisher key with the root in <paramref name="sealedText"/> (an <see cref="ExportRootAsync"/> file): a
    /// command on the signer's machine, when the keys may have been stolen. The root signs their key list, numbered by the time in seconds and above the
    /// list of the keys they replace (<see cref="SuiteKeyList.NumberAt"/>), so every peer refuses what the old keys sign once it holds the new list,
    /// and keys restored from an older copy and replaced again never repeat a number peers hold. The publisher key it replaces is named retired in every policy
    /// from then on, so the versions it signed stay and no new one signed with it is taken. Throws <see cref="InvalidDataException"/> when the file or the
    /// passphrase is not right, or the root is another suite's.
    /// </summary>
    public async Task ReplaceKeysAsync(string sealedText, string passphrase, CancellationToken ct = default)
    {
        using var root = SuiteRoot.Load(sealedText, passphrase);
        await EnsureAsync(ct);
        if (root.Fingerprint != Authority.Fingerprint)
            throw new InvalidDataException($"The root in the file is {Thumbprints.Format(root.Fingerprint)}; this suite's is {Thumbprints.Format(Authority.Fingerprint)}.");
        var now = _clock.GetUtcNow();
        var number = SuiteKeyList.NumberAt(now, Authority.KeyList is { } held ? SuiteKeyList.Verify(held, root.Certificate, "of the signer's keys").Number : null);
        var publisher = SignerPublisher.Make(now, [.. Publisher.Retired, Publisher.Current with { RetiredAt = now }]);
        var made = root.MakeAuthority(now, number, publisher.KeyId);
        await WriteAsync(AuthorityName, made.Export(), ct);
        await WriteAsync(PublisherName, publisher.Export(), ct);
        var old = _authority;
        _authority = made;
        _publisher = publisher;
        old?.Dispose();
    }

    /// <summary>
    /// Revokes the console's own certificate (every current certificate of the kind <c>console</c>): a command on the signer's machine, when the console
    /// lost the key of its certificate and so can neither renew it nor be issued a new one while the signer holds it. The console is then issued a new
    /// certificate at its next start, and the policy the signer signs next lists the old one as revoked. The names revoked; none when there was none.
    /// Design: docs/suite-trust.md#when-the-console-lost-its-key
    /// </summary>
    public async Task<IReadOnlyList<string>> RevokeConsoleAsync(CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        var now = _clock.GetUtcNow();
        return await Records.ChangeAsync(book =>
        {
            var revoked = new List<string>();
            for (var i = 0; i < book.Certificates.Count; i++)
                if (book.Certificates[i] is { RevokedAt: null } c && c.NotAfter > now && SuiteName.Parse(c.Name)?.Kind == SuiteKinds.Console)
                {
                    book.Certificates[i] = c with { RevokedAt = now };
                    revoked.Add(c.Name);
                }
            return (IReadOnlyList<string>)revoked;
        }, ct);
    }

    /// <summary>
    /// The part <paramref name="key"/> (<see cref="PolicyParts.KeyOf(SuiteName)"/>) of the last policy the signer signed, signed again with the same number and
    /// issued now: a command on the signer's machine, for a peer that cannot reach the console, whose host imports the file
    /// (<c>dbdatakit policy import</c>). Throws <see cref="SignerRefusedException"/> before the signer signed a policy, or for a key that is no part.
    /// Design: docs/suite-trust.md#a-peer-that-cannot-reach-the-console
    /// </summary>
    public async Task<string> ExportPartAsync(string key, CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        KeyListOrRefuse();
        var now = _clock.GetUtcNow();
        return await Records.ReadAsync(book =>
        {
            var row = book.Policy ?? throw new SignerRefusedException("the signer has signed no policy yet; the console has it signed at its start");
            TrustPolicy policy;
            try { policy = row.Text is null ? TrustPolicy.Empty : TrustPolicy.Read(row.Text, TrustPolicy.FileName); }
            catch (TrustPolicyException ex) { throw new SignerRefusedException(ex.Message, ex); }
            PolicyPart part;
            try { part = PolicyParts.For(key, policy, Revoked(book, now), IssuedList(book, now), row.Proxies ?? [], Ceilings(book, now)); }
            catch (ArgumentException ex) { throw new SignerRefusedException(ex.Message, ex); }
            return PublishedPolicy.Sign(Authority, row.Sequence, now, part.Policy, part.Revoked, Publisher.Named, part.Certificates, part.Proxies, key, part.Ceilings);
        }, ct);
    }

    /// <summary>
    /// Puts back the records of a copy the host kept (<paramref name="text"/>, the records file's text): a command on the signer's machine, after its
    /// records were lost. Certificates issued after the copy are not in it, and the signer finds it was restored when a peer holds a higher policy
    /// number, then renews nothing until <see cref="ConfirmRestoreAsync"/>. Throws <see cref="InvalidDataException"/> when the text is not records.
    /// </summary>
    public async Task<SignerStatus> RestoreRecordsAsync(string text, CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        await Records.ReplaceAsync(text, "of the copy", ct);
        return await StatusAsync(ct);
    }

    /// <summary>A person's word, on the signer's machine, that the signer may renew again after its records were restored; false when they were not.</summary>
    public Task<bool> ConfirmRestoreAsync(CancellationToken ct = default) => Records.ChangeAsync(book =>
    {
        if (book.Policy is not { RestoredAt: not null } row) return false;
        book.Policy = row with { RestoredAt = null };
        return true;
    }, ct);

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
