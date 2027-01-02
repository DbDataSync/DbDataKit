using System.Security.Cryptography.X509Certificates;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.Signer;

/// <summary>The signer could not be reached, or did not answer in its protocol; the message says why.</summary>
public sealed class SignerUnreachableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Carries one request line to the signer and its answer line back.</summary>
public interface ISignerChannel
{
    /// <summary>Where the signer is, for messages (<c>the signer in this process</c>, <c>the signer through the host</c>).</summary>
    string Where { get; }

    /// <summary>The signer's answer line to <paramref name="line"/>; throws <see cref="SignerUnreachableException"/> when the signer cannot be reached.</summary>
    Task<string> CallAsync(string line, CancellationToken ct);
}

/// <summary>
/// A signer in the console's own process: the console holds the signer's keys, in a secret store of its own, and the channel only carries the
/// protocol's lines, so the console decides nothing the signer's rules do not allow.
/// </summary>
public sealed class LocalSignerChannel(SuiteSigner signer) : ISignerChannel
{
    public SuiteSigner Signer => signer;

    public string Where => "the signer in the console's process";

    public Task<string> CallAsync(string line, CancellationToken ct) => signer.HandleAsync(line, ct);
}

/// <summary>The suite's root, issuing key and policy key, as the signer gave them, and their key list as the root signed it (null when they have none).</summary>
public sealed record SignerAuthority(X509Certificate2 Root, X509Certificate2 Issuing, X509Certificate2 PolicyKey, bool RootHeld, string? KeyList = null) : IDisposable
{
    public string Fingerprint => DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(Root);

    public void Dispose()
    {
        Root.Dispose();
        Issuing.Dispose();
        PolicyKey.Dispose();
    }
}

/// <summary>A policy the signer signed, and what the console is told about it.</summary>
/// <param name="Text">The signed policy (<c>published-policy/1</c>).</param>
/// <param name="Sequence">Its number.</param>
/// <param name="RestoredAt">When the signer found its records were restored; null when they were not.</param>
/// <param name="Widened">The reads of a secret or a source, the zones' vaults and the vault nodes it grants that the policy before did not.</param>
public sealed record SignedPolicy(string Text, long Sequence, DateTimeOffset? RestoredAt, IReadOnlyList<string> Widened)
{
    /// <summary>Why the signer did not take the number the peer said it holds; null when it took it, or the number was below its own.</summary>
    public string? HeldRefused { get; init; }

    /// <summary>Each part of the policy asked for (<see cref="PolicyParts"/>), signed with the same number, by its key.</summary>
    public IReadOnlyDictionary<string, string> Parts { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// The console's side of the signer's protocol: each method sends one request and reads the answer. A call the signer's rules refused throws
/// <see cref="SignerRefusedException"/> with the signer's reason; a signer that cannot be reached throws <see cref="SignerUnreachableException"/>.
/// Design: docs/suite-trust.md#the-signer
/// </summary>
public sealed class SignerClient(ISignerChannel channel)
{
    public ISignerChannel Channel => channel;

    private async Task<SignerAnswer> CallAsync(SignerRequest request, CancellationToken ct)
    {
        var line = await channel.CallAsync(SignerProtocol.Write(request with { Schema = SignerProtocol.Schema }), ct);
        SignerAnswer? answer;
        try { answer = SignerProtocol.Read<SignerAnswer>(line); }
        catch (System.Text.Json.JsonException ex) { throw new SignerUnreachableException($"{channel.Where} did not answer in its protocol: {ex.Message}", ex); }
        if (answer is null || answer.Schema != SignerProtocol.Schema) throw new SignerUnreachableException($"{channel.Where} answered {answer?.Schema ?? "with no schema"}, not {SignerProtocol.Schema}");
        if (answer.Error is { } error) throw new SignerUnreachableException($"{channel.Where} could not read the console's request: {error}");
        if (answer.Refused is { } refused) throw new SignerRefusedException(refused);
        return answer;
    }

    private static SignerRequest Call(string call) => new(SignerProtocol.Schema, call);

    /// <summary>The suite's root and the keys under it.</summary>
    public async Task<SignerAuthority> AuthorityAsync(CancellationToken ct)
    {
        var answer = await CallAsync(Call(SignerProtocol.Authority), ct);
        return new SignerAuthority(Certificate(answer.Root), Certificate(answer.Issuing), Certificate(answer.PolicyKey), answer.RootHeld == true, answer.KeyList);
    }

    public Task RecordTokenAsync(SuiteToken token, CancellationToken ct) =>
        CallAsync(Call(SignerProtocol.Token) with { Token = new SignerToken(token.Verifier, token.Product, token.Group, [.. token.Ceiling], token.ExpiresAt, token.Machine) }, ct);

    public Task CancelTokenAsync(string verifier, CancellationToken ct) => CallAsync(Call(SignerProtocol.Cancel) with { Verifier = verifier }, ct);

    /// <summary>A server's certificate for its join; <paramref name="expected"/> is the name the console expects it to carry.</summary>
    public async Task<SuiteIssued> JoinAsync(JoinRequest join, SuiteName expected, CancellationToken ct) =>
        Issued(await CallAsync(Call(SignerProtocol.Join) with { ServerJoin = join, Name = expected.ToString() }, ct));

    /// <summary>A host's certificate for its machine's join, named for the host id the console gave the machine.</summary>
    public async Task<SuiteIssued> HostJoinAsync(HostJoinRequest join, SuiteName host, CancellationToken ct) =>
        Issued(await CallAsync(Call(SignerProtocol.HostJoin) with { MachineJoin = join, Name = host.ToString() }, ct));

    /// <summary>The console's own certificate, while the signer holds no current one.</summary>
    public async Task<SuiteIssued> ConsoleAsync(string consoleId, byte[] request, IReadOnlyList<string> addresses, CancellationToken ct) =>
        Issued(await CallAsync(Call(SignerProtocol.Console) with { Instance = consoleId, Request = Convert.ToBase64String(request), Addresses = [.. addresses] }, ct));

    public async Task<SuiteIssued> RenewAsync(X509Certificate2 caller, string? request, PeerProof? proof, CancellationToken ct) =>
        Issued(await CallAsync(Call(SignerProtocol.Renew) with { Certificate = Convert.ToBase64String(caller.RawData), Request = request, Proof = proof }, ct));

    /// <summary>
    /// Records that the host that presented <paramref name="host"/> set up a zone's cluster, as <paramref name="report"/> says it (a
    /// <see cref="DbDataKit.Trust.VaultSetUpReport"/>: the zone and the cluster's id), signed with its key.
    /// </summary>
    public async Task SealSetUpAsync(X509Certificate2 host, string report, PeerProof proof, bool consoleMachine, CancellationToken ct) =>
        await CallAsync(Call(SignerProtocol.SealSetUp) with
        {
            Certificate = Convert.ToBase64String(host.RawData), Request = report, Proof = proof, ConsoleMachine = consoleMachine ? true : null,
        }, ct);

    /// <summary>
    /// Whether the cluster of <paramref name="zone"/> was set up by the host of its first node, and that cluster's id, asked by the host that presented
    /// <paramref name="host"/>, whose node is of that zone, signed with its key.
    /// </summary>
    public async Task<DbDataKit.Trust.SealState> SealStateAsync(X509Certificate2 host, string zone, PeerProof proof, bool consoleMachine, CancellationToken ct)
    {
        var answer = await CallAsync(Call(SignerProtocol.SealState) with
        {
            Certificate = Convert.ToBase64String(host.RawData), Request = zone, Proof = proof, ConsoleMachine = consoleMachine ? true : null,
        }, ct);
        return new DbDataKit.Trust.SealState(answer.SetUp == true, answer.Cluster);
    }

    /// <summary>
    /// The zone's seal key for the host that presented <paramref name="host"/> and signed <paramref name="request"/> (a <see cref="DbDataKit.Trust.VaultSealRequest"/>)
    /// with its key: the answer holds the key sealed for the request, or says a host of the cluster gives it (<see cref="SignerAnswer.SealHeld"/>).
    /// </summary>
    public async Task<SignerAnswer> SealAsync(X509Certificate2 host, string request, PeerProof proof, bool consoleMachine, CancellationToken ct) =>
        await CallAsync(Call(SignerProtocol.Seal) with
        {
            Certificate = Convert.ToBase64String(host.RawData), Request = request, Proof = proof, ConsoleMachine = consoleMachine ? true : null,
        }, ct);

    /// <summary>
    /// A vault node's certificate <paramref name="node"/> (or the certificate of the zone's reconciler on the node's machine) for the host that presented
    /// <paramref name="host"/> and signed <paramref name="request"/> with its key; <paramref name="consoleMachine"/> when the console says the host is of its
    /// own machine.
    /// </summary>
    public async Task<SuiteIssued> VaultAsync(X509Certificate2 host, string? request, PeerProof? proof, SuiteName node, bool consoleMachine, CancellationToken ct) =>
        Issued(await CallAsync(Call(SignerProtocol.Vault) with
        {
            Certificate = Convert.ToBase64String(host.RawData), Request = request, Proof = proof, Name = node.ToString(), ConsoleMachine = consoleMachine ? true : null,
        }, ct));

    /// <summary>Revokes every current certificate of <paramref name="instance"/>; how many.</summary>
    public async Task<int> RevokeAsync(string instance, CancellationToken ct) => (await CallAsync(Call(SignerProtocol.Revoke) with { Instance = instance }, ct)).Revoked ?? 0;

    /// <summary>
    /// The policy of <paramref name="text"/> (null: the text the signer signed last) numbered and signed with the lists of the signer's records, and the
    /// <paramref name="proxies"/> the signer holds a current certificate for; with it, each of <paramref name="parts"/> (<see cref="PolicyParts.KeyOf(SuiteName)"/>).
    /// </summary>
    public async Task<SignedPolicy> PublishAsync(string? text, SignerHeld? held, CancellationToken ct, IReadOnlyList<JoinedProxy>? proxies = null, IReadOnlyCollection<string>? parts = null)
    {
        var answer = await CallAsync(Call(SignerProtocol.Publish) with { PolicyText = text, Held = held, Proxies = proxies is null ? null : [.. proxies], Parts = parts is null ? null : [.. parts] }, ct);
        return new SignedPolicy(answer.Policy ?? throw new SignerUnreachableException($"{channel.Where} answered a publish with no policy"), answer.Sequence ?? 0,
            answer.RestoredAt, answer.Widened ?? []) { Parts = answer.Parts ?? [], HeldRefused = answer.HeldRefused };
    }

    /// <summary>
    /// The console's management key <paramref name="publicKey"/> signed for an hour: asked with the console's certificate <paramref name="console"/> and
    /// <paramref name="proof"/>, signed with its key over the key's base64url text. The signed key, and when it stops being taken.
    /// </summary>
    public async Task<(string Key, DateTimeOffset NotAfter)> ManagementKeyAsync(X509Certificate2 console, string publicKey, PeerProof proof, CancellationToken ct)
    {
        var answer = await CallAsync(Call(SignerProtocol.ManagementKey) with { Certificate = Convert.ToBase64String(console.RawData), Request = publicKey, Proof = proof }, ct);
        return (answer.ManagementKey ?? throw new SignerUnreachableException($"{channel.Where} answered with no management key"),
            answer.NotAfter ?? throw new SignerUnreachableException($"{channel.Where} answered a management key with no end"));
    }

    /// <summary>A version's <paramref name="message"/> signed with the signer's publisher key: <c>ed25519:&lt;key id&gt;:&lt;base64url&gt;</c>.</summary>
    public async Task<string> SignVersionAsync(byte[] message, CancellationToken ct) =>
        (await CallAsync(Call(SignerProtocol.SignVersion) with { Request = Convert.ToBase64String(message) }, ct)).Signature
            ?? throw new SignerUnreachableException($"{channel.Where} answered a version's signing with no signature");

    /// <summary>The certificates the signer issued that have not ended, of <paramref name="instance"/> or of every instance, newest first.</summary>
    public async Task<IReadOnlyList<SignerCertificate>> CertificatesAsync(string? instance, CancellationToken ct) =>
        (await CallAsync(Call(SignerProtocol.Certificates) with { Instance = instance }, ct)).Certificates ?? [];

    /// <summary>The signer's numbers.</summary>
    public async Task<SignerAnswer> StatusAsync(CancellationToken ct) => await CallAsync(Call(SignerProtocol.Status), ct);

    private static SuiteIssued Issued(SignerAnswer answer) =>
        new(answer.Certificate ?? throw new SignerUnreachableException("the signer answered with no certificate"), answer.Issuing ?? "", answer.Root ?? "", null);

    private X509Certificate2 Certificate(string? base64)
    {
        try { return X509CertificateLoader.LoadCertificate(Convert.FromBase64String(base64 ?? throw new FormatException("no certificate"))); }
        catch (Exception ex) when (ex is FormatException or System.Security.Cryptography.CryptographicException)
        {
            throw new SignerUnreachableException($"{channel.Where} answered with a certificate that cannot be read: {ex.Message}", ex);
        }
    }
}
