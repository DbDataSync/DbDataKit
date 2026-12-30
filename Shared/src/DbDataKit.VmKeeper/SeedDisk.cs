using System.Formats.Tar;

namespace DbDataKit.VmKeeper;

/// <summary>
/// The seed disk: a tar archive the keeper writes and attaches read only, which the guest reads as a disk with <c>tar</c>
/// (<see cref="Ignition.SeedScript"/>). Its first four entries are small, so the guest reads them without reading the rest: <c>version</c> (the
/// release's version), <c>id</c> (new for each seed the keeper writes, so the guest applies a seed once), <c>action</c> (<see cref="Install"/>) and
/// <c>host-image</c> (the host image the host's container runs). Then come the release's files in <c>release/</c> (<c>images.json</c>,
/// <c>SHA256SUMS</c>, <c>release.sigstore.json</c>), <c>host.yaml</c> (the first settings, when given), <c>trusted-commits</c> (commits to trust a
/// release of, when given), <see cref="DbDataKit.Hosting.Startup.HostFolderNames.JoinPendingFile"/> (when the machine is to join a console on
/// another machine), <c>gvisor/</c> (gVisor's own archive with the list of the files the VM keeps and runsc's options, when given:
/// <see cref="GvisorFiles"/>) and <c>images/*.tar</c> (images to load, when given): images, settings and gVisor, and no program of the suite, since
/// the host runs from its image. A disk needs whole sectors, so the archive is padded with zeros to a whole MiB, which tar reads as the end of the
/// archive.
/// Design: docs/vm-keeper.md#the-seed-disk
/// </summary>
public static class SeedDisk
{
    private const int Padding = 1 << 20;

    /// <summary>The file of a seed that lists, one a line, the commits the host in the VM trusts a release of; the guest adds them to its settings (<c>dbdatakit settings trust</c>).</summary>
    public const string TrustedCommitsFile = "trusted-commits";

    /// <summary>The action of a seed that installs its release on a new VM, or leaves it for the host to apply over an installed one.</summary>
    public const string Install = "install";

    /// <summary>
    /// Writes the seed disk <paramref name="path"/> of release <paramref name="version"/> whose host runs from <paramref name="hostImage"/>, with the
    /// release's files <paramref name="releaseFiles"/> (<c>images.json</c>, <c>SHA256SUMS</c>, <c>release.sigstore.json</c>), the first settings
    /// <paramref name="hostSettings"/>, the image archives <paramref name="imageArchives"/> and the commits <paramref name="trustedCommits"/> the host in
    /// the VM trusts a release of, and gVisor's archive <paramref name="gvisor"/> with what its pin says of it (<see cref="GvisorFiles"/>), when given.
    /// </summary>
    /// With <paramref name="joinPending"/>, a new VM's host starts no service until it has joined a console (<see cref="DbDataKit.Host.HostJoinPending"/>).
    /// <returns>The seed's id.</returns>
    public static string Write(string path, string version, string hostImage, IReadOnlyList<string> releaseFiles, string? hostSettings, IReadOnlyList<string> imageArchives, IReadOnlyList<string>? trustedCommits = null, (string Archive, GvisorPin Pin)? gvisor = null, bool joinPending = false)
    {
        CheckVersion(version);
        if (string.IsNullOrWhiteSpace(hostImage) || hostImage.Any(char.IsWhiteSpace)) throw new VmKeeperException($"'{hostImage}' is not an image.");
        foreach (var file in releaseFiles.Concat(imageArchives).Concat(hostSettings is null ? [] : [hostSettings]).Concat(gvisor is { } g ? [g.Archive] : []))
            if (!File.Exists(file)) throw new VmKeeperException($"{file} is not there.");
        var names = imageArchives.Select(Path.GetFileName).ToList();
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Count) throw new VmKeeperException("Two image archives have the same file name.");

        var id = NewId();
        var partial = path + ".writing";
        using (var stream = File.Create(partial))
        {
            using (var tar = new TarWriter(stream, TarEntryFormat.Pax, leaveOpen: true))
            {
                AddText(tar, "version", version + "\n");
                AddText(tar, "id", id + "\n");
                AddText(tar, "action", Install + "\n");
                AddText(tar, "host-image", hostImage + "\n");
                AddFolder(tar, "release");
                foreach (var file in releaseFiles)
                {
                    using var content = File.OpenRead(file);
                    AddFile(tar, "release/" + Path.GetFileName(file), content, content.Length, 0x1A4);
                }
                if (joinPending) AddText(tar, DbDataKit.Hosting.Startup.HostFolderNames.JoinPendingFile, "");
                if (hostSettings is not null)
                {
                    using var content = File.OpenRead(hostSettings);
                    AddFile(tar, "host.yaml", content, content.Length, 0x1A4);
                }
                if (trustedCommits is { Count: > 0 })
                {
                    var listed = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(string.Join('\n', trustedCommits) + "\n"));
                    AddFile(tar, TrustedCommitsFile, listed, listed.Length, 0x1A4);
                }
                if (gvisor is { } given)
                {
                    AddFolder(tar, GvisorFiles.Folder);
                    using (var content = File.OpenRead(given.Archive))
                        AddFile(tar, $"{GvisorFiles.Folder}/{GvisorFiles.ArchiveFile}", content, content.Length, 0x1A4);
                    AddText(tar, $"{GvisorFiles.Folder}/{GvisorFiles.SumsFile}", GvisorFiles.Sums(given.Pin));
                    AddText(tar, $"{GvisorFiles.Folder}/{GvisorFiles.ArgsFile}", given.Pin.RuntimeArgs + "\n");
                }
                if (imageArchives.Count > 0) AddFolder(tar, "images");
                foreach (var archive in imageArchives)
                {
                    using var content = File.OpenRead(archive);
                    AddFile(tar, "images/" + Path.GetFileName(archive), content, content.Length, 0x1A4);
                }
            }
            Pad(stream);
        }
        File.Move(partial, path, overwrite: true);
        return id;
    }

    private static void CheckVersion(string version)
    {
        if (string.IsNullOrWhiteSpace(version) || version.Any(c => char.IsWhiteSpace(c) || c == '/'))
            throw new VmKeeperException($"'{version}' is not a release version.");
    }

    // 128 random bits as hex: the guest compares it with the id of the seed it applied last
    private static string NewId() => Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

    private static void Pad(Stream stream)
    {
        var pad = (Padding - stream.Length % Padding) % Padding;
        stream.Write(new byte[pad]);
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
