using System.Net.Http.Headers;
using DbDataKit.Trust;

namespace DbDataKit.Web.Trust;

/// <summary>A person's command line could not reach the server it names, or did not trust it; the message says which and what to check.</summary>
public sealed class PersonCallException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// How a person's own command line calls a server of the suite: with the person's access token from the identity home (<see cref="TokenVariable"/>),
/// over TLS that takes only a server of the expected kind whose certificate chains to the suite's root, whose fingerprint the person gives
/// (<see cref="RootVariable"/>, the same <c>sha256:</c> value the console's Add a server screen shows). The server reads the token as the identity
/// home does and acts with the roles the person holds on it. Nothing is kept on the person's machine.
/// <code>
/// export DBDATAKIT_ACCESS_TOKEN=ddk_...      # made on the identity home's Access tokens screen
/// dbdatakit-gateway apps publish ./app --to https://gateway.example.com:7822 --suite-root sha256:3f1c...
/// </code>
/// Design: docs/suite-trust.md#a-persons-command-line
/// </summary>
public static class PersonCalls
{
    /// <summary>The variable that holds the person's access token.</summary>
    public const string TokenVariable = "DBDATAKIT_ACCESS_TOKEN";

    /// <summary>The variable that holds the suite root's fingerprint when <c>--suite-root</c> is not given.</summary>
    public const string RootVariable = "DBDATAKIT_SUITE_ROOT";

    /// <summary>The person's token from <see cref="TokenVariable"/>; throws <see cref="PersonCallException"/> naming the variable when it is not set.</summary>
    public static string Token(Func<string, string?>? environment = null) =>
        (environment ?? Environment.GetEnvironmentVariable)(TokenVariable) is { Length: > 0 } token ? token.Trim()
            : throw new PersonCallException($"Set {TokenVariable} to your access token (made on the identity home's Access tokens screen): this command calls the server as you.");

    /// <summary>The root's fingerprint from <paramref name="given"/> or <see cref="RootVariable"/>; throws <see cref="PersonCallException"/> when neither names one.</summary>
    public static string Root(string? given, Func<string, string?>? environment = null) =>
        (given is { Length: > 0 } ? given : (environment ?? Environment.GetEnvironmentVariable)(RootVariable)) is { Length: > 0 } root && root.StartsWith("sha256:", StringComparison.Ordinal) ? root.Trim()
            : throw new PersonCallException($"Name the suite's root with --suite-root sha256:<hex> or {RootVariable} (the console's Add a server screen shows it): the server's certificate is checked against it.");

    /// <summary>
    /// A client for the server at <paramref name="server"/>: the suite's root is read from it and taken only when its fingerprint is <paramref name="rootFingerprint"/>,
    /// then every call takes only a <paramref name="kind"/> whose certificate chains to that root, and carries <paramref name="token"/>.
    /// </summary>
    public static async Task<HttpClient> ClientAsync(Uri server, string rootFingerprint, string kind, string token, TimeSpan timeout, CancellationToken ct)
    {
        // the root stays with the handler for its life
        System.Security.Cryptography.X509Certificates.X509Certificate2 root;
        using (var reader = SuiteRootPin.Reader())
        {
            try { root = (await SuiteRootPin.FetchAsync(server, rootFingerprint, reader, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false)); }
            catch (SuiteRootException ex) { throw new PersonCallException($"{server.GetLeftPart(UriPartial.Authority)} {ex.Message}; check --suite-root.", ex); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                throw new PersonCallException($"{server.GetLeftPart(UriPartial.Authority)} could not be reached ({ex.Message}).", ex);
            }
        }
        var http = new HttpClient(new ManagementVersionHandler(SuiteRootPin.Socket(root, kind))) { BaseAddress = new Uri(server.GetLeftPart(UriPartial.Authority) + "/"), Timeout = timeout };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }
}
