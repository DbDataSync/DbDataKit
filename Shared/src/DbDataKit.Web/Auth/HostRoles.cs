using System.Security.Claims;
using DbDataKit.Operations;
using DbDataKit.Web.Trust;

namespace DbDataKit.Web.Auth;

/// <summary>
/// What a signed-in person may do on the host that signed them in, in the one vocabulary of server roles (viewer, operator, author, approver, admin). A host that signs people in registers
/// one; the session handler puts the names on the principal as role claims, and the policies <see cref="Policies.Admin"/> and <see cref="Policies.Viewer"/> read them. A host with none
/// (the identity home's own sign-in) gives its sessions no role: they sign in to the home and manage their own tokens, and the home is administered through its operations.
/// The console's answer is the identity home's role assignments and group mappings in its app, and <c>admin</c> for its own break-glass administrators.
/// Design: Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in
/// </summary>
public interface IHostRoles
{
    /// <summary>The roles <paramref name="userId"/> holds here; <see cref="ServerRole.None"/> for someone who holds none, or whom this host does not know.</summary>
    ServerRole RolesOf(string userId);
}

/// <summary>The roles of a principal: the names its role claims carry, and the claims that carry them.</summary>
public static class RoleClaims
{
    /// <summary>One role claim for each role <paramref name="roles"/> holds, with what it implies (an administrator is a viewer too), so a policy asks for one name.</summary>
    public static IEnumerable<Claim> For(ServerRole roles) => ServerRoles.Names(ServerRoles.Close(roles)).Select(name => new Claim(ClaimTypes.Role, name));

    /// <summary>The roles a principal's role claims name; a name that is not a server role adds nothing.</summary>
    public static ServerRole Of(ClaimsPrincipal? principal)
    {
        var held = ServerRole.None;
        foreach (var claim in principal?.FindAll(ClaimTypes.Role) ?? [])
            if (ServerRoles.TryParse([claim.Value], out var one)) held |= one;
        return ServerRoles.Close(held);
    }

    /// <summary>Whether the principal holds <c>admin</c> here.</summary>
    public static bool IsAdmin(ClaimsPrincipal? principal) => principal?.IsInRole(OperationRoles.Admin) == true;
}
