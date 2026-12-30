using DbDataKit.Identity;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Server;

/// <summary>
/// Sign-in through the identity home (<see cref="ConsoleHome"/>): the person is sent to the home, comes back with a code, and gets a console session as the person the home names. The console
/// keeps no password or passkey for them and no account, so the same person is the same user id here and in the audit of every server they reach.
/// Design: Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in
/// </summary>
public static class ConsoleFederation
{
    public const string SignInPath = "/api/identity/sign-in", CallbackPath = "/api/identity/callback", HomePath = "/api/identity/home";

    private const string NoHome = "This console has no identity home yet: it signs people in through the identity home of a Gateway that joins it, or of the one settings.yaml names as identity.home. Join a Gateway to it, or sign in with a passkey of this console.";

    public static IEndpointRouteBuilder MapFederation(this IEndpointRouteBuilder app)
    {
        // which home the console signs people in through, for the Users screen, which edits the home's people through the relay to its Gateway
        app.MapGet(HomePath, (ConsoleHome home) => home.Record is { } record
            ? Results.Json(new { server = record.Server, issuer = record.Issuer.AbsoluteUri, app = record.AppId })
            : Results.Json(new { error = NoHome }, statusCode: StatusCodes.Status404NotFound)).RequireAuthorization(DbDataKit.Web.Auth.Policies.Viewer);

        app.MapGet(SignInPath, async (HttpContext context, ConsoleHome home) =>
        {
            if (home.Client is not { } client) return Results.Text(NoHome, "text/plain", statusCode: StatusCodes.Status404NotFound);
            // Only a path of this console may be returned to: anything else would make this an open redirect.
            var returnUrl = context.Request.Query["returnUrl"].FirstOrDefault();
            if (returnUrl is not { Length: > 0 } || !returnUrl.StartsWith('/') || returnUrl.StartsWith("//") || returnUrl.Contains('\\')) returnUrl = "/";
            try { return Results.Redirect((await client.BeginAsync(returnUrl, context.RequestAborted)).AbsoluteUri); }
            catch (OpenIdClientException e) { return Results.Text(e.Message, "text/plain", statusCode: StatusCodes.Status502BadGateway); }
        }).AllowAnonymous();

        app.MapGet(CallbackPath, async (HttpContext context, ConsoleHome home, FederatedUsers federated, AuthOptions options) =>
        {
            if (home.Client is not { } client || home.Record is not { } record) return Results.Text(NoHome, "text/plain", statusCode: StatusCodes.Status404NotFound);
            var q = context.Request.Query;
            try
            {
                var (identity, returnUrl, grant) = await client.CompleteAsync(q["state"], q["code"], q["error"], context.RequestAborted);
                if (federated.SignIn(identity, record.AppId) is not { } user)
                    return Results.Text("You are signed in to the identity home, but it gives you no access to this console.", "text/plain", statusCode: StatusCodes.Status403Forbidden);
                var session = federated.Start(user.Id, grant);
                context.Response.Cookies.Append(options.CookieName, session.Id, new CookieOptions
                {
                    HttpOnly = true,
                    // Lax, not Strict: the browser arrives here from the identity home, and a Strict cookie set on that navigation is withheld from the page it redirects to.
                    SameSite = SameSiteMode.Lax,
                    Secure = context.Request.IsHttps,
                    Expires = session.ExpiresAtUtc,
                    Path = "/",
                });
                return Results.Redirect(returnUrl ?? "/");
            }
            catch (OpenIdClientException e) { return Results.Text(e.Message, "text/plain", statusCode: StatusCodes.Status400BadRequest); }
        }).AllowAnonymous();
        return app;
    }

    /// <summary>
    /// Before authentication: a request that carries a session from the home asks the home for the person's roles again when the last answer is older than the refresh interval. The sign-out request is left alone (it needs the session
    /// as it is). A session the home ended is gone by the time authentication looks for it.
    /// </summary>
    public static IApplicationBuilder UseFederationRefresh(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var options = context.RequestServices.GetRequiredService<AuthOptions>();
        if (context.Request.Cookies[options.CookieName] is { Length: > 0 } sessionId && !context.Request.Path.Equals("/api/auth/sign-out", StringComparison.OrdinalIgnoreCase)
            && context.RequestServices.GetRequiredService<ConsoleHome>() is { Client: { } client, Record: { } record })
            await context.RequestServices.GetRequiredService<FederatedUsers>().RefreshAsync(client, sessionId, context.RequestAborted, record.AppId);
        await next();
    });
}

/// <summary>Signing out of a console ends the person's session at the identity home too, when the session came from there: the browser is sent to the home's end-session endpoint (OpenID Connect RP-Initiated Logout), which brings it back.</summary>
public sealed class FederationSignOut(FederatedUsers federated, ConsoleHome home) : ISignOutHandler
{
    public Task<string?> SignedOutAsync(string sessionId, CancellationToken ct) => federated.SignOutAsync(home.Client, sessionId, ct);
}
