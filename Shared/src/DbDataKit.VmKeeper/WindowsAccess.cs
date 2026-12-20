using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace DbDataKit.VmKeeper;

/// <summary>
/// The access list of the keeper's folder and of its key on Windows: the machine's administrators, who run the keeper (Hyper-V's API needs them), and
/// the system account, as which Hyper-V's management service opens the disks, with nothing inherited from the folder above. Hyper-V adds each VM's
/// own account to the disks it attaches.
/// Design: docs/vm-keeper.md#hyper-v-on-windows
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsAccess
{
    public static void RestrictToAdministrators(string path, bool folder)
    {
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        if (folder)
        {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.SetOwner(administrators);
            foreach (var account in new[] { administrators, system })
                security.AddAccessRule(new FileSystemAccessRule(account, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(path).SetAccessControl(security);
        }
        else
        {
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.SetOwner(administrators);
            foreach (var account in new[] { administrators, system })
                security.AddAccessRule(new FileSystemAccessRule(account, FileSystemRights.FullControl, AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(security);
        }
    }
}
