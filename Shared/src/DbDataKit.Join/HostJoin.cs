using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace DbDataKit.Web.Trust;

/// <summary>A service a host runs, as its join names it: the service (<c>runner</c>) and, for a Runner, its group.</summary>
public sealed record HostJoinService(string? Service, string? Group);

/// <summary>
/// What a host sends the console to join a machine (<see cref="HostJoinPaths.Join"/>): the machine's name, the host's own Ed25519 key, the services its
/// settings name, and a <see cref="Proof"/> that it holds the machine's token, never the token.
/// </summary>
/// <param name="TokenKey">The base64url public key made from the token (<see cref="JoinTokenText.VerifierFor"/>): how the console finds the token.</param>
/// <param name="Proof">The base64url signature of <see cref="HostJoinProof.Join"/> with the key made from the token.</param>
/// <param name="Machine">The name the console calls the machine's services at, such as <c>srv-2.example.com</c>.</param>
/// <param name="PublicKey">The host's own base64url Ed25519 key, by which the console knows a machine that joins again.</param>
/// <param name="Services">The services the host's settings name now; each must be one the token lets the machine join.</param>
/// <param name="CertificateRequest">A PKCS#10 request (base64 DER) for the key the host made for its suite certificate.</param>
public sealed record HostJoinRequest(string? TokenKey, string? Proof, string? Machine, string? PublicKey, HostJoinService[]? Services, string? CertificateRequest = null);

/// <summary>A service a machine may join, as the token named it: the service, its group (null for none) and the console's role ceiling there.</summary>
public sealed record HostGrant(string Service, string? Group, string[] Roles);

/// <summary>The console's answer to a machine it joined: who it is, the services the machine may join, and the host's suite certificate.</summary>
public sealed record HostJoinAnswer(string ConsoleId, string ConsoleName, string Machine, HostGrant[] Grants, DbDataKit.Trust.SuiteIssued? Suite = null);

/// <summary>
/// A host's request for a service's join token (<see cref="HostJoinPaths.Token"/>), made with the host's suite certificate, which says which machine
/// asks: the service, a Runner's group, and the instance id the service has when it has one, so the console can say it lists it already.
/// </summary>
/// <param name="Service">The service the token is for (<c>runner</c>).</param>
/// <param name="Group">A Runner's group, from the host's settings; null for another service.</param>
/// <param name="InstanceId">The service's instance id, when it has one yet.</param>
/// <param name="Address">The address the console calls the service at (<c>https://runner-1.example.com:7840</c>): the console lists an instance only at
/// the address it joined from, so an instance of a group on another machine, or one whose machine moved, gets a token and joins from there.</param>
public sealed record HostTokenRequest(string? Service, string? Group, string? InstanceId, string? Address = null);

/// <summary>The console's answer: <see cref="Listed"/> when it lists the service's instance at the address asked about already, otherwise a single-use token for it.</summary>
public sealed record HostTokenAnswer(bool Listed, string? Token, DateTimeOffset? Expires);

/// <summary>
/// A machine's name as a machine's join token names it and the host's certificate carries it: a DNS name or an IP address, letters, digits, dots and
/// hyphens, starting and ending with a letter or a digit, at most <see cref="DbDataKit.Secrets.DnsName.MaxLength"/> characters. Two names are the
/// same machine when they differ only in letter case, as DNS names do.
/// Design: docs/suite-trust.md#a-machines-name
/// </summary>
public static partial class MachineName
{
    /// <summary>Whether <paramref name="name"/> is a machine's name.</summary>
    public static bool Is(string? name) => name is not null && name.Length <= DbDataKit.Secrets.DnsName.MaxLength && Pattern().IsMatch(name);

    /// <summary>Whether two names are of the same machine.</summary>
    public static bool Same(string? a, string? b) => a is not null && b is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?$")]
    private static partial System.Text.RegularExpressions.Regex Pattern();
}

/// <summary>The routes of a machine's join on the console: the join takes the token's proof, the token request the host's suite certificate; neither takes a sign-in.</summary>
public static class HostJoinPaths
{
    /// <summary>The product a machine's token is made for, which the host service spends.</summary>
    public const string Product = "host";

    public const string Join = "/api/v1/join/host";
    public const string Token = "/api/v1/join/host/token";
}

/// <summary>
/// The text the join's proof covers. It covers the suite's root as the host pinned it, so a proof made for one suite is refused by another.
/// </summary>
public static class HostJoinProof
{
    public const string Version = "dbdata-host-join-v1";

    public static byte[] Join(string consoleFingerprint, HostJoinRequest request) => Text(
        Version + "-join", consoleFingerprint, request.Machine, request.PublicKey,
        string.Join(',', (request.Services ?? []).Select(s => $"{s.Service}:{s.Group}")), request.CertificateRequest ?? "");

    private static byte[] Text(params string?[] parts) => Encoding.UTF8.GetBytes(string.Join('\n', parts.Select(p => p ?? "")));
}

/// <summary>A machine's join or a service token the console did not give. <see cref="Refused"/>: the console answered no, in <see cref="Answer"/>; otherwise it was not reached.</summary>
public sealed class HostJoinException(string message, bool refused, string? answer = null, Exception? inner = null) : Exception(message, inner)
{
    public bool Refused { get; } = refused;

    /// <summary>What the console said when it refused; null when it did not answer.</summary>
    public string? Answer { get; } = answer;
}

/// <summary>
/// The host's half of a machine's join: <see cref="JoinAsync"/> spends the machine's token, and <see cref="TokenAsync"/> asks for a service's join token
/// later, with the suite certificate the join gave the host. Both go to the console's listener for peers: the join takes a certificate that chains to
/// the suite's root the command named (<see cref="DbDataKit.Trust.SuiteRootPin"/>), the token request only the console's suite certificate.
/// Design: docs/host-service.md#joining-a-console-on-another-machine
/// </summary>
public static class HostJoinClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Refusal(string? Error);

    /// <summary>Joins the machine with <paramref name="token"/>; the answer names the services it may join.</summary>
    /// <exception cref="HostJoinException">The console refused, could not be reached, or presented another certificate.</exception>
    public static async Task<HostJoinAnswer> JoinAsync(Uri console, string thumbprint, string token, string machine, ConsoleSigningKey key,
        IReadOnlyList<HostJoinService> services, CancellationToken ct, TimeSpan? timeout = null, byte[]? certificateRequest = null)
    {
        var tokenKey = JoinTokenText.KeyFor(token) ?? throw new HostJoinException("That is not a join token (26 letters and digits, as the console printed it).", refused: false);
        var unsigned = new HostJoinRequest(Base64Url.Encode(tokenKey.PublicKey), null, machine, Base64Url.Encode(key.PublicKey), [.. services],
            certificateRequest is null ? null : Convert.ToBase64String(certificateRequest));
        var request = unsigned with { Proof = Base64Url.Encode(tokenKey.Sign(HostJoinProof.Join(thumbprint, unsigned))) };
        var answer = await PostAsync<HostJoinAnswer>(console, thumbprint, HostJoinPaths.Join, request, ct, timeout);
        return answer is { ConsoleId: not null, Grants: not null } ? answer : throw new HostJoinException($"{Text(console)} answered the join with something that is not a join's answer.", refused: false);
    }

    /// <summary>
    /// Asks for a join token for <paramref name="service"/>, or learns that the console lists its instance <paramref name="instanceId"/> already. The call
    /// presents the host's suite certificate from <paramref name="folder"/> and takes only the console's.
    /// </summary>
    /// <exception cref="HostJoinException">The console refused, could not be reached, or presented another certificate.</exception>
    public static async Task<HostTokenAnswer> TokenAsync(Uri console, DbDataKit.Trust.SuiteTrustFolder folder, string service, string? group, string? instanceId,
        CancellationToken ct, TimeSpan? timeout = null, string? address = null)
    {
        HttpMessageHandler handler;
        try { handler = await new DbDataKit.Trust.SuiteClient(folder).HandlerAsync(DbDataKit.Trust.SuiteExpectation.Exactly(DbDataKit.Trust.SuiteKinds.Console, null), ct: ct); }
        catch (InvalidOperationException ex)
        {
            throw new HostJoinException($"This machine holds no suite certificate ({ex.Message}); join it to the console again with dbdatakit join.", refused: false, inner: ex);
        }
        using var http = new HttpClient(handler) { Timeout = timeout ?? TimeSpan.FromSeconds(60) };
        var answer = await SendAsync<HostTokenAnswer>(http, console, HostJoinPaths.Token, new HostTokenRequest(service, group, instanceId, address), ct);
        return answer is not null && (answer.Listed || JoinTokenText.Normalize(answer.Token) is not null)
            ? answer
            : throw new HostJoinException($"{Text(console)} answered the request for the {service}'s join token with something that is not a token.", refused: false);
    }

    private static async Task<T?> PostAsync<T>(Uri console, string thumbprint, string path, object request, CancellationToken ct, TimeSpan? timeout)
    {
        var seen = "";
        System.Security.Cryptography.X509Certificates.X509Certificate2 root;
        using (var reader = DbDataKit.Trust.SuiteRootPin.Reader())
        {
            try { root = await DbDataKit.Trust.SuiteRootPin.FetchAsync(console, thumbprint, reader, timeout ?? TimeSpan.FromSeconds(60), ct); }
            catch (DbDataKit.Trust.SuiteRootException ex)
            {
                throw new HostJoinException($"{Text(console)} {ex.Message} ({Thumbprints.Format(thumbprint)}), so nothing was sent. " +
                    "Check that the address is the console's listener for peers (port 7802 by default); something else may be answering in the console's place.", refused: false, inner: ex);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                throw new HostJoinException($"{Text(console)} could not be reached ({ex.GetType().Name}). Check that the console's address answers from this machine.", refused: false, inner: ex);
            }
        }
        using var pinned = root;
        using var http = new HttpClient(DbDataKit.Trust.SuiteRootPin.Socket(root, f => seen = f)) { Timeout = timeout ?? TimeSpan.FromSeconds(60) };
        return await SendAsync<T>(http, console, path, request, ct, ex => seen.Length > 0
            ? new HostJoinException($"{Text(console)} presented the certificate {Thumbprints.Format(seen)}, which does not chain to the suite's root {Thumbprints.Format(thumbprint)} the command named, so nothing was sent. " +
                "Check that the address is the console's listener for peers (port 7802 by default); something else may be answering in the console's place.", refused: false, inner: ex)
            : null);
    }

    // posts the request and reads the answer; a refusal is a HostJoinException with the console's words
    private static async Task<T?> SendAsync<T>(HttpClient http, Uri console, string path, object request, CancellationToken ct, Func<Exception, HostJoinException?>? unreached = null)
    {
        HttpResponseMessage response;
        try { response = await http.PostAsJsonAsync(new Uri(console, path), request, Json, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw unreached?.Invoke(ex)
                ?? new HostJoinException($"{Text(console)} could not be reached ({ex.GetType().Name}), or did not present the console's suite certificate. Check that the console's address answers from this machine.", refused: false, inner: ex);
        }
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                Refusal? refusal = null;
                try { refusal = await response.Content.ReadFromJsonAsync<Refusal>(Json, ct); }
                catch (Exception ex) when (ex is JsonException or NotSupportedException) { /* the status says enough */ }
                var said = refusal?.Error ?? $"The console refused ({(int)response.StatusCode}).";
                throw new HostJoinException($"{Text(console)} refused: {said}", refused: true, said);
            }
            try { return await response.Content.ReadFromJsonAsync<T>(Json, ct); }
            catch (JsonException) { return default; }
        }
    }

    private static string Text(Uri console) => console.GetLeftPart(UriPartial.Authority);
}
