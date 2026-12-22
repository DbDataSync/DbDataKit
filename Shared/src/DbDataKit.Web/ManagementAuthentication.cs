using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DbDataKit.Web.Trust;

/// <summary>
/// Puts the token check in front of a server's management API (plan 13, W12): the caller's signed token, in the <see cref="TokenHeader"/> header, is validated by <see cref="ConsoleTokenValidator"/> for every request
/// under the protected prefix, and the result is kept on the request for the endpoint, which decides what the caller may do (<see cref="ManagementAuthorization"/>). Joining and the version header are outside the prefix,
/// because a server that has not joined yet has no certificate.
/// <para>
/// A refused request gets a 401 with no body: the caller is told it was refused, never why (the reason, <see cref="TokenResult.Detail"/>, goes to the server's log through <c>refused</c>).
/// </para>
/// </summary>
public static class ManagementAuthentication
{
    /// <summary>The header the token travels in; a header rather than a cookie, so it works through reverse proxies and cannot be sent by a web page on another site.</summary>
    public const string TokenHeader = "X-DbData-Token";

    /// <summary>The path every authenticated management call lives under.</summary>
    public const string ApiPrefix = "/api/";

    private const string ItemKey = "dbdata.management.token";

    /// <param name="app">The server's pipeline.</param>
    /// <param name="validator">The check of a token.</param>
    /// <param name="refused">Told why a token was refused, for the server's log.</param>
    /// <param name="prefix">The path the check covers.</param>
    /// <param name="development">The server runs with the development flag: a request that brings no token is the development administrator
    /// (<see cref="DevelopmentAdministrator.Token"/>); a token that is sent is still checked, and refused when it is not valid.</param>
    /// <param name="suite">Who may call, by the connection's suite certificate (<see cref="SuiteAccess"/>): the console's token only from the console,
    /// another peer's call in the areas the policy gives it. Null takes a valid token from any connection (a server's own local endpoint).</param>
    /// <param name="person">For a server that is the identity home: the person a call with no suite certificate and an <c>Authorization</c> header is
    /// made by (their personal access token, their roles here), or null when the header does not sign anyone in. A person's command line reaches the
    /// server this way, checking the server's certificate against the suite's root. Null: such a call is refused.</param>
    public static IApplicationBuilder UseManagementAuthentication(this IApplicationBuilder app, ConsoleTokenValidator validator, Action<TokenResult>? refused = null, string prefix = ApiPrefix,
        bool development = false, SuiteAccess? suite = null, Func<HttpContext, ValueTask<ValidatedToken?>>? person = null) =>
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments(prefix.TrimEnd('/'), StringComparison.Ordinal) && !context.Request.Path.Value!.StartsWith(prefix, StringComparison.Ordinal))
            {
                await next();
                return;
            }

            // the suite's root is public: a person's command line reads it before it trusts the server, and checks its fingerprint
            if (suite is not null && context.Request.Path.Equals(DbDataKit.Trust.SuiteRootPin.RootPath, StringComparison.Ordinal))
            {
                await next();
                return;
            }

            if (development && string.IsNullOrEmpty(context.Request.Headers[TokenHeader].FirstOrDefault()))
            {
                context.Items[ItemKey] = DevelopmentAdministrator.Token(DateTimeOffset.UtcNow);
                await next();
                return;
            }

            // a person's own command line: no certificate, their access token; the server checks it as the identity home
            if (person is not null && context.Connection.ClientCertificate is null && !string.IsNullOrEmpty(context.Request.Headers.Authorization.FirstOrDefault())
                && string.IsNullOrEmpty(context.Request.Headers[TokenHeader].FirstOrDefault()))
            {
                if (await person(context) is not { } signedIn)
                {
                    refused?.Invoke(TokenResult.Refused(TokenFailure.WrongCaller, "the access token does not sign anyone in here"));
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }
                context.Items[ItemKey] = signedIn;
                await next();
                return;
            }

            // the caller's certificate is checked before the token, so a token taken from the console cannot be spent from another connection
            if (suite?.Decide(context, !string.IsNullOrEmpty(context.Request.Headers[TokenHeader].FirstOrDefault())) is { } decided)
            {
                if (decided.Refused)
                {
                    refused?.Invoke(TokenResult.Refused(TokenFailure.WrongCaller, decided.Problem!));
                    context.Response.StatusCode = decided.Status;
                    // a peer refused by the policy is told why, so its link health names the rule it lacks; a caller with no certificate is told nothing
                    if (decided.Status == StatusCodes.Status403Forbidden) await context.Response.WriteAsJsonAsync(new { error = decided.Problem });
                    return;
                }
                if (decided.Peer is { } peer)
                {
                    context.Items[ItemKey] = peer;
                    await next();
                    return;
                }
            }

            var result = validator.Validate(context.Request.Headers[TokenHeader].FirstOrDefault());
            if (!result.Ok)
            {
                refused?.Invoke(result);
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            context.Items[ItemKey] = result.Token;
            await next();
        });

    /// <summary>The caller's validated token, or null when the request is not under the protected prefix or not authenticated.</summary>
    public static ValidatedToken? ManagementTokenOrNull(this HttpContext context) => context.Items.TryGetValue(ItemKey, out var token) ? token as ValidatedToken : null;

    /// <summary>The caller's validated token. Only for a request under the protected prefix, where the middleware has run; throws otherwise, because an endpoint outside it has no caller to ask about.</summary>
    public static ValidatedToken ManagementToken(this HttpContext context) =>
        context.Items.TryGetValue(ItemKey, out var token) && token is ValidatedToken validated
            ? validated
            : throw new InvalidOperationException("This request was not authenticated: map the endpoint under the management API prefix and call UseManagementAuthentication.");
}
