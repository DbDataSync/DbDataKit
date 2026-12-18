using System.Security.Claims;
using System.Text.Encodings.Web;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace DbDataKit.Web.Auth;

/// <summary>
/// Turns the session cookie into a principal.
/// <para>
/// A cookie rather than a JWT: there is no second service to present a token to, and a cookie backed
/// by a row is revocable — signing somebody out or disabling them takes effect on their next request
/// rather than whenever a token would have expired. The row is re-read every request for exactly that
/// reason.
/// </para>
/// <para>
/// This is the *only* authentication scheme the app uses: a session cookie (SignalR's requests
/// included), a console's token, a personal access token or an MCP client's token. Each names a
/// person, and what that person may do here is the host's <see cref="IHostRoles"/>, put on the
/// principal as role claims, so there is one answer to "who is this" and one to "what may they do".
/// A request with none of them is not signed in.
/// </para>
/// </summary>
public sealed class SessionAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    ISessionStore sessions,
    IUserAccounts users,
    AuthOptions authOptions,
    ConsoleTokenValidator? tokens = null,
    IPasswordCredentials? passwords = null,
    DevelopmentSignIn? development = null,
    IAgentClientCredentials? agentClients = null,
    IHostRoles? roles = null)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // A console's call carries a signed token naming the person (plan 13, U08), and no cookie: the server that is managed from a console has no users of its own, and the roles are the token's.
        if (tokens is not null && Request.Headers[ManagementAuthentication.TokenHeader].FirstOrDefault() is { Length: > 0 } token)
            return Task.FromResult(FromToken(tokens.Validate(token)));

        // a client that can send only a user name and password (a personal access token at the identity home, plan 13a U20); no Basic challenge is ever sent, so a browser never offers it on its own
        if (passwords is not null && Request.Headers.Authorization.FirstOrDefault() is { } authorization && authorization.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(FromPassword(authorization["Basic ".Length..].Trim()));

        // an outside agent that connects through a registered MCP client: its token signs in as the person who registered the client, and the principal names the client
        if (agentClients is not null && Request.Headers.Authorization.FirstOrDefault() is { } bearer && bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            && bearer["Bearer ".Length..].Trim() is var clientToken && clientToken.StartsWith(agentClients.Prefix, StringComparison.Ordinal))
            return FromAgentClientAsync(clientToken);

        var sessionId = Request.Cookies[authOptions.CookieName];
        if (string.IsNullOrEmpty(sessionId))
            return Task.FromResult(Development() ?? AuthenticateResult.NoResult());

        // SignalR cannot set headers on a WebSocket handshake, but it does send cookies — which is
        // the other reason this is a cookie scheme rather than a bearer one.
        var user = sessions.Resolve(sessionId, users);
        if (user is null)
            return Task.FromResult(Development() ?? AuthenticateResult.Fail("The session is not valid."));

        return Task.FromResult(AuthenticateResult.Success(Ticket(user)));
    }

    /// <summary>
    /// A host started with the development flag: a request with no session (or one that ended) is the development administrator, the person the host made
    /// at its start, so a browser and an agent on this machine reach every screen without signing in. Null otherwise, or when that person was removed.
    /// </summary>
    private AuthenticateResult? Development() =>
        development is not null && users.Get(DevelopmentAdministrator.Id) is { Enabled: true } user ? AuthenticateResult.Success(Ticket(user)) : null;

    private AuthenticateResult FromToken(TokenResult result) => ConsoleTokenAuthentication.Authenticate(result, authOptions.Product, Scheme.Name);

    private AuthenticateResult FromPassword(string encoded)
    {
        string text;
        try { text = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(encoded)); }
        catch (FormatException) { return AuthenticateResult.Fail("The credentials are not valid."); }
        var colon = text.IndexOf(':');
        if (colon <= 0) return AuthenticateResult.Fail("The credentials are not valid.");
        var user = passwords!.Verify(text[..colon], text[(colon + 1)..]);
        if (user is null) return AuthenticateResult.Fail("The credentials are not valid.");
        var ticket = Ticket(user);
        ((ClaimsIdentity)ticket.Principal.Identity!).AddClaim(new Claim(PasswordCredentials.MethodClaim, PasswordCredentials.Method));
        return AuthenticateResult.Success(ticket);
    }

    private async Task<AuthenticateResult> FromAgentClientAsync(string token)
    {
        if (await agentClients!.VerifyAsync(token, Context.RequestAborted) is not { } signIn) return AuthenticateResult.Fail("The token is not valid.");
        var ticket = Ticket(signIn.User);
        ((ClaimsIdentity)ticket.Principal.Identity!).AddClaims([
            new Claim(PasswordCredentials.MethodClaim, AgentClientClaims.Method),
            new Claim(AgentClientClaims.Client, signIn.ClientName),
            new Claim(AgentClientClaims.ClientId, signIn.ClientId),
        ]);
        if (signIn.Connection is { Length: > 0 } connection) ((ClaimsIdentity)ticket.Principal.Identity!).AddClaim(new Claim(AgentClientClaims.Connection, connection));
        return AuthenticateResult.Success(ticket);
    }

    private AuthenticationTicket Ticket(UserRecord user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id),
            new(authOptions.Product.UserIdClaim, user.Id),
            new(ClaimTypes.Name, user.DisplayName),
        };
        // what the person may do here is the host's answer, the same for every way they signed in
        claims.AddRange(RoleClaims.For(roles?.RolesOf(user.Id) ?? ServerRole.None));

        if (!string.IsNullOrWhiteSpace(user.Email))
            claims.Add(new Claim(ClaimTypes.Email, user.Email));

        return new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name);
    }
}
