using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DbDataKit.Host;

/// <summary>
/// The checks of a service's host folder before the host mounts it at <c>/data</c>. The folder holds the service's settings, which people edit with
/// ordinary tools, so it must belong to the service's own account (the image's <c>USER</c>) and be closed to every other account; the folder that
/// holds it must belong to root, or to the account the host runs as, and be closed to writes from anyone else, so no other account can put another
/// folder in its place. A service in its container cannot judge what the host sees, so the host checks before every start.
/// Design: docs/host-service.md#the-host-folders
/// </summary>
[UnsupportedOSPlatform("windows")]
public static partial class HostFolders
{
    /// <summary>The mode the host gives a host folder it makes: the service's account alone.</summary>
    public const UnixFileMode FolderMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>
    /// Makes <paramref name="folder"/> for the account <paramref name="uid"/>:<paramref name="gid"/> with mode 0700 when it is missing, and the folder that
    /// holds it (mode 0755) when that is missing too. A folder that is there is left as it is; <see cref="Check"/> judges it.
    /// </summary>
    public static void Prepare(string folder, long uid, long gid)
    {
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder))!;
        if (!Directory.Exists(parent))
            Directory.CreateDirectory(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        if (Exists(folder)) return;
        Directory.CreateDirectory(folder, FolderMode);
        if (Chown(folder, (int)uid, (int)gid) != 0)
            throw new IOException($"The host could not give {folder} to the account {uid}:{gid} (errno {Marshal.GetLastPInvokeError()}).");
        File.SetUnixFileMode(folder, FolderMode);
    }

    /// <summary>
    /// What is wrong with <paramref name="folder"/> as the host folder of a service that runs as <paramref name="uid"/>, or null when nothing is: the
    /// message names the folder, what the host found, what it expects and the commands that fix it.
    /// </summary>
    public static string? Check(string folder, string service, long uid, long gid)
    {
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder))!;
        var fix = $"chown {uid}:{gid} {folder} && chmod 0700 {folder}";
        if (!Exists(parent)) return $"The folder {parent}, which holds the {service}'s host folder, is not there.";
        var above = Stat(parent);
        if (above.Kind != EntryKind.Folder) return $"{parent}, which holds the {service}'s host folder, is not a folder (a link is not taken).";
        if (above.Uid != 0 && above.Uid != OwnUid())
            return $"{parent}, which holds the {service}'s host folder, belongs to the account {above.Uid}; it must belong to root, so no other account can " +
                $"put another folder in place of {folder}. Fix: chown root {parent}";
        if ((above.Mode & 0x12) != 0)
            return $"{parent}, which holds the {service}'s host folder, has mode {Octal(above.Mode)}, which lets other accounts write in it; it must not. " +
                $"Fix: chmod go-w {parent}";
        if (!Exists(folder)) return $"The {service}'s host folder {folder} is not there.";
        var found = Stat(folder);
        if (found.Kind != EntryKind.Folder) return $"The {service}'s host folder {folder} is not a folder (a link is not taken). Make it a folder: mkdir {folder} && {fix}";
        if (found.Uid != uid)
            return $"The {service}'s host folder {folder} belongs to the account {found.Uid}, and the {service} runs as {uid} (its image's user), so it " +
                $"could not write its settings and logs there. Fix: {fix}";
        // group: no write; others: nothing
        if ((found.Mode & 0x17) != 0)
            return $"The {service}'s host folder {folder} has mode {Octal(found.Mode)}, which lets other accounts {((found.Mode & 0x12) != 0 ? "write in it" : "read it")}; " +
                $"it holds the {service}'s settings and must be closed to them. Fix: chmod 0700 {folder}";
        return null;
    }

    /// <summary>
    /// Writes <paramref name="content"/> as <paramref name="path"/> in a service's host folder, owned by the service's account
    /// <paramref name="uid"/>:<paramref name="gid"/> with mode 0600, replacing a file that is there. The folder belongs to the service, which could put a
    /// link in the host's way, so the host makes a new file of its own name (a link or a file already there fails), changes the owner of the file it
    /// opened rather than of a path, and renames it into place (a rename replaces a link and never follows it).
    /// </summary>
    public static void WriteOwnedFile(string path, ReadOnlySpan<byte> content, long uid, long gid)
    {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite };
        try
        {
            using (var stream = new FileStream(temp, options))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
                if (FileChown(stream.SafeFileHandle, (int)uid, (int)gid) != 0)
                    throw new IOException($"The host could not give {temp} to the account {uid}:{gid} (errno {Marshal.GetLastPInvokeError()}).");
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            // the error on its way out is the one to report; a temporary file left behind is only clutter
            try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>
    /// The text of <paramref name="path"/> in a service's host folder, or null when it is not there. The folder belongs to the service, which could put
    /// a link where the host reads, so the file is opened without following a link (a link fails) and without waiting on a pipe, and at most
    /// <paramref name="maxBytes"/> are read.
    /// </summary>
    /// <exception cref="IOException">The entry is a link, or reading it failed, or it is longer than <paramref name="maxBytes"/>.</exception>
    public static string? ReadServiceFile(string path, int maxBytes)
    {
        const int ReadOnly = 0, NonBlocking = 0x800, CloseOnExec = 0x80000;
        // O_NOFOLLOW differs between the architectures the host runs on
        var noFollow = RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.Arm ? 0x8000 : 0x20000;
        var descriptor = OpenFile(path, ReadOnly | NonBlocking | CloseOnExec | noFollow);
        if (descriptor < 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            if (errno == 2 /* ENOENT */) return null;
            throw new IOException(errno == 40 /* ELOOP */
                ? $"{path} is a link, and the host reads only a file of the service's own there."
                : $"The host could not read {path} (errno {errno}).");
        }
        using var handle = new Microsoft.Win32.SafeHandles.SafeFileHandle(descriptor, ownsHandle: true);
        using var stream = new FileStream(handle, FileAccess.Read, 1);
        var buffer = new byte[maxBytes + 1];
        var length = 0;
        int read;
        while (length < buffer.Length && (read = stream.Read(buffer, length, buffer.Length - length)) > 0) length += read;
        if (length > maxBytes) throw new IOException($"{path} is longer than the {maxBytes} bytes the host reads of it.");
        return System.Text.Encoding.UTF8.GetString(buffer, 0, length);
    }

    private static string Octal(int mode) => "0" + Convert.ToString(mode & 0xFFF, 8).PadLeft(3, '0');

    private static bool Exists(string path)
    {
        Span<byte> buffer = stackalloc byte[256];
        return Statx(-100, path, 0x100, 0x1, ref buffer[0]) == 0;
    }

    /// <summary>The kind of an entry, as <c>statx</c> reads it without following a link.</summary>
    public enum EntryKind
    {
        Folder,
        Other,
    }

    /// <summary>An entry's kind, owner, group and permission bits, read without following a link.</summary>
    public static (EntryKind Kind, long Uid, long Gid, int Mode) Stat(string path)
    {
        // struct statx: stx_uid (u32) at 20, stx_gid (u32) at 24, stx_mode (u16) at 28; the same on every architecture
        Span<byte> buffer = stackalloc byte[256];
        if (Statx(-100 /* AT_FDCWD */, path, 0x100 /* AT_SYMLINK_NOFOLLOW */, 0x1B /* TYPE | MODE | UID | GID */, ref buffer[0]) != 0)
            throw new IOException($"The host could not read {path} (errno {Marshal.GetLastPInvokeError()}).");
        var mode = BitConverter.ToUInt16(buffer[28..30]);
        return ((mode & 0xF000) == 0x4000 ? EntryKind.Folder : EntryKind.Other, BitConverter.ToUInt32(buffer[20..24]), BitConverter.ToUInt32(buffer[24..28]), mode & 0xFFF);
    }

    /// <summary>
    /// The account and group of an image's <c>USER</c> (<c>10103:10103</c>, or <c>10103</c> with the group of the same number), or null when the image
    /// names none, names root, or names an account by its name: the host runs a service only as a numbered account other than root, which it can
    /// compare with the owner of the host folder.
    /// </summary>
    public static (long Uid, long Gid)? ImageAccount(string user)
    {
        var parts = user.Split(':');
        if (parts.Length > 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var uid) || uid == 0) return null;
        if (parts.Length == 1) return (uid, uid);
        return long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var gid) ? (uid, gid) : null;
    }

    /// <summary>The account this process runs as.</summary>
    public static long OwnUid() => GetEffectiveUid();

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Statx(int directory, string path, int flags, uint mask, ref byte buffer);

    [LibraryImport("libc", EntryPoint = "chown", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Chown(string path, int owner, int group);

    [LibraryImport("libc", EntryPoint = "fchown", SetLastError = true)]
    private static partial int FileChown(Microsoft.Win32.SafeHandles.SafeFileHandle file, int owner, int group);

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenFile(string path, int flags);

    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint GetEffectiveUid();
}
