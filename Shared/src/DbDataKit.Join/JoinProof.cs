using System.Text;

namespace DbDataKit.Web.Trust;

/// <summary>
/// What a joining server sends the console: who it is, where the console can call it back, and a <see cref="Proof"/> that it holds the token, never the token.
/// </summary>
/// <param name="JoinId">A random id of this attempt; the console's callback names it, so only the process that asked can confirm.</param>
/// <param name="TokenKey">The base64url public key made from the token (<see cref="JoinTokenText.VerifierFor"/>): how the console finds the token's record.</param>
/// <param name="Proof">The base64url signature of <see cref="JoinProof.Request"/> with the key made from the token.</param>
/// <param name="Product">The joining product in lower case.</param>
/// <param name="Group">The group the server already belongs to; null when it belongs to none and takes the token's.</param>
/// <param name="InstanceId">The server's instance id.</param>
/// <param name="Name">The name to list the server under; the instance id when null.</param>
/// <param name="Address">The https address the console calls the server at.</param>
/// <param name="CertificateFingerprint">The SHA-256 of the certificate the server presents at <see cref="Address"/> (64 lower-case hex digits), which the console pins.</param>
/// <param name="PublicKey">The server's own Ed25519 public key; it signs the callback's answer.</param>
/// <param name="Generation">The server's compatibility generation (the console's <c>SuiteCompatibility</c>).</param>
/// <param name="ProgramVersion">The server's program version.</param>
/// <param name="Listeners">The listen settings the server is configured with, by their name in its settings file (<c>listen</c>, <c>public.listen</c>, <c>management.listen</c> of a
/// Gateway); the console hands the first instance's to every further instance of its group. Null from a server that has none to report.</param>
/// <param name="GroupKey">The key the server's group already protects its values with, when the server holds one and the console may hold none yet (a group that
/// made its own key before it joined a console); the console keeps it as the group's key only when it has none for the group, and refuses the join when it holds
/// another one. Null otherwise.</param>
/// <param name="GroupCheck">The group's check value from the state the server shares with its group (<c>GroupKey.CheckValue</c>), when the group has a key: the console
/// refuses the join when its copy of the group's key does not open it, before the token is spent. Null when the group has no key yet.</param>
/// <param name="CertificateRequest">A PKCS#10 request (base64 DER) for the key the server made for its suite certificate, which the console issues once
/// the token is spent.</param>
public sealed record JoinRequest(
    string? JoinId, string? TokenKey, string? Proof, string? Product, string? Group, string? InstanceId, string? Name, string? Address,
    string? CertificateFingerprint, string? PublicKey, int? Generation = null, string? ProgramVersion = null,
    Dictionary<string, string[]>? Listeners = null, string? GroupKey = null, string? GroupCheck = null, string? CertificateRequest = null);

/// <summary>
/// The texts the two signatures of a join cover. The request's covers the suite's root as the joining server pinned it, so a proof made for one
/// suite is refused by another; the callback's covers the address and the certificate the console reached, so only the process that sent the join
/// can confirm it.
/// </summary>
public static class JoinProof
{
    public const string Version = "dbdata-join-v1";

    public static byte[] Request(string consoleFingerprint, JoinRequest request) => Text(
        Version + "-request", consoleFingerprint, request.JoinId, request.Product, request.Group ?? "", request.InstanceId, request.Name ?? "",
        request.Address, request.CertificateFingerprint, request.PublicKey, request.CertificateRequest ?? "");

    public static byte[] Callback(string joinId, string consoleId, string consoleFingerprint, string address, string certificateFingerprint) =>
        Text(Version + "-callback", joinId, consoleId, consoleFingerprint, address, certificateFingerprint);

    private static byte[] Text(params string?[] parts) => Encoding.UTF8.GetBytes(string.Join('\n', parts.Select(p => p ?? "")));
}
