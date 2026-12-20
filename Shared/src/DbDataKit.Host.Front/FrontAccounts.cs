using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Claims;
using System.Security.Principal;
using DbDataKit.Secrets.Store;

namespace DbDataKit.Host.Front;

/// <summary>
/// The person HTTP.sys signed in, as the front's header names them: the account's SID, its <c>DOMAIN\name</c>, its user principal name (asked of
/// Windows as that person; a local account has none), and its groups, by SID and by the <c>DOMAIN\group</c> name Windows gives each one it can name.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class FrontAccounts
{
    /// <summary>The account of a principal HTTP.sys authenticated; null for a request that carried no Windows sign-in.</summary>
    public static FrontAccount? Of(ClaimsPrincipal principal)
    {
        if (principal.Identity is not WindowsIdentity { IsAuthenticated: true, User: { } sid } identity) return null;
        var sids = identity.Groups?.Select(g => g.Value).ToList() ?? [];
        var groups = new List<string>(sids);
        foreach (var group in sids)
        {
            try
            {
                groups.Add(new SecurityIdentifier(group).Translate(typeof(NTAccount)).Value);
            }
            catch (Exception e) when (e is IdentityNotMappedException or SystemException)
            {
                // a SID the machine cannot name is matched by its SID alone
            }
        }
        return new FrontAccount(sid.Value, identity.Name, UserPrincipalName(identity), groups);
    }

    [LibraryImport("secur32.dll", EntryPoint = "GetUserNameExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetUserNameEx(int nameFormat, [Out] char[] name, ref uint size);

    private const int NameUserPrincipal = 8;

    /// <summary>The person's user principal name, asked of Windows as that person; null for an account that has none.</summary>
    private static string? UserPrincipalName(WindowsIdentity identity)
    {
        try
        {
            return WindowsIdentity.RunImpersonated(identity.AccessToken, () =>
            {
                var name = new char[1024];
                var size = (uint)name.Length;
                return GetUserNameEx(NameUserPrincipal, name, ref size) ? new string(name, 0, (int)size) : null;
            });
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            return null;
        }
    }
}
