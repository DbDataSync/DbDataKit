using DbDataKit.State;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Web.Auth.Controllers;

/// <param name="Authenticated">Whether the caller is signed in (a user, or a network-trust grant that has a role but no user id).</param>
/// <param name="UserId">The signed-in user's id; null for a network-trust grant.</param>
/// <param name="DisplayName">The signed-in user's name.</param>
/// <param name="Role">The caller's role, or null.</param>
/// <param name="Methods">Which sign-in methods this deployment offers, so the sign-in screen shows the
/// ones that exist rather than every one that was ever built.</param>
/// <param name="Development">The host runs with the development flag: every request without a session is the development administrator, and every page
/// shows a banner that says so.</param>
public sealed record AuthStatus(
    bool Authenticated, string? UserId, string? DisplayName, string? Role, IReadOnlyList<string> Methods, bool Development = false);

/// <summary>
/// Signing in, signing out, and asking who you are.
/// <para>
/// Anonymous case by case, not by default — a blanket <c>[AllowAnonymous]</c> on the class would
/// override every action's own <c>[Authorize]</c>, including <see cref="SignInWithWindows"/>'s, which
/// depends on one actually running to negotiate a Windows identity in the first place. Each action that
/// genuinely needs to bypass auth says so itself; everything else in the app is closed by default.
/// </para>
/// </summary>
[ApiController]
[Route("api/auth")]
public sealed class AuthController(
    AuthOptions options, PasskeyOptions passkeys, IUserAccounts users, ISessionStore sessions, CurrentUser currentUser, IEnumerable<ISignOutHandler> signOutHandlers, IEnumerable<SignInMethod> otherMethods,
    IEnumerable<DevelopmentSignIn> development)
    : ControllerBase
{
    /// <summary>
    /// Who the caller is, and how they could sign in. The one endpoint the SPA can always call — the
    /// answer to "am I signed in" cannot itself require being signed in.
    /// </summary>
    [HttpGet("status")]
    [AllowAnonymous]
    public ActionResult<AuthStatus> Status()
    {
        var methods = new List<string>();
        if (options.WindowsEnabled)
            methods.Add("windows");
        if (passkeys.Enabled)
            methods.Add("passkeys");
        // ways in a host adds of its own (a console that signs people in through an identity home says "identity-home")
        methods.AddRange(otherMethods.Where(m => m.Offered?.Invoke() ?? true).Select(m => m.Name));

        return Ok(new AuthStatus(
            // A real signed-in user has an id; a network-trust fallback grant (phase 164's
            // Auth:Network:*, replacing the old Auth:Disabled) has a role but no id — either counts.
            currentUser.Id is not null || currentUser.Role is not null,
            currentUser.Id,
            currentUser.Name,
            currentUser.Role?.ToString(),
            methods,
            development.Any()));
    }

    /// <summary>
    /// Negotiates a Windows identity and, if it is in one of the configured groups, mints a session.
    /// <para>
    /// A dedicated endpoint rather than negotiating on every request: Kerberos on every call is a cost
    /// for no benefit once a session exists, and it keeps one answer to "who is this" — the session
    /// cookie — for the controllers and for SignalR alike.
    /// </para>
    /// </summary>
    [HttpPost("windows")]
    [Authorize(AuthenticationSchemes = NegotiateDefaults.AuthenticationScheme)]
    public IActionResult SignInWithWindows()
    {
        if (!options.WindowsEnabled)
            return BadRequest(new { error = "Windows authentication is not configured on this deployment." });

        var identity = WindowsSignIn.Resolve(HttpContext.User, options);
        if (identity is null)
        {
            return BadRequest(new
            {
                error = "This deployment is not running on Windows, so it cannot authenticate a Windows identity.",
            });
        }

        if (identity.Role is not { } role)
        {
            // Not a 403 about a missing permission: this account is not a user of this application at
            // all, and saying which groups would grant access is the actionable half.
            return StatusCode(403, new
            {
                error =
                    $"'{identity.Name}' is not a member of a group this deployment grants access to. " +
                    $"Admin group: {options.AdminGroup ?? "(none)"}; viewer group: {options.ViewerGroup ?? "(none)"}.",
            });
        }

        UserRecord user;
        try { user = WindowsSignIn.Upsert(users, identity, role); }
        catch (AccountConflictException ex) { return StatusCode(409, new { error = ex.Message }); }
        if (!user.Enabled)
            return StatusCode(403, new { error = $"'{user.DisplayName}' is disabled in {options.Product.Name}." });

        IssueSession(user);
        return Ok(new AuthStatus(true, user.Id, user.DisplayName, user.Role.ToString(), ["windows"]));
    }

    [HttpPost("sign-out")]
    [AllowAnonymous]
    public async Task<IActionResult> SignOutOfProduct(CancellationToken ct)
    {
        string? redirectTo = null;
        if (Request.Cookies[options.CookieName] is { } sessionId)
        {
            // a console with an identity home has it end the person's session there too, which it reads from the session before it goes: the answer then says where to send the browser
            foreach (var handler in signOutHandlers)
                redirectTo ??= await handler.SignedOutAsync(sessionId, ct);
            sessions.Delete(sessionId);
        }

        Response.Cookies.Delete(options.CookieName);
        return redirectTo is null ? NoContent() : Ok(new { redirectTo });
    }

    private void IssueSession(UserRecord user)
    {
        var session = sessions.Create(user.Id);

        Response.Cookies.Append(options.CookieName, session.Id, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            // Only over HTTPS when the request itself was — a `Secure` cookie on a plain-HTTP
            // deployment is a cookie the browser never sends back, which reads as "sign-in silently
            // does nothing".
            Secure = Request.IsHttps,
            Expires = session.ExpiresAtUtc,
            Path = "/",
        });
    }
}
