using System.Runtime.Versioning;
using System.Security.Claims;
using System.Security.Principal;
using DbDataKit.Kerberos;
using DbDataKit.State;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Identity;

/// <summary>
/// Signing in at the home through a Microsoft Entra ID tenant (plan 20 O06b): the home is a confidential OpenID Connect client of the tenant. Register an app in the tenant with the redirect URI
/// <c>&lt;home&gt;/identity/upstream/entra/callback</c> and the <c>groups</c> claim in its id token.
/// </summary>
/// <param name="Authority">The tenant's issuer, exactly as its discovery document gives it: <c>https://login.microsoftonline.com/&lt;tenant id&gt;/v2.0</c> (the tenant's id, not its domain name, since the id is what the tokens name).</param>
/// <param name="ClientId">The id of the app registered in the tenant for the home.</param>
/// <param name="ClientSecret">That app's client secret.</param>
/// <param name="TrustEmail">Whether the tenant's <c>email</c> claim says whose an address is, so it finds the account that holds it (plan 13a U16). Only for a tenant whose addresses its own administrators set.</param>
/// <param name="Label">The button on the home's sign-in page.</param>
/// <param name="Http">The client the home reaches the tenant with; null: a plain one.</param>
public sealed record EntraUpstream(string Authority, string ClientId, string? ClientSecret, bool TrustEmail = false, string Label = "Sign in with Microsoft Entra ID", Func<HttpClient>? Http = null)
{
    /// <summary>Reads the client secret at each sign-in, in place of <see cref="ClientSecret"/> (<see cref="OpenIdClientOptions.ReadClientSecret"/>).</summary>
    public Func<string?>? ReadClientSecret { get; init; }
}

/// <summary>
/// Signing in at the home with the person's Windows account (Negotiate: Kerberos, or NTLM on a Windows host; on Linux, Kerberos only, with
/// <see cref="Linux"/>; or at the host service's Windows front, with <see cref="Front"/>). The account's SID is the credential, its user principal
/// name the account key, and its groups (SIDs and their <c>DOMAIN\group</c> names) are what the home's Windows group mappings match.
/// </summary>
/// <param name="Label">The button on the home's sign-in page.</param>
/// <param name="Linux">On Linux: the Kerberos account whose keytab accepts people's tickets, and the directory their groups are read from. Required there, unless <paramref name="Front"/>.</param>
/// <param name="Front">
/// The person signs in at the host service's Windows front, which forwards the account in its signed header: the home takes the account the header
/// names and asks the front for a Windows sign-in when it names none. A request that did not come through the front is refused.
/// Design: docs/host-service.md#the-windows-front
/// </param>
public sealed record WindowsUpstream(string Label = "Sign in with Windows", WindowsSignInOnLinux? Linux = null, bool Front = false);

/// <summary>
/// A person's Windows account as a sign-in found it: the negotiated identity on Windows, the directory's entry on Linux, and (with the Windows front)
/// the identity the front signed. Each becomes the same home user.
/// </summary>
/// <param name="Sid">The account's SID: the credential that finds the home's user.</param>
/// <param name="Name">The account's name, <c>DOMAIN\name</c>.</param>
/// <param name="Upn">Its user principal name, which the domain issued, so it is trusted as the person's address.</param>
/// <param name="Groups">Its groups: SIDs and <c>DOMAIN\group</c> names.</param>
public sealed record WindowsAccount(string Sid, string? Name, string? Upn, IReadOnlyList<string> Groups)
{
    /// <summary>The account as an external identity of the source <see cref="ExternalSources.Windows"/>; a UPN that is not an address is left out.</summary>
    public ExternalIdentity ToExternal()
    {
        var upn = AccountKey.Normalize(Upn) is null ? null : Upn;
        return new ExternalIdentity(ExternalSources.Windows, Sid, Name, upn, upn is not null, [.. Groups.Distinct(StringComparer.OrdinalIgnoreCase)]);
    }
}

/// <summary>The home's endpoints for the upstream sign-ins, and turning what each one says into the home's user (<see cref="ExternalSignIns"/>) and a session at the home.</summary>
public static class UpstreamSignIn
{
    /// <summary>Starts an Entra sign-in: the browser is sent to the tenant. <c>returnUrl</c> (an address under <c>/identity/</c>) is where it ends up.</summary>
    public const string EntraPath = "/identity/upstream/entra";

    /// <summary>Where the tenant sends the browser back: the redirect URI to register in the tenant (under the home's public address).</summary>
    public const string EntraCallbackPath = "/identity/upstream/entra/callback";

    /// <summary>Negotiates the person's Windows account and signs them in. A browser navigates here (the button), so it is a GET.</summary>
    public const string WindowsPath = "/identity/upstream/windows";

    /// <summary>The Entra client of the home, which remembers the sign-ins it has started in the state until the browser comes back.</summary>
    internal sealed class EntraClient(OpenIdClient client)
    {
        public OpenIdClient Client { get; } = client;
    }

    internal static void Register(IServiceCollection services, IdentityHomeOptions options)
    {
        services.AddSingleton(sp => new ExternalSignIns(sp.GetRequiredService<IUserAccounts>(), sp.GetRequiredService<HomeDirectory>()));
        if (options.Entra is { } entra)
        {
            var redirect = options.EndpointBase + EntraCallbackPath["/identity".Length..];
            // the attempts are in the state, so the tenant may send the browser back to any instance of the home's group
            services.AddSingleton(sp => new EntraClient(new OpenIdClient(new OpenIdClientOptions(entra.Authority, entra.ClientId, entra.ClientSecret, redirect) { ReadClientSecret = entra.ReadClientSecret }, entra.Http?.Invoke() ?? new HttpClient(),
                sp.GetService<TimeProvider>(), new StateOpenIdAttempts(sp.GetRequiredService<IOneTimeValues>(), "upstream:entra"))));
        }
    }

    internal static void Map(WebApplication app, RouteGroupBuilder open, IdentityHomeOptions options)
    {
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataKit.Identity.Upstream");
        if (options.Entra is { } entra)
        {
            var client = app.Services.GetRequiredService<EntraClient>().Client;
            open.MapGet(EntraPath, async (HttpContext context, string? returnUrl) =>
            {
                try { return Results.Redirect((await client.BeginAsync(SafeReturn(returnUrl, options), context.RequestAborted)).AbsoluteUri); }
                catch (OpenIdClientException ex) { return Refused(options, log, $"Microsoft Entra ID could not be reached: {ex.Message}"); }
            });
            open.MapGet(EntraCallbackPath, async (HttpContext context, string? state, string? code, string? error, string? error_description) =>
            {
                HomeSignIn signedIn;
                try { signedIn = await client.CompleteAsync(state, code, error, context.RequestAborted); }
                catch (OpenIdClientException ex) { return Refused(options, log, ex.SecretUnread ? ex.Message : $"Microsoft Entra ID did not sign you in. {ex.Message}"); }
                if (signedIn.Identity.GroupsOmitted)
                    log.LogWarning("{Name} signed in through Microsoft Entra ID with a token that lists no groups because the person is in too many (group overage), so no Entra group gives them a role. Limit the groups the app registration sends (groupMembershipClaims).", signedIn.Identity.Name ?? signedIn.Identity.UserId);
                return Finish(context, options, log, ExternalSignIns.FromOpenId(ExternalSources.Entra, signedIn.Identity, entra.TrustEmail), SafeReturn(signedIn.ReturnUrl, options));
            });
        }
        if (options.Windows is { Front: true })
        {
            app.MapGet(WindowsPath, (HttpContext context, string? returnUrl) => SignInAtFront(context, options, log, returnUrl)).AllowAnonymous();
        }
        else if (options.Windows is { Linux: { } linux })
        {
            // the browser's token was read before the Negotiate handler took it (UseWindowsTokenCheck)
            app.MapGet(WindowsPath, (HttpContext context, string? returnUrl) => SignInOnLinuxAsync(context, options, log, linux, returnUrl)).AllowAnonymous();
        }
        else if (options.Windows is not null)
        {
            // not in the open group: its policy is the one that runs Negotiate, and an open group's AllowAnonymous would skip it
            app.MapGet(WindowsPath, (HttpContext context, string? returnUrl) =>
                FromNegotiate(context.User) is { } identity
                    ? Finish(context, options, log, identity, SafeReturn(returnUrl, options))
                    : Refused(options, log, "Windows did not say who you are."))
                .RequireAuthorization(new AuthorizationPolicyBuilder(NegotiateDefaults.AuthenticationScheme).RequireAuthenticatedUser().Build());
        }
    }

    /// <summary>
    /// The Windows sign-in at the host service's Windows front: a request whose front header names the person signs them in; one the front forwarded
    /// with no account is answered with the front's challenge, which the front turns into its own Negotiate (the browser never sees the marker); and
    /// one that did not come through the front is refused, since only the front's header is believed.
    /// Design: docs/host-service.md#the-windows-front
    /// </summary>
    private static IResult SignInAtFront(HttpContext context, IdentityHomeOptions options, ILogger log, string? returnUrl)
    {
        if (context.Features.Get<DbDataKit.Secrets.Store.HostFrontRequest>() is not { } front)
            return Refused(options, log, "Windows sign-in here goes through the host service's Windows front, and this request did not come through it. Open the home at the address the front answers on.");
        if (front.Claims.Account is not { } account)
        {
            context.Response.Headers[DbDataKit.Secrets.Store.HostFrontHeader.ChallengeName] = DbDataKit.Secrets.Store.HostFrontHeader.ChallengeWindows;
            return Results.StatusCode(StatusCodes.Status401Unauthorized);
        }
        return Finish(context, options, log, new WindowsAccount(account.Sid, account.Name, account.Upn, account.Groups).ToExternal(), SafeReturn(returnUrl, options));
    }

    /// <summary>
    /// The Windows sign-in on Linux, first half: the browser's token is read before the Negotiate handler accepts it (the handler takes every
    /// Negotiate header in the authentication middleware, so this runs before that): an NTLM token or an arcfour-hmac ticket is refused saying what to
    /// change, and so is every sign-in while the account is not ready. Call before <c>UseAuthentication</c>.
    /// Design: docs/kerberos.md#windows-sign-in-on-linux
    /// </summary>
    internal static void UseWindowsTokenCheck(WebApplication app, IdentityHomeOptions options)
    {
        if (options.Windows is not { Linux: { } linux }) return;
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataKit.Identity.Upstream");
        app.Use(async (context, next) =>
        {
            var header = context.Request.Headers.Authorization.ToString();
            if (!context.Request.Path.Equals(WindowsPath, StringComparison.OrdinalIgnoreCase) || !header.StartsWith("Negotiate ", StringComparison.OrdinalIgnoreCase))
            {
                await next(context);
                return;
            }
            if (await TokenProblemAsync(context, options, linux, header) is { } problem) await Refused(options, log, problem).ExecuteAsync(context);
            else await next(context);
        });
    }

    private static async Task<string?> TokenProblemAsync(HttpContext context, IdentityHomeOptions options, WindowsSignInOnLinux linux, string header)
    {
        if (await linux.ProblemAsync(options.PublicUrl.Host, context.RequestAborted) is { } problem) return problem;
        byte[] token;
        try { token = Convert.FromBase64String(header["Negotiate ".Length..].Trim()); }
        catch (FormatException) { return "The browser's Negotiate token is not base64."; }
        return linux.Refuse(NegotiateTokens.Inspect(token));
    }

    /// <summary>
    /// The Windows sign-in on Linux, second half: the token was read (<see cref="UseWindowsTokenCheck"/>) and accepted with the account's keytab;
    /// the person is found in the directory by the ticket's client name.
    /// Design: docs/kerberos.md#windows-sign-in-on-linux
    /// </summary>
    private static async Task<IResult> SignInOnLinuxAsync(HttpContext context, IdentityHomeOptions options, ILogger log, WindowsSignInOnLinux linux, string? returnUrl)
    {
        if (!context.Request.Headers.Authorization.ToString().StartsWith("Negotiate ", StringComparison.OrdinalIgnoreCase))
            return Results.Challenge(null, [NegotiateDefaults.AuthenticationScheme]);
        var result = await context.AuthenticateAsync(NegotiateDefaults.AuthenticationScheme);
        if (!result.Succeeded || result.Principal?.Identity is not { IsAuthenticated: true, Name: { Length: > 0 } principal })
            return Refused(options, log, "Windows did not say who you are." + (result.Failure is { } failure ? " " + failure.Message : ""));
        DomainAccount found;
        try { found = await linux.FindAsync(principal, context.RequestAborted); }
        catch (KerberosException ex) { return Refused(options, log, ex.Message); }
        return Finish(context, options, log, new WindowsAccount(found.Sid, found.Name, found.Upn, [.. found.GroupSids, .. found.GroupNames]).ToExternal(), SafeReturn(returnUrl, options));
    }

    /// <summary>
    /// What a negotiated account says about the person: the SID (else, on Linux, the Kerberos principal name) as the subject, the user principal name the domain issued as the address, and the groups. Null when the principal is
    /// not authenticated.
    /// </summary>
    public static ExternalIdentity? FromNegotiate(ClaimsPrincipal principal)
    {
        if (principal.Identity is not { IsAuthenticated: true } identity) return null;
        var subject = principal.FindFirst(ClaimTypes.PrimarySid)?.Value ?? identity.Name;
        if (string.IsNullOrWhiteSpace(subject)) return null;
        // the UPN is the domain's own claim in the ticket, nothing the browser sent, so it is trusted as the person's (as the console's Windows sign-in does); a name that is not an address is no key
        var groups = new List<string>();
        groups.AddRange(principal.FindAll(ClaimTypes.GroupSid).Select(c => c.Value));
        if (OperatingSystem.IsWindows()) groups.AddRange(NamesOf(principal.FindAll(ClaimTypes.GroupSid).Select(c => c.Value)));
        return new WindowsAccount(subject, identity.Name, principal.FindFirst(ClaimTypes.Upn)?.Value, groups).ToExternal();
    }

    /// <summary>The <c>DOMAIN\group</c> names of group SIDs, so a mapping may name a group either way; a SID the machine cannot name is left out.</summary>
    [SupportedOSPlatform("windows")]
    private static IEnumerable<string> NamesOf(IEnumerable<string> sids)
    {
        foreach (var sid in sids)
        {
            string? name;
            try { name = new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value; }
            catch (Exception ex) when (ex is IdentityNotMappedException or SystemException) { name = null; }
            if (name is not null) yield return name;
        }
    }

    /// <summary>The home's user for the person, a session at the home, and the browser back to the sign-in page, which goes on to where it was going (a navigation of the home's own, so its strict cookie goes along).</summary>
    private static IResult Finish(HttpContext context, IdentityHomeOptions options, ILogger log, ExternalIdentity identity, string? returnUrl)
    {
        UserRecord user;
        try { user = context.RequestServices.GetRequiredService<ExternalSignIns>().SignIn(identity); }
        catch (AccountConflictException ex) { return Refused(options, log, ex.Message); }
        if (!user.Enabled) return Refused(options, log, $"'{user.DisplayName}' is disabled at the identity home.");

        var auth = context.RequestServices.GetRequiredService<AuthOptions>();
        var session = context.RequestServices.GetRequiredService<ISessionStore>().Create(user.Id);
        context.Response.Cookies.Append(auth.CookieName, session.Id, new CookieOptions
        {
            HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = context.Request.IsHttps, Expires = session.ExpiresAtUtc, Path = "/",
        });
        log.LogInformation("{User} signed in at the identity home through {Source} from {Client}.", user.Id, identity.Source, context.Connection.RemoteIpAddress);
        return Results.Redirect(options.SignInUrl + (returnUrl is null ? "" : "?returnUrl=" + Uri.EscapeDataString(returnUrl)));
    }

    /// <summary>
    /// The Negotiate handler could not accept the browser's token (a ticket for another SPN, a key the keytab does not hold): the sign-in page
    /// saying so, in place of the error page the handler would give.
    /// </summary>
    internal static NegotiateEvents RefuseFailedNegotiation(IdentityHomeOptions options) => new()
    {
        OnAuthenticationFailed = async failed =>
        {
            failed.HandleResponse();
            var log = failed.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataKit.Identity.Upstream");
            log.LogWarning(failed.Exception, "The identity home could not accept a browser's Negotiate token.");
            await Refused(options, log, $"Windows sign-in failed: the home could not accept your browser's ticket ({failed.Exception.Message}). "
                + "Check that the address you opened is the one the home's account has an SPN for.").ExecuteAsync(failed.HttpContext);
        },
    };

    /// <summary>The sign-in page again, saying why; nobody is signed in.</summary>
    private static IResult Refused(IdentityHomeOptions options, ILogger log, string message)
    {
        log.LogWarning("An upstream sign-in at the identity home was refused: {Message}", message);
        return Results.Content(IdentityHomePages.SignIn(options, message), "text/html; charset=utf-8", statusCode: StatusCodes.Status403Forbidden);
    }

    /// <summary>Only an address under <c>/identity/</c> of the home is returned to (the provider's authorize request); anything else is dropped.</summary>
    internal static string? SafeReturn(string? returnUrl, IdentityHomeOptions options) =>
        returnUrl is { Length: > 0 } r && r.StartsWith(options.ProviderPrefix + "/", StringComparison.Ordinal) && !r.StartsWith("//", StringComparison.Ordinal) && !r.Contains('\\') ? r : null;
}
