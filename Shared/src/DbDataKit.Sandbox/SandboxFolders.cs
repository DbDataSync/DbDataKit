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

    [LibraryImport("libc", EntryPoint = "getegid")]
    private static partial uint GetEffectiveGid();
}
