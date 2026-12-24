using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Sandbox;

/// <summary>
/// The launcher's folders and their owners. Under its root, <c>runs</c> holds one folder per open run and <c>shared</c> the folders runs may read.
/// <c>runs</c> lets callers pass through but not list or create anything (mode 0711), so a caller reaches only the run whose id the launcher gave
/// it, and cannot put a link where the launcher will bind a folder. A run's folder belongs to the caller's group with mode 2770: the caller (by its
/// group) and the sandbox account (which runs with the caller's group) read and write it, files made in it keep that group, and no other account
/// reaches it.
/// <para>On Windows, access lists do the same: the root and everything under it belong to the launcher's account, SYSTEM and the Administrators, with
/// nothing inherited from above, and a run's folder adds the caller's account (its SID, read from the named pipe) with the right to change what is
/// in it. <c>shared</c> adds the accounts the launcher serves with the right to read, as it is readable on Linux. A container reaches its folders
/// through a file server wslc starts as the launcher's account, so the run itself needs no entry.</para>
/// </summary>
public static partial class SandboxFolders
{
    private const UnixFileMode RunsMode = (UnixFileMode)0x1C9; // 0711
    private const UnixFileMode SharedMode = (UnixFileMode)0x1ED; // 0755
    private const UnixFileMode RunMode = (UnixFileMode)0x5F8; // 2770

    /// <summary>Makes the root, <c>runs</c> and <c>shared</c> when they are missing, and sets the mode of <c>runs</c> and <c>shared</c>.</summary>
    public static void Prepare(SandboxLauncherSettings settings)
    {
        Directory.CreateDirectory(settings.Root);
        Directory.CreateDirectory(settings.RunsFolder);
        Directory.CreateDirectory(settings.SharedFolder);
        if (OperatingSystem.IsWindows())
        {
            Restrict(settings.Root, null);
            AllowReading(settings.SharedFolder, settings.ServedSids);
            return;
        }
        File.SetUnixFileMode(settings.RunsFolder, RunsMode);
        File.SetUnixFileMode(settings.SharedFolder, SharedMode);
    }

    /// <summary>Makes a run's folder for the caller: for its group on Linux, for its account on Windows.</summary>
    public static void CreateRunFolder(string folder, SandboxCaller caller)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
            try
            {
                Restrict(folder, caller.Sid is { } sid ? new SecurityIdentifier(sid) : null);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or ArgumentException or InvalidOperationException)
            {
                Directory.Delete(folder);
                throw new IOException($"The launcher could not give the run's folder {folder} to the account {caller}: {e.Message}", e);
            }
            return;
        }
        CreateRunFolder(folder, caller.Gid);
    }

    /// <summary>Makes a run's folder for the caller's group <paramref name="callerGid"/>.</summary>
    public static void CreateRunFolder(string folder, int callerGid)
    {
        if (OperatingSystem.IsWindows())
        {
            CreateRunFolder(folder, SandboxCaller.Self());
            return;
        }
        Directory.CreateDirectory(folder, (UnixFileMode)0x1C0); // 0700 until its group is set
        if (Chown(folder, -1, callerGid) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            Directory.Delete(folder);
            throw new IOException($"The launcher could not give the run's folder {folder} to the group {callerGid} (errno {error}).");
        }
        File.SetUnixFileMode(folder, RunMode);
    }

    /// <summary>Deletes a run's folder and everything in it; a folder that cannot be deleted is logged, and the launcher's next start removes it.</summary>
    public static void Delete(string folder, ILogger log)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            else if (File.Exists(folder)) File.Delete(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // recovery: the launcher's next start removes it
            log.LogWarning(e, "The sandbox launcher could not delete the run folder {Folder}; its next start removes it.", folder);
        }
    }

    /// <summary>Gives a file or folder to a group, keeping its owner; false when the system refuses.</summary>
    public static bool SetGroup(string path, int gid) => OperatingSystem.IsWindows() || Chown(path, -1, gid) == 0;

    /// <summary>This process's effective group, the caller's group when the launcher runs a request in its own process.</summary>
    public static int OwnGid() => OperatingSystem.IsWindows() ? -1 : (int)GetEffectiveGid();

    [LibraryImport("libc", EntryPoint = "chown", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Chown(string path, int owner, int group);

    /// <summary>What an entry is, read without following a link: a regular file, a folder, or anything else.</summary>
    public enum EntryKind
    {
        File,
        Folder,
        Other,
    }

    /// <summary>The entry's kind and whether any execute bit is set, read with <c>statx</c> without following a link.</summary>
    public static (EntryKind Kind, bool Executable) Stat(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            // a link, a junction or any other reparse point is neither a plain file nor a folder
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0) return (EntryKind.Other, false);
            return ((attributes & FileAttributes.Directory) != 0 ? EntryKind.Folder : EntryKind.File, false);
        }
        // struct statx: stx_mode (u16) at offset 28; the struct is the same on every architecture
        Span<byte> buffer = stackalloc byte[256];
        if (Statx(-100 /* AT_FDCWD */, path, 0x100 /* AT_SYMLINK_NOFOLLOW */, 0x3 /* STATX_TYPE | STATX_MODE */, ref buffer[0]) != 0)
            throw new IOException($"The launcher could not read {path} (errno {Marshal.GetLastPInvokeError()}).");
        var mode = BitConverter.ToUInt16(buffer[28..30]);
        var kind = (mode & 0xF000) switch { 0x8000 => EntryKind.File, 0x4000 => EntryKind.Folder, _ => EntryKind.Other };
        return (kind, (mode & 0x49) != 0);
    }

    /// <summary>
    /// Makes an entry the launcher's own, without following a link: its owner and group become the launcher's, and its mode
    /// <paramref name="mode"/>, so the account that made it can no longer change it or what it holds.
    /// </summary>
    public static void TakeOver(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            if (Stat(path).Kind == EntryKind.Other) throw new IOException($"{path} is not a file or a folder.");
            Restrict(path, null);
            return;
        }
        if (Stat(path).Kind == EntryKind.Other) throw new IOException($"{path} is not a file or a folder.");
        if (Lchown(path, (int)GetEffectiveUid(), (int)GetEffectiveGid()) != 0)
            throw new IOException($"The launcher could not take {path} over (errno {Marshal.GetLastPInvokeError()}).");
        File.SetUnixFileMode(path, mode);
    }

    /// <summary>
    /// Gives a file or folder an access list of its own on Windows, with nothing inherited from above: full control for the launcher's account,
    /// SYSTEM and the Administrators, and the right to change what is in it for <paramref name="caller"/> when one is named. The launcher's
    /// account becomes the owner, so an account that made the entry can no longer change its access list.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void Restrict(string path, SecurityIdentifier? caller)
    {
        var self = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("The launcher's account has no SID.");
        var folder = Directory.Exists(path);
        var inherit = folder ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit : InheritanceFlags.None;
        FileSystemSecurity security = folder ? new DirectorySecurity() : new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(self);
        foreach (var sid in new[] { self, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) }.Distinct())
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        if (caller is not null && caller != self)
            security.AddAccessRule(new FileSystemAccessRule(caller, FileSystemRights.Modify | FileSystemRights.Synchronize, inherit, PropagationFlags.None, AccessControlType.Allow));
        if (security is DirectorySecurity d) new DirectoryInfo(path).SetAccessControl(d);
        else new FileInfo(path).SetAccessControl((FileSecurity)security);
    }

    /// <summary>
    /// Lets the accounts the launcher serves read <paramref name="folder"/> and what is put in it later, as <c>shared</c> is readable on Linux (mode
    /// 0755): a caller checks a folder it shared against the files it made it from, and reads nothing it could change, since the launcher's
    /// account owns every entry.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void AllowReading(string folder, IEnumerable<string> sids)
    {
        var info = new DirectoryInfo(folder);
        var security = info.GetAccessControl();
        foreach (var sid in sids)
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Statx(int directory, string path, int flags, uint mask, ref byte buffer);

    [LibraryImport("libc", EntryPoint = "lchown", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Lchown(string path, int owner, int group);

    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint GetEffectiveUid();

    [LibraryImport("libc", EntryPoint = "getegid")]
    private static partial uint GetEffectiveGid();
}
