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
/// This is the *only* authentication scheme the app uses. Windows negotiation happens on one
/// endpoint, which mints a session; every other request — including SignalR's — is a session cookie.
/// That keeps one answer to "who is this" rather than one per method.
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
    IAgentClientCredentials? agentClients = null)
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
            return Task.FromResult(FromAgentClient(clientToken));

        var sessionId = Request.Cookies[authOptions.CookieName];
        if (string.IsNullOrEmpty(sessionId))
            return Task.FromResult(Development() ?? NetworkFallback());

        // SignalR cannot set headers on a WebSocket handshake, but it does send cookies — which is
        // the other reason this is a cookie scheme rather than a bearer one.
        var user = sessions.Resolve(sessionId, users);
        if (user is null)
            return Task.FromResult(Development() ?? AuthenticateResult.Fail("The session is not valid."));

        return Task.FromResult(AuthenticateResult.Success(Ticket(user)));
    }

    /// <summary>
    /// No session cookie at all — phase 164's replacement for the old blanket <c>Auth:Disabled</c>: a
    /// role-scoped, network-trust fallback rather than one switch that granted Admin to every request
    /// from anywhere. Admin is checked first (the same "both checked, admin wins" precedent
    /// <see cref="WindowsSignIn.Resolve"/> already uses), then Viewer; neither configured means this
    /// falls through to <see cref="AuthenticateResult.NoResult"/>, same as today, requiring a real
    /// sign-in.
    /// </summary>
    private AuthenticateResult NetworkFallback()
    {
        var remote = Context.Connection.RemoteIpAddress;
        // A null remote address is a connection this process cannot attribute — an in-memory test
        // server, or a transport that does not report one — treated as loopback, the same convention
        // RunnerStateGuard's own loopback check already uses and for the same reason: the alternative
        // is that nothing reaches it at all.
        var isLoopback = remote is null || System.Net.IPAddress.IsLoopback(remote);

        if (isLoopback && authOptions.NetworkAdmin == AdminNetworkTrust.Loopback)
            return AuthenticateResult.Success(Anonymous(UserRole.Admin));

        if (authOptions.NetworkViewer == ViewerNetworkTrust.Remote
            || (isLoopback && authOptions.NetworkViewer == ViewerNetworkTrust.Loopback))
        {
            return AuthenticateResult.Success(Anonymous(UserRole.Viewer));
        }

        return AuthenticateResult.NoResult();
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

    private AuthenticateResult FromAgentClient(string token)
    {
        if (agentClients!.Verify(token) is not { } signIn) return AuthenticateResult.Fail("The token is not valid.");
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
            new(ClaimTypes.Role, user.Role.ToString()),
        };

        if (!string.IsNullOrWhiteSpace(user.Email))
            claims.Add(new Claim(ClaimTypes.Email, user.Email));

        return new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name);
    }

    /// <summary>
    /// A network-trust fallback grant: nobody has a name, which is exactly what "trusted by network,
    /// not by sign-in" means. Config commits fall back to the system identity, because attributing them
    /// to a person nobody identified would be a lie.
    /// </summary>
    private AuthenticationTicket Anonymous(UserRole role)
    {
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Role, role.ToString())], Scheme.Name);
        return new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name);
    }
}
