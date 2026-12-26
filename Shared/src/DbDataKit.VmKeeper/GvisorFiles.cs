using System.IO.Compression;
using System.Security.Cryptography;

namespace DbDataKit.VmKeeper;

/// <summary>
/// gVisor's files, which the host's Linux release zip carries in <c>gvisor/</c> and the seed disk carries to the VM: <c>runsc</c> and the helpers it
/// starts from <c>gvisor-bin/</c>, <c>SHA512SUMS</c> (each file with the sha512 gVisor's pinned release has for it) and <c>runtime-args</c> (the
/// options Docker starts <c>runsc</c> with). The guest keeps them on the data disk and registers <c>runsc</c> with Docker at each boot, so the host's
/// sandboxed runs run on gVisor. A release without them gives a VM whose runs run on <c>runc</c>.
/// Design: docs/vm-keeper.md#gvisor
/// </summary>
public static class GvisorFiles
{
    /// <summary>The folder of gVisor's files in the release zip and on the seed disk.</summary>
    public const string Folder = "gvisor";

    /// <summary>The list of gVisor's files with their sha512, in the form <c>sha512sum -c</c> reads.</summary>
    public const string SumsFile = "SHA512SUMS";

    /// <summary>The options <c>runsc</c> is registered with, on one line.</summary>
    public const string ArgsFile = "runtime-args";

    /// <summary>
    /// Takes gVisor's files out of the release zip <paramref name="zip"/> into the new folder <paramref name="into"/>, each checked against the zip's
    /// <c>gvisor/SHA512SUMS</c>. Returns false, and makes nothing, when the zip carries no <c>gvisor/SHA512SUMS</c>; a file the list names that is
    /// missing, outside the folder or of another sha512 is refused naming it.
    /// </summary>
    public static bool Extract(string zip, string into)
    {
        using var archive = Open(zip);
        var sums = archive.GetEntry($"{Folder}/{SumsFile}");
        if (sums is null) return false;
        var listed = Listed(zip, sums);
        var args = archive.GetEntry($"{Folder}/{ArgsFile}") ?? throw new VmKeeperException($"{zip} lists gVisor's files in {Folder}/{SumsFile} and has no {Folder}/{ArgsFile}.");
        Directory.CreateDirectory(into);
        Copy(sums, Path.Combine(into, SumsFile), out _);
        Copy(args, Path.Combine(into, ArgsFile), out _);
        foreach (var (path, sha) in listed)
        {
            var entry = archive.GetEntry($"{Folder}/{path}") ?? throw new VmKeeperException($"{zip} lists {Folder}/{path} in {Folder}/{SumsFile} and does not carry it.");
            var target = Path.Combine(into, path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Copy(entry, target, out var actual);
            if (!string.Equals(actual, sha, StringComparison.OrdinalIgnoreCase))
                throw new VmKeeperException($"{zip} carries {Folder}/{path} with the sha512 {actual}, not the {sha} its {Folder}/{SumsFile} lists.");
        }
        return true;
    }

    /// <summary>The files a folder made by <see cref="Extract"/> holds, relative to it, with '/' between folders: the list, the options, then each file it lists.</summary>
    public static IReadOnlyList<string> Files(string folder) =>
        [SumsFile, ArgsFile, .. Listed(Path.Combine(folder, SumsFile), File.ReadAllLines(Path.Combine(folder, SumsFile))).Select(f => f.Path)];

    private static ZipArchive Open(string zip)
    {
        try
        {
            return ZipFile.OpenRead(zip);
        }
        catch (InvalidDataException e)
        {
            throw new VmKeeperException($"{zip} is not a zip archive, as the host's release is: {e.Message}", e);
        }
    }

    private static List<(string Path, string Sha)> Listed(string zip, ZipArchiveEntry sums)
    {
        using var reader = new StreamReader(sums.Open());
        var lines = new List<string>();
        while (reader.ReadLine() is { } line) lines.Add(line);
        return Listed($"{zip} ({Folder}/{SumsFile})", lines);
    }

    // each line is "<sha512>  <path>", the path relative to the folder, of letters, digits, '-', '_', '.' and '/', never going out of it
    private static List<(string Path, string Sha)> Listed(string source, IEnumerable<string> lines)
    {
        var listed = new List<(string, string)>();
        foreach (var line in lines.Where(l => l.Length > 0))
        {
            var parts = line.Split("  ", 2);
            if (parts.Length != 2 || parts[0].Length != 128 || !parts[0].All(char.IsAsciiHexDigit)
                || parts[1].Length == 0 || parts[1].StartsWith('/') || parts[1].Split('/').Any(p => p is "" or "." or "..")
                || !parts[1].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/'))
                throw new VmKeeperException($"{source} has the line '{line}', which is not '<sha512>  <file>'.");
            listed.Add((parts[1], parts[0]));
        }
        if (listed.Count == 0) throw new VmKeeperException($"{source} lists no file.");
        return listed;
    }

    private static void Copy(ZipArchiveEntry entry, string target, out string sha512)
    {
        using var from = entry.Open();
        using var to = File.Create(target);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        var buffer = new byte[1 << 16];
        int read;
        while ((read = from.Read(buffer)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            to.Write(buffer, 0, read);
        }
        sha512 = Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
