using DbDataKit.Operations;
using DbDataKit.State;
using System.Text.Json;
using Fido2NetLib;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Web.Auth.Controllers;

/// <param name="ForUserId">Set to give an existing user another way in.</param>
/// <param name="Email">Whose invitation it is: required for a new user (the address is the account's key, so a local user, a Windows account and the identity home all meet on it), and not allowed with <paramref name="ForUserId"/>, whose account has its own.</param>
public sealed record CreateInviteRequest(string? ForUserId, string? Email = null);

/// <param name="ExpiresAtUtc">When the invitation stops working.</param>
/// <param name="Url">Shown once, and never recoverable — the code is hashed the moment it is made.</param>
public sealed record CreatedInvite(string Url, DateTimeOffset ExpiresAtUtc);

public sealed record InviteSummary(
    string Id, string? UserId, DateTimeOffset CreatedAtUtc, DateTimeOffset ExpiresAtUtc);

/// <param name="Code">The invitation's secret code, from the link.</param>
/// <param name="Email">Used only by an invitation that carries no address (the first-run invitation, which nobody made), and then kept for display and git attribution, never matched on: nothing proves it is the person's. An invitation
/// an administrator made carries the address the administrator entered, and this is ignored.</param>
/// <param name="DisplayName">Ignored when the invite names an existing user — that person already has
/// a name, and letting an invite rename them would be a rename disguised as an enrolment.</param>
public sealed record RedeemInviteRequest(string Code, string DisplayName, string? Email);

/// <summary>
/// Invitations: making them, and redeeming one by enrolling a passkey. Making and listing them run <see cref="UserOperations.CreateInvite"/> and <see cref="UserOperations.ListInvites"/> as the
/// signed-in person, the same operations an agent calls.
/// <para>
/// Redemption is anonymous by necessity — the whole point is that the person redeeming has no way in
/// yet. What protects it is the code, which is a 256-bit random value that exists in exactly one
/// place: whatever the inviter pasted into a message.
/// </para>
/// </summary>
[ApiController]
[Route("api/invites")]
public sealed class InvitesController(
    IInviteStore invites,
    IUserAccounts users,
    ISessionStore sessions,
    PasskeyService passkeys,
    CurrentUser currentUser,
    AuthOptions authOptions,
    IEnumerable<BootstrapInviteLocation> bootstrapLocation,
    IOneTimeValues held,
    UserOperations operations,
    OperationPipeline pipeline,
    IEnumerable<IInviteRedemption> redemptions,
    IEnumerable<IHostRoles> roles) : ControllerBase
{
    /// <summary>How long a passkey ceremony may take between its two calls.</summary>
    private static readonly TimeSpan CeremonyLifetime = TimeSpan.FromMinutes(5);

    private string RegistrationStateCookie => authOptions.Product.PasskeyRegistrationCookie;
    private string AssertionStateCookie => authOptions.Product.PasskeyAssertionCookie;

    /// <summary>Any signed-in person reaches it; the operation's decision point refuses one who is not an administrator, and the refusal is recorded like any other call.</summary>
    [Authorize(Policy = Policies.Viewer)]
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateInviteRequest request, CancellationToken cancellation)
    {
        var input = OperationActions.Input(("for_user_id", request.ForUserId), ("email", request.Email));
        var result = await OperationActions.RunAsync(pipeline, operations.CreateInvite, currentUser, input, cancellation);
        return result.Error is { } error ? OperationActions.Refused(error) : Ok(result.Value);
    }

    [Authorize(Policy = Policies.Viewer)]
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellation)
    {
        var result = await OperationActions.RunAsync(pipeline, operations.ListInvites, currentUser, OperationActions.Input(), cancellation);
        return result.Error is { } error ? OperationActions.Refused(error) : Ok(((InviteList)result.Value!).Invites);
    }

    /// <summary>Whether a code is worth showing a redemption screen for. Deliberately says only yes or
    /// no — "expired" and "already used" and "never existed" are one answer to somebody guessing. <c>emailAsked</c> says whether the redemption screen should ask for an address (the invitation carries none).</summary>
    [AllowAnonymous]
    [HttpGet("check")]
    public IActionResult Check([FromQuery] string code) =>
        invites.Find(code) is not { } invite
            ? NotFound(new { error = "This invitation is not valid. It may have been used already, or expired." + (authOptions.Product.SetupLinkCommandText is { } command ? $" If this was the setup link of a new install, make a new one with `{command}` on the machine it runs on." : "") })
            : Ok(new { valid = true, emailAsked = invite.Email is null && invite.UserId is null });

    /// <summary>Starts a passkey enrolment against an invite.</summary>
    [AllowAnonymous]
    [HttpPost("begin-registration")]
    public IActionResult BeginRegistration([FromBody] RedeemInviteRequest request)
    {
        if (!passkeys.Enabled)
            return BadRequest(new { error = "Passkeys are turned off on this deployment." });

        if (invites.Find(request.Code) is not { } invite)
            return NotFound(new { error = "This invitation is not valid." });

        var displayName = invite.UserId is { } existing
            ? users.Get(existing)?.DisplayName ?? request.DisplayName
            : request.DisplayName;

        if (string.IsNullOrWhiteSpace(displayName))
            return BadRequest(new { error = "A name is required." });

        var (_, state) = passkeys.BeginRegistration(invite.UserId ?? Guid.NewGuid().ToString("N"), displayName);

        // Held here (in the state, so any instance sharing it can finish the ceremony) and not in the
        // browser: a challenge the caller supplies is a challenge they can choose, and then the
        // response they send answers a question they asked themselves. The cookie names it only.
        StoreState(RegistrationStateCookie, state);
        return Json(state);
    }

    [AllowAnonymous]
    [HttpPost("complete-registration")]
    public async Task<IActionResult> CompleteRegistration(
        [FromQuery] string code,
        [FromQuery] string displayName,
        [FromQuery] string? email,
        CancellationToken cancellationToken)
    {
        if (await ReadBody<AuthenticatorAttestationRawResponse>(cancellationToken) is not { } response)
            return BadRequest(new { error = "The body is the browser's attestation, as JSON." });

        if (!passkeys.Enabled)
            return BadRequest(new { error = "Passkeys are turned off on this deployment." });

        if (TakeState(RegistrationStateCookie) is not { } state)
            return BadRequest(new { error = "This registration was not started here, or has expired. Try again." });

        if (invites.Find(code) is not { } invite)
            return NotFound(new { error = "This invitation is not valid." });

        string credentialId;
        string publicKey;
        try
        {
            (credentialId, publicKey) = await passkeys.CompleteRegistrationAsync(state, response, cancellationToken);
        }
        catch (Fido2VerificationException ex)
        {
            return BadRequest(new { error = $"The passkey could not be verified: {ex.Message}" });
        }

        UserRecord user;
        if (invite.UserId is { } existingId)
            user = users.Get(existingId)!;
        else if (invite.Email is { } invited)
        {
            try { user = users.CreateUser(displayName, invited, emailVerified: true); }
            catch (AccountConflictException ex) { return Conflict(new { error = ex.Message }); }
        }
        else if (invite.CreatedByUserId is not null)
            return BadRequest(new { error = "This invitation was made without the person's email address, which every new account needs now. Ask an administrator for a new one." });
        else
            // the first-run invitation: nobody made it, so nobody vouched for an address; what is typed is kept, and never matched on
            user = users.CreateUser(displayName, string.IsNullOrWhiteSpace(email) ? null : email);

        // Redeemed *after* the user exists and before the credential is added, so a race that loses
        // here leaves an account with no passkey rather than an invitation somebody can use twice.
        if (!invites.Redeem(invite.Id, user.Id))
            return Conflict(new { error = "This invitation has already been used." });

        users.AddCredential(user.Id, CredentialMethods.Passkey, credentialId, publicKey, label: "Passkey");
        foreach (var redemption in redemptions) redemption.Redeemed(invite, user);

        // The bootstrap invite exists only while there is no way in. There is now — and the file
        // BootstrapInvite wrote for it goes too, rather than waiting for the next restart to notice.
        invites.DeleteBootstrapInvites();
        TryDeleteFirstRunFile();

        Response.Cookies.Delete(RegistrationStateCookie);
        IssueSession(user);

        return Ok(new AuthStatus(true, user.Id, user.DisplayName, AuthStatus.RoleOf(RolesOf(user.Id)), ["passkey"]));
    }

    private Trust.ServerRole RolesOf(string userId) => roles.FirstOrDefault()?.RolesOf(userId) ?? Trust.ServerRole.None;

    [AllowAnonymous]
    [HttpPost("~/api/auth/passkey/begin")]
    public IActionResult BeginAssertion()
    {
        if (!passkeys.Enabled)
            return BadRequest(new { error = "Passkeys are turned off on this deployment." });

        var (_, state) = passkeys.BeginAssertion();
        StoreState(AssertionStateCookie, state);
        return Json(state);
    }

    [AllowAnonymous]
    [HttpPost("~/api/auth/passkey/complete")]
    public async Task<IActionResult> CompleteAssertion(CancellationToken cancellationToken)
    {
        if (await ReadBody<AuthenticatorAssertionRawResponse>(cancellationToken) is not { } response)
            return BadRequest(new { error = "The body is the browser's assertion, as JSON." });

        if (!passkeys.Enabled)
            return BadRequest(new { error = "Passkeys are turned off on this deployment." });

        // Taken, so it answers one assertion: a response captured once cannot be sent again, with this
        // challenge or any other the caller writes into a cookie.
        if (TakeState(AssertionStateCookie) is not { } state)
            return BadRequest(new { error = "This sign-in was not started here, or has expired. Try again." });

        var user = await passkeys.CompleteAssertionAsync(state, response, cancellationToken);
        if (user is null)
            return Unauthorized(new { error = "That passkey is not registered here, or did not verify." });

        Response.Cookies.Delete(AssertionStateCookie);
        IssueSession(user);

        return Ok(new AuthStatus(true, user.Id, user.DisplayName, AuthStatus.RoleOf(RolesOf(user.Id)), ["passkey"]));
    }

    /// <summary>
    /// The options the browser needs are the JSON the passkey library itself wrote (<c>state</c>): its enums are spelt the way WebAuthn spells them (<c>public-key</c>, <c>none</c>), which a host-wide
    /// <c>JsonStringEnumConverter</c> would override with the C# names. What the browser sends back is read with the library's own converters for the same reason.
    /// </summary>
    private ContentResult Json(string json) => Content(json, "application/json");

    private static readonly JsonSerializerOptions BodyOptions = new(JsonSerializerDefaults.Web);

    private async Task<T?> ReadBody<T>(CancellationToken cancellationToken) where T : class
    {
        try { return await JsonSerializer.DeserializeAsync<T>(Request.Body, BodyOptions, cancellationToken); }
        catch (JsonException) { return null; }
    }

    /// <summary>Keeps a ceremony's state on the server, once, and gives the browser a cookie that names it.</summary>
    private void StoreState(string name, string state)
    {
        var handle = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var expires = DateTimeOffset.UtcNow + CeremonyLifetime;
        held.Hold(name, handle, state, expires);
        Response.Cookies.Append(name, handle, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Secure = Request.IsHttps,
            Expires = expires,
            Path = "/",
        });
    }

    /// <summary>The ceremony state the cookie names, removed so it serves once; null when there is none, it has expired, or it was used.</summary>
    private string? TakeState(string name) =>
        Request.Cookies[name] is { Length: > 0 } handle ? held.Take(name, handle) : null;

    private void IssueSession(UserRecord user)
    {
        var session = sessions.Create(user.Id);
        Response.Cookies.Append(authOptions.CookieName, session.Id, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Secure = Request.IsHttps,
            Expires = session.ExpiresAtUtc,
            Path = "/",
        });
    }

    /// <summary>Best effort, same reasoning as <see cref="BootstrapInvite"/>'s own write: a permissions
    /// problem here should never fail a registration that has already fully succeeded.</summary>
    private void TryDeleteFirstRunFile()
    {
        if (bootstrapLocation.FirstOrDefault() is not { } location) return;
        try
        {
            System.IO.File.Delete(Path.Combine(location.Directory, BootstrapInvite.FileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
