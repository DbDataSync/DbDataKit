using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataKit.Identity;

/// <summary>An authorization request as the provider needs it (the query of GET /authorize).</summary>
public sealed record AuthorizeRequest(string? ClientId, string? RedirectUri, string? ResponseType, string? Scope, string? State, string? Nonce, string? CodeChallenge, string? CodeChallengeMethod);

/// <summary>The answer to an authorization request: a URI to send the browser to, or, when the client or its redirect URI cannot be trusted, a message to show instead (never a redirect).</summary>
public sealed record AuthorizeResult(string? RedirectTo, string? Error);

/// <summary>
/// A token request as the provider needs it (the form of POST /token). For <see cref="OpenIdProvider.TokenExchangeGrant"/> <c>SubjectToken</c> is a refresh token of the authenticated client (RFC 8693 <c>subject_token</c>) and
/// <c>Audience</c> what the new token is for, <c>app:&lt;instance&gt;</c>.
/// </summary>
public sealed record TokenRequest(string? GrantType, string? Code, string? RedirectUri, string? ClientId, string? ClientSecret, string? CodeVerifier, string? RefreshToken = null, string? SubjectToken = null, string? Audience = null, string? SubjectTokenType = null);

/// <summary>Tokens for a client; the refresh token only when the client asked for <c>offline_access</c>.</summary>
public sealed record TokenResponse(string AccessToken, string IdToken, int ExpiresIn, string Scope, string? RefreshToken = null);

/// <summary>An OpenID Connect RP-Initiated Logout request (the query or form of the end-session endpoint).</summary>
public sealed record EndSessionRequest(string? IdTokenHint, string? ClientId, string? PostLogoutRedirectUri, string? State);

/// <param name="RedirectTo">Where to send the browser: only when the hint was a token this home issued and the address is one the client registered; otherwise null (show a page).</param>
/// <param name="UserId">Whose session the hint names, or null when there was no usable hint.</param>
public sealed record EndSessionResult(string? RedirectTo, string? UserId);

/// <summary>A token request that is refused, in the words of RFC 6749 section 5.2.</summary>
public sealed class OAuthException(string error, string description, int status = 400) : Exception(description)
{
    public string Error { get; } = error;
    public int Status { get; } = status;
}

/// <summary>
/// The OpenID Connect provider of the identity home: the authorization code flow with PKCE (S256 only), id tokens and access tokens signed ES256, discovery and userinfo. Signing a person in is the host's (it hands the
/// signed-in user id to <see cref="Authorize"/>); this issues the code and trades it for tokens that carry the home's user id as <c>sub</c>, the groups, and the roles held on every server and app (<c>dbdata_roles</c>).
/// </summary>
public sealed class OpenIdProvider(StateDatabase database, IUserAccounts users, HomeDirectory directory, OidcClients clients, SigningKeys keys, string issuer, TimeProvider? clock = null, IAppGrants? apps = null, TimeSpan? refreshLifetime = null, Func<string, bool>? appHosts = null, string? endpointBase = null)
{
    /// <summary>The grant an apps host uses to get an instance's access token for a person it signed in (RFC 8693; plan 26 AP19).</summary>
    public const string TokenExchangeGrant = "urn:ietf:params:oauth:grant-type:token-exchange";

    /// <summary>The <c>subject_token_type</c> of the exchange: the client's refresh token for the person.</summary>
    public const string RefreshTokenType = "urn:ietf:params:oauth:token-type:refresh_token";

    /// <summary>The <c>issued_token_type</c> of the exchange's answer.</summary>
    public const string AccessTokenType = "urn:ietf:params:oauth:token-type:access_token";

    private const string Module = IdentityModule.Name;


    public static readonly TimeSpan CodeLifetime = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(10);

    /// <summary>How long a person's refresh tokens last from the sign-in, however often they are used: the length of a console's session, so a session cannot outlive the home's word.</summary>
    public static readonly TimeSpan RefreshLifetime = TimeSpan.FromHours(12);

    private static readonly string[] KnownScopes = ["openid", "profile", "email", "offline_access"];

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>How long a person's refresh tokens last from the sign-in: the host's session length (plan 13a U22), <see cref="RefreshLifetime"/> (12 hours) by default.</summary>
    private readonly TimeSpan _refreshLifetime = refreshLifetime ?? RefreshLifetime;

    public string Issuer { get; } = issuer.TrimEnd('/');

    /// <summary>The address the endpoints start with: the issuer and <c>/identity</c> for a home with an address of its own, the issuer itself for a home mounted under a prefix.</summary>
    private readonly string _endpointBase = (endpointBase ?? issuer.TrimEnd('/') + "/identity").TrimEnd('/');

    public object Discovery() => new
    {
        issuer = Issuer,
        authorization_endpoint = _endpointBase + "/authorize",
        token_endpoint = _endpointBase + "/token",
        end_session_endpoint = _endpointBase + "/end-session",
        userinfo_endpoint = _endpointBase + "/userinfo",
        jwks_uri = _endpointBase + "/jwks",
        response_types_supported = new[] { "code" },
        grant_types_supported = appHosts is null ? new[] { "authorization_code", "refresh_token" } : new[] { "authorization_code", "refresh_token", TokenExchangeGrant },
        subject_types_supported = new[] { "public" },
        id_token_signing_alg_values_supported = new[] { "ES256" },
        scopes_supported = KnownScopes,
        token_endpoint_auth_methods_supported = new[] { "client_secret_post", "none" },
        code_challenge_methods_supported = new[] { "S256" },
        claims_supported = new[] { "sub", "name", "email", "groups", "dbdata_roles", "attrs", "nonce" },
    };

    /// <summary>Checks the request and, for the user who is signed in, makes a code and the URI that carries it back to the client.</summary>
    public AuthorizeResult Authorize(AuthorizeRequest request, string signedInUserId)
    {
        // Until the client and the redirect URI are known good, nothing is redirected: an attacker's redirect URI must never receive an error either.
        var client = request.ClientId is null ? null : clients.Find(request.ClientId);
        if (client is null) return new(null, "The client is not known.");
        if (request.RedirectUri is null || !client.RedirectUris.Contains(request.RedirectUri, StringComparer.Ordinal)) return new(null, "The redirect URI is not one this client registered.");

        string Back(string error, string description) => Redirect(request.RedirectUri, ("error", error), ("error_description", description), ("state", request.State));
        if (request.ResponseType != "code") return new(Back("unsupported_response_type", "Only response_type=code is supported."), null);
        var scopes = (request.Scope ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!scopes.Contains("openid")) return new(Back("invalid_scope", "The scope must include openid."), null);
        if (string.IsNullOrEmpty(request.CodeChallenge) || request.CodeChallengeMethod != "S256") return new(Back("invalid_request", "PKCE is required: a code_challenge with code_challenge_method=S256."), null);
        if (request.CodeChallenge.Length is < 43 or > 128) return new(Back("invalid_request", "The code_challenge is not a SHA-256 hash in base64url."), null);
        if (users.Get(signedInUserId) is not { Enabled: true }) return new(Back("access_denied", "The user cannot sign in."), null);
        if (client.App is { } app && apps?.ScopeOf(app) is null) return new(Back("access_denied", "The app has no approved version, so it gets no token."), null);

        var code = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, """
                INSERT INTO {table:authorization_code} (code_hash, client_id, account_id, redirect_uri, code_challenge, nonce, scope, expires_at)
                VALUES ($hash, $client, $user, $redirect, $challenge, $nonce, $scope, $expires);
                """);
            cmd.Bind(database, "hash", Hash(code));
            cmd.Bind(database, "client", client.ClientId);
            cmd.Bind(database, "user", signedInUserId);
            cmd.Bind(database, "redirect", request.RedirectUri);
            cmd.Bind(database, "challenge", request.CodeChallenge);
            cmd.Bind(database, "nonce", request.Nonce, System.Data.DbType.String);
            cmd.Bind(database, "scope", string.Join(' ', scopes.Where(KnownScopes.Contains)));
            cmd.Bind(database, "expires", _clock.GetUtcNow() + CodeLifetime);
            cmd.ExecuteNonQuery();
        });
        return new(Redirect(request.RedirectUri, ("code", code), ("state", request.State)), null);
    }

    /// <summary>Trades a code (or a refresh token) for tokens. Anything wrong is an <see cref="OAuthException"/>; a code works once, whatever happens after it is presented.</summary>
    public TokenResponse Exchange(TokenRequest request)
    {
        if (request.GrantType == "refresh_token") return Refresh(request);
        if (request.GrantType == TokenExchangeGrant) return ExchangeForApp(request);
        if (request.GrantType != "authorization_code") throw new OAuthException("unsupported_grant_type", "Only authorization_code and refresh_token are supported.");
        if (request.ClientId is null || !clients.Authenticates(request.ClientId, request.ClientSecret)) throw new OAuthException("invalid_client", "The client could not be authenticated.", 401);
        if (string.IsNullOrEmpty(request.Code) || string.IsNullOrEmpty(request.CodeVerifier)) throw new OAuthException("invalid_request", "code and code_verifier are required.");

        var grant = Consume(Hash(request.Code)) ?? throw new OAuthException("invalid_grant", "The code is not valid.");
        if (grant.ClientId != request.ClientId || grant.RedirectUri != request.RedirectUri) throw new OAuthException("invalid_grant", "The code was not issued to this client and redirect URI.");
        if (grant.ExpiresAt < _clock.GetUtcNow()) throw new OAuthException("invalid_grant", "The code has expired.");
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(request.CodeVerifier)));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(challenge), Encoding.ASCII.GetBytes(grant.CodeChallenge))) throw new OAuthException("invalid_grant", "The code_verifier does not match the code_challenge.");
        var user = users.Get(grant.UserId);
        if (user is not { Enabled: true }) throw new OAuthException("invalid_grant", "The user cannot sign in.");

        string? refresh = grant.Scope.Split(' ').Contains("offline_access")
            ? NewRefreshToken(Guid.NewGuid().ToString("N"), request.ClientId, user.Id, grant.Scope, _clock.GetUtcNow() + _refreshLifetime)
            : null;
        return Issue(user, request.ClientId, grant.Scope, grant.Nonce, refresh);
    }

    /// <summary>
    /// The token exchange (RFC 8693; plan 26 AP19): an apps host that signed a person in with its own confidential client trades that person's refresh token for the access token of one app instance, so the app's token is the home's
    /// and the host signs nothing. The client authenticates (with its secret when it has one: a confidential client is the better registration, a public one is what the suite's setups make and holds no more power than the refresh token it presents already gives); only a client the host of the home named as an apps host may ask (<c>appHosts</c>), and only with a refresh token of its own that is still the one in force
    /// (not used, not revoked, not expired). The refresh token is <b>not</b> used up and no new one is made: the host's own refresh keeps rotating it. The instance is the audience (<c>app:&lt;instance&gt;</c>; a preview is an instance
    /// of its own, whose roles are those of the instance it previews, <see cref="IAppGrants.RolesFrom"/>); the instance must have its client here, the person must hold a role on it, and what the token allows
    /// is what any token of the instance allows: the approved manifest's scope narrowed by the person's roles (<see cref="Issue"/>). Anything else is refused in the words of RFC 6749 and 8693.
    /// </summary>
    private TokenResponse ExchangeForApp(TokenRequest request)
    {
        if (request.ClientId is null || !clients.Authenticates(request.ClientId, request.ClientSecret)) throw new OAuthException("invalid_client", "The client could not be authenticated.", 401);
        if (appHosts is null || !appHosts(request.ClientId)) throw new OAuthException("unauthorized_client", "This client may not exchange tokens: only the apps host of this home may.");
        if (string.IsNullOrEmpty(request.SubjectToken)) throw new OAuthException("invalid_request", "subject_token is required.");
        if (request.SubjectTokenType is not null && request.SubjectTokenType != RefreshTokenType) throw new OAuthException("invalid_request", $"subject_token_type is {RefreshTokenType}.");
        if (request.Audience is not { } audience || !audience.StartsWith(AppAudience.Prefix, StringComparison.Ordinal) || audience.Length == AppAudience.Prefix.Length)
            throw new OAuthException("invalid_target", "audience is app:<instance>.");
        var instance = audience[AppAudience.Prefix.Length..];
        if (clients.AppClientOf(instance) is not { } appClient) throw new OAuthException("invalid_target", "No such app instance is registered here.");

        var row = ReadRefresh(Hash(request.SubjectToken));
        if (row is null || row.ClientId != request.ClientId || row.RevokedAt is not null || row.UsedAt is not null) throw new OAuthException("invalid_grant", "The subject token is not valid.");
        if (row.ExpiresAt <= _clock.GetUtcNow()) throw new OAuthException("invalid_grant", "The subject token has expired.");
        var user = users.Get(row.UserId);
        if (user is not { Enabled: true })
        {
            RevokeFamily(row.FamilyId);
            throw new OAuthException("invalid_grant", "The user cannot sign in.");
        }
        if (directory.RolesIn(user.Id, RolesFrom(instance)) == ServerRole.None) throw new OAuthException("access_denied", "The person holds no role on this app.", 403);
        return Issue(user, appClient.ClientId, "openid", null, null, instance);
    }

    // a preview is opened by the people who may open the instance it previews
    private string RolesFrom(string instance) => apps?.RolesFrom(instance) ?? instance;

    private TokenResponse Issue(UserRecord user, string clientId, string scope, string? nonce, string? refreshToken, string? appInstance = null)
    {
        var now = _clock.GetUtcNow().ToUnixTimeSeconds();
        var scopes = scope.Split(' ');
        var claims = new Dictionary<string, object?> { ["iss"] = Issuer, ["sub"] = user.Id, ["aud"] = clientId, ["iat"] = now, ["exp"] = now + (long)TokenLifetime.TotalSeconds };
        if (nonce is not null) claims["nonce"] = nonce;
        if (scopes.Contains("profile")) claims["name"] = user.DisplayName;
        if (scopes.Contains("email") && user.Email is not null)
        {
            claims["email"] = user.Email;
            // Only an address an administrator entered (or the domain gave) is vouched for; one the person typed themselves is not, and a relying party must not link accounts on it (plan 13a U16).
            claims["email_verified"] = user.EmailVerified;
        }
        claims["groups"] = directory.GroupsOf(user.Id).Select(g => g.Name).ToList();
        claims["dbdata_roles"] = directory.AllRoles(user.Id);
        if (DirectoryAttributes.ToClaim(directory.AttributesOf(user.Id)) is { } attrs) claims[DirectoryAttributes.Claim] = attrs;
        var access = new Dictionary<string, object?> { ["iss"] = Issuer, ["sub"] = user.Id, ["aud"] = Issuer, ["client_id"] = clientId, ["scope"] = scope, ["iat"] = now, ["exp"] = now + (long)TokenLifetime.TotalSeconds };
        if (clients.Find(clientId)?.App is { } app)
        {
            var instance = appInstance ?? app;
            // An app's access token is for the instance, not the home (plan 13a U19): the audience is the instance, the roles are the ones the person holds on it, and the scope is the approved manifest's narrowed by
            // those roles, so the token is never wider than the person. Read again at every refresh. An instance with no approved version gets nothing.
            var manifest = apps?.ScopeOf(instance) ?? throw new OAuthException("invalid_grant", "The app has no approved version, so it gets no token.");
            var held = directory.RolesIn(user.Id, RolesFrom(app));
            access["aud"] = AppAudience.Of(instance);
            access["name"] = user.DisplayName;
            access["dbdata_roles"] = ServerRoles.Names(ServerRoles.Close(held));
            access["dbdata_scope"] = AppScope.Narrow(manifest, held);
        }
        return new(Sign(access, "at+jwt"), Sign(claims, "JWT"), (int)TokenLifetime.TotalSeconds, scope, refreshToken);
    }

    /// <summary>
    /// The refresh_token grant (RFC 6749 section 6): new tokens made from what the home holds now (the roles are read again, not copied from the sign-in), and a new refresh token in place of the one used. A token
    /// that was already used revokes its whole family (it was copied, or the client lost a response); so does a user who has been disabled.
    /// </summary>
    private TokenResponse Refresh(TokenRequest request)
    {
        if (request.ClientId is null || !clients.Authenticates(request.ClientId, request.ClientSecret)) throw new OAuthException("invalid_client", "The client could not be authenticated.", 401);
        if (string.IsNullOrEmpty(request.RefreshToken)) throw new OAuthException("invalid_request", "refresh_token is required.");

        var hash = Hash(request.RefreshToken);
        var row = ReadRefresh(hash);
        if (row is null || row.ClientId != request.ClientId || row.RevokedAt is not null) throw new OAuthException("invalid_grant", "The refresh token is not valid.");
        if (row.ExpiresAt <= _clock.GetUtcNow()) throw new OAuthException("invalid_grant", "The refresh token has expired.");
        if (!MarkRefreshUsed(hash))
        {
            RevokeFamily(row.FamilyId);
            throw new OAuthException("invalid_grant", "The refresh token was already used; the sign-in is ended.");
        }
        var user = users.Get(row.UserId);
        if (user is not { Enabled: true })
        {
            RevokeFamily(row.FamilyId);
            throw new OAuthException("invalid_grant", "The user cannot sign in.");
        }
        var next = NewRefreshToken(row.FamilyId, row.ClientId, row.UserId, row.Scope, row.ExpiresAt);
        return Issue(user, row.ClientId, row.Scope, null, next);
    }

    /// <summary>
    /// OpenID Connect RP-Initiated Logout: ends what the home keeps for a person (every refresh token they hold, at every client). The id token hint names the person and the client; an expired one is fine, a token that is not
    /// this home's is ignored. The browser is sent back only to an address the client registered, and only with a hint that proves which client is asking. The host ends its own cookie session (see <see cref="OpenIdHostOptions.EndSession"/>).
    /// </summary>
    public EndSessionResult EndSession(EndSessionRequest request)
    {
        var claims = Verify(request.IdTokenHint, "JWT", allowExpired: true);
        if (claims is null || claims.GetValueOrDefault("sub") is not string userId || claims.GetValueOrDefault("aud") is not string audience) return new(null, null);
        RevokeUser(userId);
        if (request.ClientId is not null && request.ClientId != audience) return new(null, userId);
        if (request.PostLogoutRedirectUri is null || clients.Find(audience) is not { } client || client.PostLogoutRedirectUris?.Contains(request.PostLogoutRedirectUri, StringComparer.Ordinal) != true) return new(null, userId);
        return new(Redirect(request.PostLogoutRedirectUri, ("state", request.State)), userId);
    }

    /// <summary>Ends every refresh token of <paramref name="userId"/>; the host calls this too for the person whose cookie session it is ending.</summary>
    public void RevokeUser(string userId) => database.Retry(() =>
    {
        using var connection = database.OpenConnection();
        using var cmd = database.Command(Module, connection, "UPDATE {table:refresh_token} SET revoked_at = $at WHERE account_id = $user AND revoked_at IS NULL;");
        cmd.Bind(database, "at", _clock.GetUtcNow());
        cmd.Bind(database, "user", userId);
        cmd.ExecuteNonQuery();
    });

    private void RevokeFamily(string familyId) => database.Retry(() =>
    {
        using var connection = database.OpenConnection();
        using var cmd = database.Command(Module, connection, "UPDATE {table:refresh_token} SET revoked_at = $at WHERE family_id = $family AND revoked_at IS NULL;");
        cmd.Bind(database, "at", _clock.GetUtcNow());
        cmd.Bind(database, "family", familyId);
        cmd.ExecuteNonQuery();
    });

    private string NewRefreshToken(string familyId, string clientId, string userId, string scope, DateTimeOffset expires)
    {
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "INSERT INTO {table:refresh_token} (token_hash, family_id, client_id, account_id, scope, expires_at) VALUES ($hash, $family, $client, $user, $scope, $expires);");
            cmd.Bind(database, "hash", Hash(token));
            cmd.Bind(database, "family", familyId);
            cmd.Bind(database, "client", clientId);
            cmd.Bind(database, "user", userId);
            cmd.Bind(database, "scope", scope);
            cmd.Bind(database, "expires", expires);
            cmd.ExecuteNonQuery();
        });
        return token;
    }

    private sealed record RefreshRow(string FamilyId, string ClientId, string UserId, string Scope, DateTimeOffset ExpiresAt, DateTimeOffset? RevokedAt, DateTimeOffset? UsedAt = null);

    private RefreshRow? ReadRefresh(string hash) => database.Retry(() =>
    {
        using var connection = database.OpenConnection();
        using var cmd = database.Command(Module, connection, "SELECT family_id, client_id, account_id, scope, expires_at, revoked_at, used_at FROM {table:refresh_token} WHERE token_hash = $hash;");
        cmd.Bind(database, "hash", hash);
        using var reader = cmd.ExecuteReader();
        return reader.Read()
            ? new RefreshRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.Time(4), reader.NullableTime(5), reader.NullableTime(6))
            : null;
    });

    /// <summary>Marks the token used in one statement, so two requests with the same token cannot both succeed.</summary>
    private bool MarkRefreshUsed(string hash) => database.Retry(() =>
    {
        using var connection = database.OpenConnection();
        using var cmd = database.Command(Module, connection, "UPDATE {table:refresh_token} SET used_at = $at WHERE token_hash = $hash AND used_at IS NULL AND revoked_at IS NULL;");
        cmd.Bind(database, "at", _clock.GetUtcNow());
        cmd.Bind(database, "hash", hash);
        return cmd.ExecuteNonQuery() == 1;
    });

    /// <summary>The claims of a userinfo request (the access token), or null when the token is not one this home issued or has expired.</summary>
    public IReadOnlyDictionary<string, object?>? UserInfo(string? accessToken)
    {
        var claims = Verify(accessToken, "at+jwt");
        if (claims is null || claims.GetValueOrDefault("aud") as string != Issuer || users.Get((string)claims["sub"]!) is not { Enabled: true } user) return null;
        var scopes = ((string?)claims.GetValueOrDefault("scope") ?? "").Split(' ');
        var info = new Dictionary<string, object?> { ["sub"] = user.Id };
        if (scopes.Contains("profile")) info["name"] = user.DisplayName;
        if (scopes.Contains("email") && user.Email is not null)
        {
            info["email"] = user.Email;
            info["email_verified"] = user.EmailVerified;
        }
        info["groups"] = directory.GroupsOf(user.Id).Select(g => g.Name).ToList();
        info["dbdata_roles"] = directory.AllRoles(user.Id);
        if (DirectoryAttributes.ToClaim(directory.AttributesOf(user.Id)) is { } attrs) info[DirectoryAttributes.Claim] = attrs;
        return info;
    }

    /// <summary>The claims of a token this home signed, when its signature, issuer, type and expiry are right (<paramref name="allowExpired"/> accepts an expired one: an id token hint is one); otherwise null.</summary>
    public IReadOnlyDictionary<string, object?>? Verify(string? jwt, string expectedType, bool allowExpired = false)
    {
        var parts = (jwt ?? "").Split('.');
        if (parts.Length != 3) return null;
        try
        {
            var header = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Base64Url.DecodeFromChars(parts[0]))!;
            if (header["alg"].GetString() != "ES256" || header["typ"].GetString() != expectedType) return null;
            var key = keys.Find(header["kid"].GetString() ?? "");
            if (key is null || !key.Private.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), Base64Url.DecodeFromChars(parts[2]), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) return null;
            var raw = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Base64Url.DecodeFromChars(parts[1]))!;
            if (raw["iss"].GetString() != Issuer || (!allowExpired && raw["exp"].GetInt64() <= _clock.GetUtcNow().ToUnixTimeSeconds())) return null;
            return raw.ToDictionary(p => p.Key, p => p.Value.ValueKind == JsonValueKind.String ? (object?)p.Value.GetString() : p.Value.Clone());
        }
        catch (Exception ex) when (ex is JsonException or FormatException or KeyNotFoundException or InvalidOperationException or ArgumentException) { return null; }
    }

    private string Sign(Dictionary<string, object?> claims, string type)
    {
        var key = keys.Current();
        var header = new Dictionary<string, object?> { ["alg"] = "ES256", ["typ"] = type, ["kid"] = key.Kid };
        var input = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(header)) + "." + Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(claims));
        return input + "." + Base64Url.EncodeToString(key.Private.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    private sealed record Grant(string ClientId, string UserId, string RedirectUri, string CodeChallenge, string? Nonce, string Scope, DateTimeOffset ExpiresAt);

    /// <summary>Reads a code and marks it used in one statement-pair, so two requests with the same code cannot both succeed.</summary>
    private Grant? Consume(string codeHash) => database.Retry(() =>
    {
        using var connection = database.OpenConnection();
        using (var mark = database.Command(Module, connection, "UPDATE {table:authorization_code} SET used_at = $at WHERE code_hash = $hash AND used_at IS NULL;"))
        {
            mark.Bind(database, "at", _clock.GetUtcNow());
            mark.Bind(database, "hash", codeHash);
            if (mark.ExecuteNonQuery() != 1) return null;
        }
        using var cmd = database.Command(Module, connection, "SELECT client_id, account_id, redirect_uri, code_challenge, nonce, scope, expires_at FROM {table:authorization_code} WHERE code_hash = $hash;");
        cmd.Bind(database, "hash", codeHash);
        using var reader = cmd.ExecuteReader();
        return reader.Read()
            ? new Grant(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5), reader.Time(6))
            : null;
    });

    private static string Hash(string code) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code))).ToLowerInvariant();

    private static string Redirect(string uri, params (string Key, string? Value)[] query)
    {
        var present = query.Where(q => q.Value is not null).Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value!)}").ToList();
        if (present.Count == 0) return uri;
        return uri + (uri.Contains('?') ? '&' : '?') + string.Join('&', present);
    }
}
