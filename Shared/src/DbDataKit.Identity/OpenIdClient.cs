using DbDataKit.Web.Trust;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DbDataKit.State;

namespace DbDataKit.Identity;

/// <param name="Authority">The home's address (its issuer).</param>
/// <param name="ClientId">The id the home registered this application under.</param>
/// <param name="ClientSecret">The secret, for a confidential client; null for a public one.</param>
/// <param name="RedirectUri">Where the home sends the browser back: this application's callback, as registered.</param>
/// <param name="PostLogoutRedirectUri">Where the home sends the browser back after it ends the person's session, as registered; null: the home shows its own page.</param>
public sealed record OpenIdClientOptions(string Authority, string ClientId, string? ClientSecret, string RedirectUri, string? PostLogoutRedirectUri = null)
{
    /// <summary>
    /// Reads the secret each time the home is asked, in place of <see cref="ClientSecret"/>: for a secret kept in a vault, so the program starts
    /// while the vault cannot be read and a rotated secret is taken up. It throws <see cref="OpenIdClientException"/> when the secret cannot be read.
    /// </summary>
    public Func<string?>? ReadClientSecret { get; init; }

    internal string? Secret() => ReadClientSecret is { } read ? read() : ClientSecret;
}

/// <summary>What the home gave besides who the person is: the refresh token (the means to ask again, and to be told no) and the id token (what proves to the home, at sign-out, whose session to end). Both are secrets.</summary>
public sealed record HomeGrant(string? RefreshToken, string? IdToken);

/// <summary>A sign-in that has been started: what the browser's return is checked against (the PKCE verifier and the nonce), until when, and where the person was going.</summary>
public sealed record OpenIdAttempt(string Verifier, string Nonce, DateTimeOffset Expires, string? ReturnUrl, string? RedirectUri = null);

/// <summary>Where an <see cref="OpenIdClient"/> remembers the sign-ins it has started, by their <c>state</c>. Each is taken once.</summary>
public interface IOpenIdAttempts
{
    void Hold(string state, OpenIdAttempt attempt);

    /// <summary>The attempt, removed; null when there is none (never started here, or already taken).</summary>
    OpenIdAttempt? Take(string state);
}

/// <summary>Attempts in this process's memory.</summary>
public sealed class MemoryOpenIdAttempts(TimeProvider? clock = null) : IOpenIdAttempts
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, OpenIdAttempt> _attempts = new(StringComparer.Ordinal);

    public void Hold(string state, OpenIdAttempt attempt)
    {
        var now = _clock.GetUtcNow();
        foreach (var old in _attempts.Where(a => a.Value.Expires < now).Select(a => a.Key)) _attempts.TryRemove(old, out _);
        _attempts[state] = attempt;
    }

    public OpenIdAttempt? Take(string state) => _attempts.TryRemove(state, out var attempt) ? attempt : null;
}

/// <summary>
/// Attempts in the state (<see cref="IOneTimeValues"/>), so any instance that shares it completes a sign-in another started (plan 20 O02b). The verifier is kept as it is: it is worth nothing without the code, which only the
/// browser carries, and only until the attempt expires.
/// </summary>
/// <param name="values">The state's one-time values.</param>
/// <param name="purpose">Which client's attempts these are (one state may hold several clients').</param>
public sealed class StateOpenIdAttempts(IOneTimeValues values, string purpose) : IOpenIdAttempts
{
    public void Hold(string state, OpenIdAttempt attempt) => values.Hold(purpose, state, JsonSerializer.Serialize(attempt), attempt.Expires);

    public OpenIdAttempt? Take(string state) => values.Take(purpose, state) is { } json ? JsonSerializer.Deserialize<OpenIdAttempt>(json) : null;
}

/// <summary>A completed sign-in: the person, where they were going, and the grant.</summary>
public sealed record HomeSignIn(HomeIdentity Identity, string? ReturnUrl, HomeGrant Grant);

/// <summary>Who the home says a person is: the stable user id, the name, the groups, and the roles held on every server and app (<c>dbdata_roles</c>: <c>server:&lt;id&gt;</c>, <c>server:&lt;id&gt;/&lt;project&gt;</c>, <c>app:&lt;id&gt;</c>).</summary>
public sealed record HomeIdentity(string UserId, string? Name, string? Email, IReadOnlyList<string> Groups, IReadOnlyDictionary<string, IReadOnlyList<string>> Roles, bool EmailVerified = false)
{
    /// <summary>The directory attributes the home holds for the person (the id token's claim <c>attrs</c>): name to values. Empty when the token has none.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Attributes { get; init; } = DirectoryAttributes.None;

    /// <summary>
    /// True for an id token in Entra's group overage: it carries no <c>groups</c> claim and says they are to be read from Microsoft Graph (<c>_claim_names</c>, or <c>hasgroups</c>). <see cref="Groups"/> is then empty.
    /// </summary>
    public bool GroupsOmitted { get; init; }

    /// <summary>
    /// The person the home's claims describe (an id token's, or the answer about an access token, <see cref="AccessTokenVerification"/>): <c>sub</c>, <c>name</c>, <c>email</c>, <c>email_verified</c>, <c>groups</c>,
    /// <c>dbdata_roles</c> and <c>attrs</c>. Null when <c>attrs</c> is not what the home sends; a claim that is missing reads as none.
    /// </summary>
    public static HomeIdentity? FromClaims(JsonElement claims)
    {
        var roles = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (claims.TryGetProperty("dbdata_roles", out var held))
            foreach (var p in held.EnumerateObject()) roles[p.Name] = [.. p.Value.EnumerateArray().Select(e => e.GetString()!)];
        if (!DirectoryAttributes.TryRead(claims, out var attributes)) return null;
        return new HomeIdentity(
            claims.GetProperty("sub").GetString()!,
            claims.TryGetProperty("name", out var name) ? name.GetString() : null,
            claims.TryGetProperty("email", out var email) ? email.GetString() : null,
            claims.TryGetProperty("groups", out var groups) ? [.. groups.EnumerateArray().Select(e => e.GetString()!)] : [],
            roles,
            // only a JSON true counts (not the string "true", not a missing claim): an address the home does not vouch for links nothing
            claims.TryGetProperty("email_verified", out var verified) && verified.ValueKind == JsonValueKind.True)
        {
            Attributes = attributes,
            GroupsOmitted = !claims.TryGetProperty("groups", out _)
                && (claims.TryGetProperty("_claim_names", out var names) && names.ValueKind == JsonValueKind.Object && names.TryGetProperty("groups", out _)
                    || claims.TryGetProperty("hasgroups", out var has) && has.ValueKind == JsonValueKind.True),
        };
    }
}

/// <summary>A sign-in that cannot be completed; the message is ours and never holds a token or a code.</summary>
public sealed class OpenIdClientException(string message, bool homeRefused = false, string? error = null, Exception? inner = null, bool secretUnread = false) : Exception(message, inner)
{
    /// <summary>True when this program could not read its own client secret, so the home was not asked and refused nothing.</summary>
    public bool SecretUnread { get; } = secretUnread;

    /// <summary>The error the home answered with (RFC 6749 section 5.2: <c>invalid_grant</c>, <c>access_denied</c>, <c>unauthorized_client</c>, <c>invalid_target</c> ...), or null when it gave none or was not reached.</summary>
    public string? Error { get; } = error;

    /// <summary>True when the home answered and said no (the refresh token is revoked, expired or used, or the person is disabled): the sign-in is over. False when the home could not be asked.</summary>
    public bool HomeRefused { get; } = homeRefused;
}

/// <summary>
/// The relying party of the identity home (plan 13a U14): what a second console, an app host or an agent uses to sign people in through the home instead of keeping users of its own. It sends the browser to the home with a
/// PKCE challenge and a nonce, and when the browser comes back it trades the code for tokens, checks the id token (ES256, or RS256 for another provider, against the home's published keys, issuer, audience, expiry, nonce) and reads who the person is.
/// </summary>
/// <param name="options">The home, and this application as registered there.</param>
/// <param name="http">The client the home is reached with.</param>
/// <param name="clock">The time; null: the system's.</param>
/// <param name="attempts">Where a sign-in that has been started is remembered until the browser comes back; null: this process's memory, which is enough for a host that runs once. A host that runs as several instances
/// behind one address gives <see cref="StateOpenIdAttempts"/>, so the instance the browser comes back to need not be the one it left from.</param>
public sealed class OpenIdClient(OpenIdClientOptions options, HttpClient http, TimeProvider? clock = null, IOpenIdAttempts? attempts = null)
{
    private static readonly TimeSpan AttemptLifetime = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly IOpenIdAttempts _attempts = attempts ?? new MemoryOpenIdAttempts(clock);
    private readonly string _authority = options.Authority.TrimEnd('/');

    /// <summary>Where to send the browser, and the state to remember until it comes back (<paramref name="returnUrl"/> is handed back by <see cref="CompleteAsync"/>).</summary>
    /// <param name="returnUrl">Where the person was going.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="redirectUri">The callback to return to when it is not the registered one (an app host reached at a name bound to an instance, plan 26 AP08): it must be registered at the home for this client. It is remembered with the attempt and used again to trade the code.</param>
    public async Task<Uri> BeginAsync(string? returnUrl, CancellationToken ct, string? redirectUri = null)
    {
        redirectUri ??= options.RedirectUri;
        var discovery = await DiscoveryAsync(ct);
        var now = _clock.GetUtcNow();
        var verifier = Random(48);
        var state = Random(24);
        var nonce = Random(24);
        _attempts.Hold(state, new OpenIdAttempt(verifier, nonce, now + AttemptLifetime, returnUrl, redirectUri == options.RedirectUri ? null : redirectUri));
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var query = string.Join('&', new (string, string)[]
        {
            ("response_type", "code"), ("client_id", options.ClientId), ("redirect_uri", redirectUri), ("scope", "openid profile email offline_access"),
            ("state", state), ("nonce", nonce), ("code_challenge", challenge), ("code_challenge_method", "S256"),
        }.Select(p => $"{p.Item1}={Uri.EscapeDataString(p.Item2)}"));
        return new Uri(discovery.AuthorizationEndpoint + (discovery.AuthorizationEndpoint.Contains('?') ? "&" : "?") + query);
    }

    /// <summary>Completes a sign-in from the home's redirect (<paramref name="state"/> and <paramref name="code"/>, or <paramref name="error"/>). A state works once.</summary>
    public async Task<HomeSignIn> CompleteAsync(string? state, string? code, string? error, CancellationToken ct)
    {
        if (state is null || _attempts.Take(state) is not { } attempt || attempt.Expires < _clock.GetUtcNow()) throw new OpenIdClientException("This sign-in was not started here, or it has taken too long. Start again.");
        if (!string.IsNullOrEmpty(error)) throw new OpenIdClientException($"The identity home refused the sign-in ({error}).");
        if (string.IsNullOrEmpty(code)) throw new OpenIdClientException("The identity home sent no code.");

        var discovery = await DiscoveryAsync(ct);
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = attempt.RedirectUri ?? options.RedirectUri, ["client_id"] = options.ClientId, ["code_verifier"] = attempt.Verifier,
        };
        if (options.Secret() is { } secret) form["client_secret"] = secret;
        using var response = await http.PostAsync(discovery.TokenEndpoint, new FormUrlEncodedContent(form), ct);
        if (!response.IsSuccessStatusCode) throw new OpenIdClientException($"The identity home did not accept the code ({(int)response.StatusCode}).");
        var token = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        var idToken = token.TryGetProperty("id_token", out var t) ? t.GetString() : null;
        var identity = await ValidateAsync(idToken, attempt.Nonce, discovery, ct);
        return new HomeSignIn(identity, attempt.ReturnUrl, new HomeGrant(token.TryGetProperty("refresh_token", out var r) ? r.GetString() : null, idToken));
    }

    /// <summary>
    /// Asks the home who the person is now, with the refresh token from the sign-in (or the last refresh: each is used once and answered with the next). The roles are the home's current word. When the home says no,
    /// <see cref="OpenIdClientException.HomeRefused"/> is true; when it cannot be reached or answers with an error of its own, it is false and the caller decides how long to go on trusting the last answer.
    /// </summary>
    public async Task<(HomeIdentity Identity, HomeGrant Grant)> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        try
        {
            var discovery = await DiscoveryAsync(ct);
            var form = new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken, ["client_id"] = options.ClientId };
            if (options.Secret() is { } secret) form["client_secret"] = secret;
            using var response = await http.PostAsync(discovery.TokenEndpoint, new FormUrlEncodedContent(form), ct);
            if (!response.IsSuccessStatusCode)
            {
                string? error = null;
                try { error = (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("error").GetString(); } catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
                throw new OpenIdClientException($"The identity home did not refresh the sign-in ({(int)response.StatusCode}).", homeRefused: error == "invalid_grant");
            }
            var token = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            var idToken = token.TryGetProperty("id_token", out var t) ? t.GetString() : null;
            var identity = await ValidateAsync(idToken, null, discovery, ct);
            return (identity, new HomeGrant(token.TryGetProperty("refresh_token", out var r) ? r.GetString() : null, idToken));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new OpenIdClientException("The identity home could not be reached.", inner: ex);
        }
    }

    /// <summary>
    /// The access token of one app instance for the person the refresh token belongs to (RFC 8693 token exchange at the home; plan 26 AP19). The refresh token is not used up: <see cref="RefreshAsync"/> keeps rotating it. The home refuses when
    /// the sign-in is over (<see cref="OpenIdClientException.HomeRefused"/>), when the person holds no role on the instance (<c>access_denied</c>), when the instance has no client or no approved version, or when it does not let this client exchange
    /// (<c>unauthorized_client</c>, <c>unsupported_grant_type</c>); <see cref="OpenIdClientException.Error"/> says which.
    /// </summary>
    /// <param name="refreshToken">The refresh token of the person's sign-in.</param>
    /// <param name="instance">The instance's name: the audience of the token is <c>app:&lt;instance&gt;</c>.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<(string AccessToken, int ExpiresInSeconds)> ExchangeForAppAsync(string refreshToken, string instance, CancellationToken ct)
    {
        try
        {
            var discovery = await DiscoveryAsync(ct);
            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:token-exchange", ["subject_token"] = refreshToken, ["subject_token_type"] = "urn:ietf:params:oauth:token-type:refresh_token",
                ["audience"] = "app:" + instance, ["client_id"] = options.ClientId,
            };
            if (options.Secret() is { } secret) form["client_secret"] = secret;
            using var response = await http.PostAsync(discovery.TokenEndpoint, new FormUrlEncodedContent(form), ct);
            if (!response.IsSuccessStatusCode)
            {
                string? error = null;
                try { error = (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("error").GetString(); } catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
                throw new OpenIdClientException($"The identity home did not give a token for the app ({(int)response.StatusCode}{(error is null ? "" : ", " + error)}).", homeRefused: error == "invalid_grant", error: error);
            }
            var token = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            if (!token.TryGetProperty("access_token", out var access) || access.GetString() is not { Length: > 0 } text) throw new OpenIdClientException("The identity home sent no access token.");
            return (text, token.TryGetProperty("expires_in", out var expires) && expires.TryGetInt32(out var seconds) ? seconds : 600);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new OpenIdClientException("The identity home could not be reached.", inner: ex);
        }
    }

    /// <summary>Where to send the browser to end the person's session at the home (OpenID Connect RP-Initiated Logout), or null when the home publishes no end-session endpoint.</summary>
    public async Task<Uri?> EndSessionUriAsync(string? idTokenHint, string? state, CancellationToken ct)
    {
        var discovery = await DiscoveryAsync(ct);
        if (discovery.EndSessionEndpoint is not { } endpoint) return null;
        var query = new List<(string, string)>();
        if (idTokenHint is not null) query.Add(("id_token_hint", idTokenHint));
        query.Add(("client_id", options.ClientId));
        if (options.PostLogoutRedirectUri is { } back) query.Add(("post_logout_redirect_uri", back));
        if (state is not null) query.Add(("state", state));
        return new Uri(endpoint + (endpoint.Contains('?') ? "&" : "?") + string.Join('&', query.Select(p => $"{p.Item1}={Uri.EscapeDataString(p.Item2)}")));
    }

    private async Task<HomeIdentity> ValidateAsync(string? jwt, string? nonce, Discovery discovery, CancellationToken ct)
    {
        var parts = (jwt ?? "").Split('.');
        if (parts.Length != 3) throw new OpenIdClientException("The identity home sent no id token.");
        try
        {
            var header = JsonSerializer.Deserialize<JsonElement>(Base64Url.DecodeFromChars(parts[0]));
            var alg = header.GetProperty("alg").GetString();
            if (alg is not ("ES256" or "RS256")) throw new OpenIdClientException("The id token is not signed with ES256 or RS256.");
            var kid = header.GetProperty("kid").GetString();
            var jwks = await http.GetFromJsonAsync<JsonElement>(discovery.JwksUri, ct);
            var jwk = jwks.GetProperty("keys").EnumerateArray().FirstOrDefault(k => k.GetProperty("kid").GetString() == kid);
            if (jwk.ValueKind != JsonValueKind.Object) throw new OpenIdClientException("The id token is signed with a key the identity home does not publish.");
            var signed = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
            var signature = Base64Url.DecodeFromChars(parts[2]);
            // the home signs with ES256; an Entra tenant (or any other OpenID Connect provider a home signs people in through, plan 13a U18) with RS256. The key must be of the algorithm the header names and the key's own type says.
            bool valid;
            if (alg == "ES256" && jwk.GetProperty("kty").GetString() == "EC")
            {
                using var key = ECDsa.Create(new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP256,
                    Q = new ECPoint { X = Base64Url.DecodeFromChars(jwk.GetProperty("x").GetString()!), Y = Base64Url.DecodeFromChars(jwk.GetProperty("y").GetString()!) },
                });
                valid = key.VerifyData(signed, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            }
            else if (alg == "RS256" && jwk.GetProperty("kty").GetString() == "RSA")
            {
                using var key = RSA.Create(new RSAParameters { Modulus = Base64Url.DecodeFromChars(jwk.GetProperty("n").GetString()!), Exponent = Base64Url.DecodeFromChars(jwk.GetProperty("e").GetString()!) });
                valid = key.VerifyData(signed, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
            else throw new OpenIdClientException("The id token's algorithm does not match its key.");
            if (!valid) throw new OpenIdClientException("The id token's signature is not valid.");

            var claims = JsonSerializer.Deserialize<JsonElement>(Base64Url.DecodeFromChars(parts[1]));
            if (claims.GetProperty("iss").GetString() != discovery.Issuer || discovery.Issuer.TrimEnd('/') != _authority) throw new OpenIdClientException("The id token is from another issuer.");
            if (claims.GetProperty("aud").GetString() != options.ClientId) throw new OpenIdClientException("The id token is for another client.");
            if (claims.GetProperty("exp").GetInt64() <= _clock.GetUtcNow().ToUnixTimeSeconds()) throw new OpenIdClientException("The id token has expired.");
            // a refresh answers no sign-in request, so it carries no nonce
            if (nonce is not null && (!claims.TryGetProperty("nonce", out var n) || n.GetString() != nonce)) throw new OpenIdClientException("The id token answers another sign-in (nonce).");

            return HomeIdentity.FromClaims(claims) ?? throw new OpenIdClientException("The id token's attrs claim is not what the home sends.");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException or CryptographicException)
        {
            throw new OpenIdClientException("The id token could not be read.", inner: ex);
        }
    }

    private sealed record Discovery(string Issuer, string AuthorizationEndpoint, string TokenEndpoint, string JwksUri, string? EndSessionEndpoint);

    private Discovery? _discovery;

    private async Task<Discovery> DiscoveryAsync(CancellationToken ct)
    {
        if (_discovery is { } known) return known;
        JsonElement d;
        try { d = await http.GetFromJsonAsync<JsonElement>(_authority + "/.well-known/openid-configuration", ct); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException) { throw new OpenIdClientException("The identity home could not be reached.", inner: ex); }
        try { return _discovery = new Discovery(d.GetProperty("issuer").GetString()!, d.GetProperty("authorization_endpoint").GetString()!, d.GetProperty("token_endpoint").GetString()!, d.GetProperty("jwks_uri").GetString()!, d.TryGetProperty("end_session_endpoint", out var end) ? end.GetString() : null); }
        catch (KeyNotFoundException ex) { throw new OpenIdClientException("The identity home's discovery document is incomplete.", inner: ex); }
    }

    private static string Random(int bytes) => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(bytes));
}
