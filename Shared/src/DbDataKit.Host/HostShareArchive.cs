using System.Formats.Tar;

namespace DbDataKit.Host;

/// <summary>
/// The check of a share's files on their way into the share's volume, the same rules the launcher applies when it seals a shared folder
/// (<c>SandboxShare</c>): a share holds only folders and regular files, never a link, a hard link, a device or a pipe, and no name outside the
/// share; its folders and executable files get mode 0755 and its other files 0644, whatever modes they came with. The service's archive is read
/// entry by entry and written again for <c>tar -x</c>, so only what passed the check reaches the volume.
/// Design: docs/host-service.md#sandboxed-runs
/// </summary>
internal static class HostShareArchive
{
    private const UnixFileMode Executable = (UnixFileMode)0x1ED; // 0755
    private const UnixFileMode Readable = (UnixFileMode)0x1A4;   // 0644
    private const UnixFileMode AnyExecute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    /// <summary>
    /// Copies the archive <paramref name="archive"/> to <paramref name="into"/> as long as each entry passes; null when the whole archive passed, else
    /// why the share is refused. What was copied before a refusal is written as a complete archive, so the reader of <paramref name="into"/> ends
    /// cleanly; the caller throws that copy away. What follows the archive's end blocks in <paramref name="archive"/> is left unread.
    /// </summary>
    public static async Task<string?> CopyAsync(Stream archive, Stream into, CancellationToken cancel)
    {
        await using var reader = new TarReader(archive, leaveOpen: true);
        await using var writer = new TarWriter(into, TarEntryFormat.Pax, leaveOpen: true);
        while (await reader.GetNextEntryAsync(copyData: false, cancel) is { } entry)
        {
            if (entry.EntryType == TarEntryType.GlobalExtendedAttributes) continue;
            var name = entry.Name.Replace('\\', '/');
            while (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
            name = name.TrimEnd('/');
            if (name is "" or ".") continue;
            if (name.StartsWith('/') || name.Split('/').Any(p => p is "" or "." or ".."))
                return $"The folder to share names '{entry.Name}', which is not a path inside it; a shared folder holds only its own files and folders.";
            switch (entry.EntryType)
            {
                case TarEntryType.Directory:
                    await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, name + "/") { Mode = Executable, ModificationTime = entry.ModificationTime }, cancel);
                    break;
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile:
                    var file = new PaxTarEntry(TarEntryType.RegularFile, name)
                    {
                        Mode = (entry.Mode & AnyExecute) != 0 ? Executable : Readable,
                        ModificationTime = entry.ModificationTime,
                        DataStream = entry.DataStream,
                    };
                    await writer.WriteEntryAsync(file, cancel);
                    break;
                default:
                    return $"The folder to share holds {name}, which is a link or not a file or a folder; a shared folder holds only files and folders.";
            }
        }
        return null;
    }
}
