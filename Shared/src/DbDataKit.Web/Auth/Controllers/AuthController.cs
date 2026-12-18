using DbDataKit.Operations;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Web.Auth.Controllers;

/// <param name="Authenticated">Whether the caller is signed in.</param>
/// <param name="UserId">The signed-in user's id.</param>
/// <param name="DisplayName">The signed-in user's name.</param>
/// <param name="Role">What the caller may do here, as a screen shows it: <c>admin</c> when they hold admin, <c>viewer</c> when they hold any role that reads, or null.</param>
/// <param name="Methods">Which sign-in methods this deployment offers, so the sign-in screen shows the
/// ones that exist rather than every one that was ever built.</param>
/// <param name="Development">The host runs with the development flag: every request without a session is the development administrator, and every page
/// shows a banner that says so.</param>
public sealed record AuthStatus(
    bool Authenticated, string? UserId, string? DisplayName, string? Role, IReadOnlyList<string> Methods, bool Development = false)
{
    /// <summary>The <see cref="Role"/> a screen shows for the roles held: <c>admin</c>, <c>viewer</c> or null.</summary>
    public static string? RoleOf(ServerRole held) =>
        ServerRoles.Allows(held, ServerRole.Admin) ? OperationRoles.Admin : ServerRoles.Allows(held, ServerRole.Viewer) ? OperationRoles.Viewer : null;
}

/// <summary>
/// Signing in, signing out, and asking who you are.
/// <para>
/// Anonymous case by case, not by default: a blanket <c>[AllowAnonymous]</c> on the class would
/// override every action's own <c>[Authorize]</c>. Each action that genuinely needs to bypass auth
/// says so itself; everything else in the app is closed by default. Windows sign-in is the identity
/// home's, never this controller's.
/// </para>
/// </summary>
[ApiController]
[Route("api/auth")]
public sealed class AuthController(
    AuthOptions options, PasskeyOptions passkeys, ISessionStore sessions, CurrentUser currentUser, IEnumerable<ISignOutHandler> signOutHandlers, IEnumerable<SignInMethod> otherMethods,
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
        if (passkeys.Enabled)
            methods.Add("passkeys");
        // ways in a host adds of its own (a console that signs people in through an identity home says "identity-home")
        methods.AddRange(otherMethods.Where(m => m.Offered?.Invoke() ?? true).Select(m => m.Name));

        return Ok(new AuthStatus(
            currentUser.Id is not null,
            currentUser.Id,
            currentUser.Name,
            AuthStatus.RoleOf(currentUser.Roles),
            methods,
            development.Any()));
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
}
