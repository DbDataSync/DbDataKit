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
/// <param name="AdoptedAt">When the signer took over the records the console kept before it; null when it never did.</param>
public sealed record SignerStatus(string Root, bool RootHeld, long Sequence, DateTimeOffset? RestoredAt, int Issued, int Revoked, DateTimeOffset? AdoptedAt);

/// <summary>
/// The suite's signer: it holds the keys that make the suite's trust (the issuing key and the policy key, and the root's key until it is exported) in
/// its own secret store, keeps its own records (<see cref="SignerRecords"/>), and answers the console's requests (<see cref="HandleAsync"/>, the
/// protocol <c>signer/1</c>) by its own rules, never by the console's word:
/// <list type="bullet">
/// <item>it issues a certificate at a join only for a token it recorded when the console made it, still waiting, and checks the join's proof itself
/// with the token's key; the certificate's kind, group and ceiling are the token's;</item>
/// <item>it renews a certificate only against a request signed with that certificate's key, and only one it issued and did not revoke;</item>
/// <item>it signs a policy only when its text reads as a policy, numbers it above every policy it signed before, and lists the certificates it issued
/// and revoked from its own records.</item>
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

    private readonly ISecretStore _secrets;
    private readonly ISecretProvider _provider;
    private readonly TimeProvider _clock;
    private readonly RenewalNonces _nonces = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SuiteAuthority? _authority;

    /// <param name="secrets">The signer's secret store, which keeps its keys.</param>
    /// <param name="provider">The same store, read.</param>
    /// <param name="folder">The signer's folder, where its records are kept.</param>
    /// <param name="clock">The clock.</param>
    public SuiteSigner(ISecretStore secrets, ISecretProvider provider, string folder, TimeProvider? clock = null)
    {
        _secrets = secrets;
        _provider = provider;
        _clock = clock ?? TimeProvider.System;
        Records = new SignerRecords(folder, _clock);
    }

    /// <summary>The signer's records.</summary>
    public SignerRecords Records { get; }

    private SuiteAuthority Authority => _authority ?? throw new InvalidOperationException("The signer's keys are not open yet.");

    public void Dispose()
    {
        _gate.Dispose();
        Records.Dispose();
        _authority?.Dispose();
    }

    /// <summary>Opens the signer's keys, making the root, the issuing key and the policy key at the first start.</summary>
    public async Task EnsureAsync(CancellationToken ct = default)
    {
        if (_authority is not null) return;
        await _gate.WaitAsync(ct);
        try
        {
            if (_authority is not null) return;
            if (await ReadAsync(AuthorityName, ct) is { } stored)
            {
                _authority = SuiteAuthority.Load(stored);
                return;
            }
            var now = _clock.GetUtcNow();
            using var root = SuiteRoot.Create("s-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(), now);
            var made = root.MakeAuthority(now);
            // the root first: a start that stops between the two writes makes both again, and nothing was issued under the first
            await WriteAsync(RootName, root.Export(), ct);
            await WriteAsync(AuthorityName, made.Export(), ct);
            _authority = made;
        }
        finally { _gate.Release(); }
    }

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
                SignerProtocol.Revoke => await RevokeAsync(request.Instance, ct),
                SignerProtocol.Publish => await PublishAsync(request, ct),
                SignerProtocol.Certificates => await CertificatesAsync(request.Instance, ct),
                SignerProtocol.Status => await StatusAnswerAsync(ct),
                SignerProtocol.Adopt => await AdoptAsync(request.Adoption, ct),
                SignerProtocol.HandOver => await HandOverAsync(request.HandOver, ct),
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
    };

    // a join token, as the console made it: recorded once, for a product the suite joins, a group that is a group name, and a life of at most a day
    private async Task<SignerAnswer> RecordTokenAsync(SignerToken? token, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        if (token?.Verifier is not { } verifier || Base64Url.Decode(verifier) is not { Length: ConsoleSigningKey.PublicKeyLength })
            throw new SignerRefusedException("the token's verifier is missing or not a 32-byte key");
        if (token.Product is not { } product || (product != HostJoinPaths.Product && SuiteKinds.ForProduct(product) is null))
            throw new SignerRefusedException($"the token is for '{token.Product}', which is not a server or a machine that joins the suite");
        if (token.Group is { } group && SuiteName.Parse($"{SuiteName.Scheme}:runner:{group}:x") is null)
            throw new SignerRefusedException($"the token's group '{group}' is not a group name (letters, digits and . _ -)");
        if (token.ExpiresAt is not { } expires || expires <= now || expires > now + JoinTokenText.MaxLifetime + SuiteClock.Tolerance)
            throw new SignerRefusedException($"a join token lives at most {JoinTokenText.MaxLifetime.TotalHours:0} hours from now");
        await Records.ChangeAsync(book =>
        {
            if (book.Tokens.Any(t => t.Verifier == verifier)) throw new SignerRefusedException("the signer recorded a token with this verifier before");
            book.Tokens.Add(new SignerTokenRow(verifier, product, token.Group, token.Ceiling ?? [], expires, now));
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
    // certificate names the token's kind and group, the instance and address the proof covers, and the token's ceiling
    private async Task<SignerAnswer> JoinAsync(SignerRequest request, CancellationToken ct)
    {
        var join = request.ServerJoin ?? throw new SignerRefusedException("the join carries no join request");
        var verifier = join.TokenKey ?? "";
        var token = await WaitingTokenAsync(verifier, ct);
        if (join.Proof is null || Base64Url.Decode(join.Proof) is not { } proof || !ConsoleSigningKey.Verify(Base64Url.Decode(verifier), JoinProof.Request(Authority.Fingerprint, join), proof))
            throw new SignerRefusedException("the join's proof does not verify with the token's key over this suite's root");
        if (join.Product != token.Product) throw new SignerRefusedException($"the token is for a {token.Product}, and the join is a {join.Product}'s");
        var kind = SuiteKinds.ForProduct(token.Product) ?? throw new SignerRefusedException($"the token is for a {token.Product}, which joins by its host, not as a server");
        if (join.Group is { } asked && asked != token.Group) throw new SignerRefusedException($"the token is for {(token.Group is null ? "no group" : "group " + token.Group)}, and the server is in group {asked}");
        // a token that names no group lets the console place the server; a token that names one decides
        var expected = Expected(request.Name);
        var group = token.Group ?? (expected?.Kind == kind ? expected.Group : null) ?? SuiteKinds.DefaultGroup(kind);
        if (join.InstanceId is null || join.Address is null || !Uri.TryCreate(join.Address, UriKind.Absolute, out var address))
            throw new SignerRefusedException("the join names no instance or no address");
        SuiteName name;
        try { name = SuiteName.Of(kind, group, join.InstanceId); }
        catch (ArgumentException ex) { throw new SignerRefusedException(ex.Message, ex); }
        if (expected is not null && expected != name) throw new SignerRefusedException($"the console asked for a certificate for {expected}, and the token and the join give {name}");
        return Issued(await IssueAsync(join.CertificateRequest, name, [address.IdnHost], token.Ceiling, null, ct, spend: verifier));
    }

    // a machine's join: as a server's, with the host's proof; the certificate names the host id the console gives it and the machine the proof covers
    private async Task<SignerAnswer> HostJoinAsync(SignerRequest request, CancellationToken ct)
    {
        var join = request.MachineJoin ?? throw new SignerRefusedException("the join carries no host's join request");
        var verifier = join.TokenKey ?? "";
        var token = await WaitingTokenAsync(verifier, ct);
        if (join.Proof is null || Base64Url.Decode(join.Proof) is not { } proof || !ConsoleSigningKey.Verify(Base64Url.Decode(verifier), HostJoinProof.Join(Authority.Fingerprint, join), proof))
            throw new SignerRefusedException("the join's proof does not verify with the token's key over this suite's root");
        if (token.Product != HostJoinPaths.Product) throw new SignerRefusedException($"the token is for a {token.Product}, not a machine");
        if (Expected(request.Name) is not { Kind: SuiteKinds.Host } name) throw new SignerRefusedException("the console names no host for the machine");
        if (join.Machine is null) throw new SignerRefusedException("the join names no machine");
        var certificate = await IssueAsync(join.CertificateRequest, name, [join.Machine], [], join.PublicKey, ct, spend: verifier);
        return Issued(certificate);
    }

    private SuiteName? Expected(string? text) => text is null ? null : SuiteName.Parse(text) ?? throw new SignerRefusedException($"'{text}' is not a suite name");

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
        try { name = SuiteName.Of(SuiteKinds.Console, null, instance); }
        catch (ArgumentException ex) { throw new SignerRefusedException(ex.Message, ex); }
        var current = await Records.ReadAsync(book => book.Certificates.FirstOrDefault(c => c.RevokedAt is null && c.NotAfter > now
            && SuiteName.Parse(c.Name) is { Kind: SuiteKinds.Console }), ct);
        if (current is not null)
            throw new SignerRefusedException($"the signer holds a current certificate for {current.Name} (serial {current.Serial}, until {current.NotAfter:u}); the console renews it with its key");
        return Issued(await IssueAsync(request.Request, name, request.Addresses ?? [], [], null, ct));
    }

    private async Task<SignerAnswer> RenewAsync(SignerRequest request, CancellationToken ct)
    {
        if (request.Certificate is null || request.Proof is null) throw new SignerRefusedException("the renewal carries no certificate or no proof signed with the peer's current key");
        using var caller = Load(request.Certificate);
        var row = await KnownAsync(caller, ct);
        if (request.Proof.Problem(caller, request.Request ?? "", _clock.GetUtcNow(), _nonces) is { } unproven) throw new SignerRefusedException(unproven);
        if (await Records.ReadAsync(book => book.Policy?.RestoredAt, ct) is { } restored)
            throw new SignerRefusedException($"the signer's records were restored from a backup (found at {restored:u}), and it renews no certificate until a person confirms it on the signer's machine");
        var name = SuiteName.Parse(row.Name)!;
        return Issued(await IssueAsync(request.Request, name, SuiteCertificates.AddressesOf(caller), SuiteCertificates.CeilingOf(caller), row.HostKey, ct));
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

    private async Task<X509Certificate2> IssueAsync(string? request, SuiteName name, IReadOnlyList<string> addresses, IReadOnlyList<string> ceiling, string? hostKey,
        CancellationToken ct, string? spend = null)
    {
        if (SuiteAuthority.RequestProblem(request) is { } problem) throw new SignerRefusedException(problem);
        var now = _clock.GetUtcNow();
        X509Certificate2 certificate;
        try { certificate = Authority.Issue(Convert.FromBase64String(request!), name, addresses, ceiling, now); }
        catch (Exception ex) when (ex is SuiteIssueException or ArgumentException) { throw new SignerRefusedException(ex.Message, ex); }
        try
        {
            await Records.ChangeAsync(book =>
            {
                if (spend is not null)
                {
                    // the token is spent under the records' lock, so two joins with one token cannot both be issued a certificate
                    var index = book.Tokens.FindIndex(t => t.Verifier == spend);
                    if (index < 0 || book.Tokens[index] is not { SpentAt: null, CancelledAt: null } waiting || waiting.ExpiresAt <= now)
                        throw new SignerRefusedException("the token was spent by another join at the same time");
                    book.Tokens[index] = waiting with { SpentAt = now };
                }
                book.Certificates.Add(new SignerCertificateRow(certificate.SerialNumber, CertificateFingerprint.Of(certificate), name.ToString(), name.Instance,
                    new DateTimeOffset(certificate.NotAfter.ToUniversalTime()), now, null, hostKey));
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
            for (var i = 0; i < book.Certificates.Count; i++)
                if (book.Certificates[i] is { RevokedAt: null } c && c.Instance == instance && c.NotAfter > now)
                {
                    book.Certificates[i] = c with { RevokedAt = now };
                    count++;
                }
            return count;
        }, ct);
        return SignerAnswer.Ok() with { Revoked = revoked };
    }

    // the policy, numbered and signed: its text must read; its number grows whenever what it says changes and is never below the current time in seconds,
    // and a peer holding a number at or above the signer's own means the signer's records were restored, so it renews nothing until a person confirms it
    private async Task<SignerAnswer> PublishAsync(SignerRequest request, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        var (sequence, restored, policy, widened) = await Records.ChangeAsync(book =>
        {
            var row = book.Policy;
            var text = request.PolicyText ?? row?.Text;
            TrustPolicy policy;
            try { policy = text is null ? TrustPolicy.Empty : TrustPolicy.Read(text, TrustPolicy.FileName); }
            catch (TrustPolicyException ex) { throw new SignerRefusedException(ex.Message, ex); }
            var revoked = Revoked(book, now);
            var issued = IssuedList(book, now);
            var proxies = Proxies(book, request.Proxies, now);
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                new { zones = policy.Zones, rules = policy.Rules, stale = policy.StaleDays, revoked = revoked.Select(r => r.Serial), issued = issued.Select(i => i.Serial),
                    consoleKey = request.ConsoleKey, issuing = CertificateFingerprint.Of(Authority.Issuing), proxies }, SignerProtocol.Json)))).ToLowerInvariant();
            var sequence = row?.Sequence ?? 0;
            var restoredAt = row?.RestoredAt;
            if (row is null || row.Digest != digest) sequence = Math.Max(sequence + 1, now.ToUnixTimeSeconds());
            if (request.Held is { } held && held >= sequence)
            {
                sequence = Math.Max(held + 1, now.ToUnixTimeSeconds());
                restoredAt ??= now;
            }
            var widened = row?.Text != text ? Widened(row?.Text, policy) : [];
            book.Policy = new SignerPolicyRow(sequence, digest, text, restoredAt);
            return (sequence, restoredAt, PublishedPolicy.Sign(Authority, sequence, now, policy, revoked, request.ConsoleKey, issued, proxies), widened);
        }, ct);
        return SignerAnswer.Ok() with { Policy = policy, Sequence = sequence, RestoredAt = restored, Widened = widened.Count > 0 ? [.. widened] : null };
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

    private static List<RevokedCertificate> Revoked(SignerBook book, DateTimeOffset now) =>
        [.. book.Certificates.Where(c => c.RevokedAt is not null && c.NotAfter > now - SuiteClock.Tolerance).OrderBy(c => c.Serial, StringComparer.Ordinal)
            .Select(c => new RevokedCertificate(c.Serial, c.Name, c.NotAfter))];

    private static List<IssuedCertificate> IssuedList(SignerBook book, DateTimeOffset now) =>
        [.. book.Certificates.Where(c => c.RevokedAt is null && c.NotAfter > now - SuiteClock.Tolerance).OrderBy(c => c.Serial, StringComparer.Ordinal)
            .Select(c => SuiteName.Parse(c.Name) is { } name ? new IssuedCertificate(c.Serial, name.Kind, name.Group) : null).OfType<IssuedCertificate>()];

    // each secret or source read the new policy grants that the one before did not
    private static List<string> Widened(string? before, TrustPolicy after)
    {
        TrustPolicy old;
        try { old = before is null ? TrustPolicy.Empty : TrustPolicy.Read(before, TrustPolicy.FileName); }
        catch (TrustPolicyException) { old = TrustPolicy.Empty; }
        return [.. Grants(after).Except(Grants(old))];
    }

    private static IEnumerable<string> Grants(TrustPolicy policy) => policy.Rules.SelectMany(r =>
        r.ReadSecrets is { } paths ? paths.Select(p => $"{r.Caller} read the secret {p}")
        : r.ReadSource is { } source ? [$"{r.Caller} read the source {source} through {r.Proxy?.ToString() ?? "any proxy"}"]
        : []);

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
        return await Records.ReadAsync(book => new SignerStatus(Authority.Fingerprint, held, book.Policy?.Sequence ?? 0, book.Policy?.RestoredAt,
            book.Certificates.Count(c => c.NotAfter > now), book.Certificates.Count(c => c.NotAfter > now && c.RevokedAt is not null), book.AdoptedAt), ct);
    }

    private async Task<SignerAnswer> StatusAnswerAsync(CancellationToken ct)
    {
        var status = await StatusAsync(ct);
        return SignerAnswer.Ok() with
        {
            Root = Convert.ToBase64String(Authority.Root.RawData), RootHeld = status.RootHeld, Sequence = status.Sequence, RestoredAt = status.RestoredAt,
            Revoked = status.Revoked, AdoptedAt = status.AdoptedAt,
        };
    }

    // the records the console kept before the signer: taken once, and only while the signer has issued nothing and numbered no policy
    private async Task<SignerAnswer> AdoptAsync(SignerAdoption? adoption, CancellationToken ct)
    {
        if (adoption is null) throw new SignerRefusedException("the adoption carries nothing");
        var now = _clock.GetUtcNow();
        var at = await Records.ChangeAsync(book =>
        {
            if (book.AdoptedAt is not null || book.Certificates.Count > 0 || book.Policy is not null)
                throw new SignerRefusedException("the signer already keeps records of its own, so it takes over none from the console");
            book.Certificates.AddRange((adoption.Certificates ?? []).Where(c => SuiteName.Parse(c.Name) is not null));
            if (adoption.Sequence is { } sequence) book.Policy = new SignerPolicyRow(sequence, adoption.Digest ?? "", adoption.PolicyText, adoption.RestoredAt);
            book.AdoptedAt = now;
            return now;
        }, ct);
        return SignerAnswer.Ok() with { AdoptedAt = at };
    }

    // the keys and records a signer in the console's process kept: taken once, while this signer has issued no certificate and signed no policy, so a
    // console can never replace the keys of a signer in use. The keys are written before the records: a hand-over that stops between them leaves a
    // signer that still takes the next one
    private async Task<SignerAnswer> HandOverAsync(SignerHandOver? handOver, CancellationToken ct)
    {
        if (handOver is null) throw new SignerRefusedException("the hand-over carries nothing");
        SignerBook? book;
        try { book = handOver.Records is { } text ? SignerRecords.Parse(text, "the console handed over") : null; }
        catch (InvalidDataException ex) { throw new SignerRefusedException(ex.Message, ex); }
        SuiteAuthority given;
        try { given = SuiteAuthority.Load(handOver.Authority); }
        catch (InvalidDataException ex) { throw new SignerRefusedException("the keys the console handed over do not read: " + ex.Message, ex); }
        var taken = false;
        try
        {
            if (handOver.Root is { } rootText)
            {
                SuiteRoot root;
                try { root = SuiteRoot.Load(rootText); }
                catch (InvalidDataException ex) { throw new SignerRefusedException("the root the console handed over does not read: " + ex.Message, ex); }
                using (root)
                    if (root.Fingerprint != given.Fingerprint)
                        throw new SignerRefusedException($"the root the console handed over is {Thumbprints.Format(root.Fingerprint)}, not the root of its keys, {Thumbprints.Format(given.Fingerprint)}");
            }
            await _gate.WaitAsync(ct);
            try
            {
                if (await Records.ReadAsync(InUse, ct))
                    throw new SignerRefusedException("this signer has issued certificates or signed a policy already, so it takes no keys from the console");
                if (handOver.Root is { } root) await WriteAsync(RootName, root, ct);
                else await _secrets.DeleteAsync(RootName, ct);
                await WriteAsync(AuthorityName, handOver.Authority, ct);
                // the keys this signer made at its start are left to the collector, not disposed: a request in flight may still read them
                _authority = given;
                taken = true;
            }
            finally { _gate.Release(); }
        }
        finally
        {
            if (!taken) given.Dispose();
        }
        if (book is not null)
            await Records.ChangeAsync(mine =>
            {
                if (InUse(mine)) throw new SignerRefusedException("this signer has issued certificates or signed a policy already, so it takes no records from the console");
                mine.Certificates.AddRange(book.Certificates);
                mine.Tokens.AddRange(book.Tokens.Where(t => !mine.Tokens.Exists(m => m.Verifier == t.Verifier)));
                mine.Policy = book.Policy;
                mine.AdoptedAt = book.AdoptedAt;
                return 0;
            }, ct);
        return SignerAnswer.Ok() with { Root = Convert.ToBase64String(Authority.Root.RawData) };
    }

    private static bool InUse(SignerBook book) => book.Certificates.Count > 0 || book.Policy is not null;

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
    /// Makes a new issuing key and policy key with the root in <paramref name="sealedText"/> (an <see cref="ExportRootAsync"/> file): a command on the
    /// signer's machine, when the keys may have been stolen. Throws <see cref="InvalidDataException"/> when the file or the passphrase is not right, or the
    /// root is another suite's.
    /// </summary>
    public async Task ReplaceKeysAsync(string sealedText, string passphrase, CancellationToken ct = default)
    {
        using var root = SuiteRoot.Load(sealedText, passphrase);
        await EnsureAsync(ct);
        if (root.Fingerprint != Authority.Fingerprint)
            throw new InvalidDataException($"The root in the file is {Thumbprints.Format(root.Fingerprint)}; this suite's is {Thumbprints.Format(Authority.Fingerprint)}.");
        var made = root.MakeAuthority(_clock.GetUtcNow());
        await WriteAsync(AuthorityName, made.Export(), ct);
        var old = _authority;
        _authority = made;
        old?.Dispose();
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
