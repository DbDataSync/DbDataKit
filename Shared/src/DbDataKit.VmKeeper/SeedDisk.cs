using System.Formats.Tar;
using System.IO.Compression;

namespace DbDataKit.VmKeeper;

/// <summary>
/// The seed disk: a tar archive the keeper writes and attaches read only, which the guest reads as a disk with <c>tar</c>
/// (<see cref="Ignition.SeedScriptText"/>). It carries, in this order: <c>version</c> (the release's version, first, so the guest reads it without
/// reading the rest), <c>program/</c> (the host's release zip unpacked, with the files of the release beside it in <c>program/release/</c>),
/// <c>host.yaml</c> (the first settings, when given) and <c>images/*.tar</c> (images to load, when given). A disk needs whole sectors, so the archive is
/// padded with zeros to a whole MiB, which tar reads as the end of the archive.
/// Design: docs/vm-keeper.md#the-seed-disk
/// </summary>
public static class SeedDisk
{
    private const int Padding = 1 << 20;

    /// <summary>
    /// Writes the seed disk <paramref name="path"/> from the host's release zip <paramref name="releaseZip"/> of release <paramref name="version"/>, the
    /// release's files <paramref name="releaseFiles"/> (<c>images.json</c>, <c>SHA256SUMS</c>, <c>release.sigstore.json</c>), the first settings
    /// <paramref name="hostSettings"/> and the image archives <paramref name="imageArchives"/>.
    /// </summary>
    public static void Write(string path, string version, string releaseZip, IReadOnlyList<string> releaseFiles, string? hostSettings, IReadOnlyList<string> imageArchives)
    {
        if (string.IsNullOrWhiteSpace(version) || version.Any(c => char.IsWhiteSpace(c) || c == '/'))
            throw new VmKeeperException($"'{version}' is not a release version.");
        foreach (var file in releaseFiles.Append(releaseZip).Concat(imageArchives).Concat(hostSettings is null ? [] : [hostSettings]))
            if (!File.Exists(file)) throw new VmKeeperException($"{file} is not there.");
        var names = imageArchives.Select(Path.GetFileName).ToList();
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Count) throw new VmKeeperException("Two image archives have the same file name.");

        var partial = path + ".writing";
        using (var stream = File.Create(partial))
        {
            using (var tar = new TarWriter(stream, TarEntryFormat.Pax, leaveOpen: true))
            {
                AddText(tar, "version", version + "\n");
                AddFolder(tar, "program");
                var program = false;
                using (var zip = ZipFile.OpenRead(releaseZip))
                {
                    foreach (var entry in zip.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal))
                    {
                        var name = entry.FullName.Replace('\\', '/');
                        if (name.StartsWith('/') || name.Split('/').Contains(".."))
                            throw new VmKeeperException($"{releaseZip} holds {entry.FullName}, a name outside the release's folder.");
                        if (name.EndsWith('/'))
                        {
                            AddFolder(tar, "program/" + name.TrimEnd('/'));
                            continue;
                        }
                        program |= name == GuestLayout.ProgramFile;
                        // the zip keeps each file's Unix mode in the high half of its external attributes; a file without one is a plain file
                        var unixMode = (entry.ExternalAttributes >> 16) & 0x1FF;
                        var mode = name == GuestLayout.ProgramFile ? 0x1ED : unixMode != 0 ? unixMode : 0x1A4;
                        using var content = entry.Open();
                        AddFile(tar, "program/" + name, content, entry.Length, mode);
                    }
                }
                if (!program) throw new VmKeeperException($"{releaseZip} is not the host service's release: it has no program dbdatakit.");
                AddFolder(tar, "program/release");
                foreach (var file in releaseFiles)
                {
                    using var content = File.OpenRead(file);
                    AddFile(tar, "program/release/" + Path.GetFileName(file), content, content.Length, 0x1A4);
                }
                if (hostSettings is not null)
                {
                    using var content = File.OpenRead(hostSettings);
                    AddFile(tar, "host.yaml", content, content.Length, 0x1A4);
                }
                if (imageArchives.Count > 0) AddFolder(tar, "images");
                foreach (var archive in imageArchives)
                {
                    using var content = File.OpenRead(archive);
                    AddFile(tar, "images/" + Path.GetFileName(archive), content, content.Length, 0x1A4);
                }
            }
            var pad = (Padding - stream.Length % Padding) % Padding;
            stream.Write(new byte[pad]);
        }
        File.Move(partial, path, overwrite: true);
    }

    private static void AddText(TarWriter tar, string name, string text)
    {
        using var content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
        AddFile(tar, name, content, content.Length, 0x1A4);
    }

    private static void AddFolder(TarWriter tar, string name) =>
        tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, name) { Mode = (UnixFileMode)0x1ED, ModificationTime = DateTimeOffset.UnixEpoch });

    private static void AddFile(TarWriter tar, string name, Stream content, long length, int mode)
    {
        // a zip entry's stream does not seek, and TarWriter needs the length up front: copy one that does not into a buffer of that length
        Stream data = content;
        if (!content.CanSeek)
        {
            var buffer = new MemoryStream(checked((int)length));
            content.CopyTo(buffer);
            buffer.Position = 0;
            data = buffer;
        }
        tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { Mode = (UnixFileMode)mode, ModificationTime = DateTimeOffset.UnixEpoch, DataStream = data });
        if (!ReferenceEquals(data, content)) data.Dispose();
    }
}
