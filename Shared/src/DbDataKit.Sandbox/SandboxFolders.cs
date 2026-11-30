using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Sandbox;

/// <summary>
/// The launcher's folders and their owners. Under its root, <c>runs</c> holds one folder per open run and <c>shared</c> the folders runs may read.
/// <c>runs</c> lets callers pass through but not list or create anything (mode 0711), so a caller reaches only the run whose id the launcher gave
/// it, and cannot put a link where the launcher will bind a folder. A run's folder belongs to the caller's group with mode 2770: the caller (by its
/// group) and the sandbox account (which runs with the caller's group) read and write it, files made in it keep that group, and no other account
/// reaches it.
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
        if (OperatingSystem.IsWindows()) return;
        File.SetUnixFileMode(settings.RunsFolder, RunsMode);
        File.SetUnixFileMode(settings.SharedFolder, SharedMode);
    }

    /// <summary>Makes a run's folder for the caller's group <paramref name="callerGid"/>.</summary>
    public static void CreateRunFolder(string folder, int callerGid)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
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
        if (OperatingSystem.IsWindows()) return (Directory.Exists(path) ? EntryKind.Folder : EntryKind.File, false);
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
        if (OperatingSystem.IsWindows()) return;
        if (Stat(path).Kind == EntryKind.Other) throw new IOException($"{path} is not a file or a folder.");
        if (Lchown(path, (int)GetEffectiveUid(), (int)GetEffectiveGid()) != 0)
            throw new IOException($"The launcher could not take {path} over (errno {Marshal.GetLastPInvokeError()}).");
        File.SetUnixFileMode(path, mode);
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
