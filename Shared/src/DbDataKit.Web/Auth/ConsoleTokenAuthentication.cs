using System.Security.Claims;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Authentication;

namespace DbDataKit.Web.Auth;

/// <summary>
/// A console's token as a principal: the one rule the session handler (a host that signs people in) and a host that has no sign-in of its own (DbDataSync, plan 13a X06) share.
/// </summary>
public static class ConsoleTokenAuthentication
{
    /// <summary>
    /// The roles the token holds here (the lower of the person's and the console's ceiling), with what each implies, as role claims. A token that holds no role that reads is not a way in. The
    /// reason a token is refused is not given to the caller.
    /// </summary>
    public static AuthenticateResult Authenticate(TokenResult result, AuthProduct product, string scheme)
    {
        if (!result.Ok) return AuthenticateResult.Fail("The token is not valid.");
        var held = ManagementAuthorization.Effective(result.Token!);
        if (!ServerRoles.Allows(held, ServerRole.Viewer)) return AuthenticateResult.Fail("The token holds no role here.");

        var token = result.Token!;
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, token.SubjectId),
            new(product.UserIdClaim, token.SubjectId),
            new(ClaimTypes.Name, string.IsNullOrWhiteSpace(token.SubjectName) ? token.SubjectId : token.SubjectName),
        };
        claims.AddRange(RoleClaims.For(held));
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, scheme)), scheme));
    }
}
