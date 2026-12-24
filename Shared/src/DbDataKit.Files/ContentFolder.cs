using System.Security.Cryptography;

namespace DbDataKit.Files;

/// <summary>What <see cref="ContentFolder.Keep"/> did to a folder.</summary>
/// <param name="Files">Files of the folder.</param>
/// <param name="Linked">Files that are now hard links to an object (a new object or one kept before).</param>
/// <param name="Stored">Files whose content was new: they became objects.</param>
/// <param name="SavedBytes">Bytes the folder no longer takes on disk, because an object of the same content was kept already.</param>
public sealed record ContentKept(int Files, int Linked, int Stored, long SavedBytes);

/// <summary>
/// Files kept once by their SHA-256, as objects at <c>&lt;directory&gt;/&lt;first two hex&gt;/&lt;sha256&gt;</c>, and folders whose files are hard links to those objects
/// (<see cref="FileLinks"/>). A folder of links looks and reads like a folder of copies; the disk holds each content once, however many folders name it. The objects and the folders
/// that link to them are on one volume, since a hard link cannot cross volumes; where a link is refused the file stays a copy and nothing else changes.
/// </summary>
/// <remarks>
/// A link and its object are one file, with one set of permissions: a folder whose files must keep modes of their own (an executable bit) is not one to keep here. Writing through a link
/// changes the object and every other folder that links to it, so a folder is kept here once nothing writes to it any more.
/// </remarks>
public sealed class ContentFolder
{
    private readonly Func<string, string, bool> _createLink;

    /// <param name="directory">Where the objects are; created when missing.</param>
    /// <param name="createLink">How a hard link is made: <c>(link, existing)</c>, true when it was made. Defaults to <see cref="FileLinks.TryCreateHardLink"/>; tests pass one that refuses.</param>
    public ContentFolder(string directory, Func<string, string, bool>? createLink = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        Directory = Path.GetFullPath(directory);
        _createLink = createLink ?? FileLinks.TryCreateHardLink;
        System.IO.Directory.CreateDirectory(Directory);
    }

    public string Directory { get; }

    /// <summary>Where the object with this hash is (or would be). The hash is 64 hexadecimal digits, in either case.</summary>
    public string ObjectPath(string sha256)
    {
        var hash = Normalize(sha256);
        return Path.Combine(Directory, hash[..2], hash);
    }

    /// <summary>Whether an object with this hash is kept.</summary>
    public bool Has(string sha256) => File.Exists(ObjectPath(sha256));

    /// <summary>The hashes of the objects kept.</summary>
    public IReadOnlyCollection<string> Hashes() =>
        [.. System.IO.Directory.EnumerateFiles(Directory, "*", SearchOption.AllDirectories).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)];

    /// <summary>
    /// Renames <paramref name="file"/>, whose content the caller checked hashes to <paramref name="sha256"/>, into place as the object of that hash, so a partial file is never seen under
    /// an object's name. When the object is there already (another caller kept the same content first), the file is deleted. Returns the object's path.
    /// </summary>
    public string Adopt(string file, string sha256)
    {
        var target = ObjectPath(sha256);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        try
        {
            File.Move(file, target, overwrite: false);
        }
        catch (IOException) when (File.Exists(target))
        {
            // recovery: the same content was kept first by another caller; this copy is not needed (and may be read-only already)
            if (OperatingSystem.IsWindows()) File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        }

        return target;
    }

    /// <summary>
    /// Keeps every file under <paramref name="folder"/> once: a file whose content is new becomes the object (renamed into the objects' directory, then linked back to its path), and a file
    /// whose content is kept already is replaced by a link to that object. A file the system will not link stays as it is.
    /// </summary>
    public ContentKept Keep(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        int files = 0, linked = 0, stored = 0;
        long saved = 0;
        if (!System.IO.Directory.Exists(folder)) return new ContentKept(0, 0, 0, 0);
        foreach (var file in System.IO.Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToList())
        {
            files++;
            string sha;
            long size;
            using (var stream = File.OpenRead(file))
            {
                size = stream.Length;
                sha = Convert.ToHexStringLower(SHA256.HashData(stream));
            }

            var target = ObjectPath(sha);
            if (!File.Exists(target))
            {
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var moved = false;
                try
                {
                    File.Move(file, target, overwrite: false);
                    moved = true;
                }
                catch (IOException) when (File.Exists(target))
                {
                    // recovery: another folder kept the same content between the look and the move: link to that object below
                }

                if (moved)
                {
                    stored++;
                    if (Link(file, target)) linked++;
                    else File.Copy(target, file);
                    continue;
                }
            }

            // the content is kept already: the file becomes a link to the object, put in place under a temporary name first so the file is never missing
            var temporary = file + ".link-" + Guid.NewGuid().ToString("N")[..8];
            if (!Link(temporary, target)) continue;
            File.Move(temporary, file, overwrite: true);
            linked++;
            // a rename onto another name of the same file does nothing (POSIX): the file was a link to the object already, and the temporary name goes
            if (File.Exists(temporary)) File.Delete(temporary);
            else saved += size;
        }

        return new ContentKept(files, linked, stored, saved);
    }

    private bool Link(string link, string existing)
    {
        // recovery: a refusal of any kind (volume, file system, link count) leaves a copy
        try { return _createLink(link, existing); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string Normalize(string sha256)
    {
        ArgumentNullException.ThrowIfNull(sha256);
        var hash = sha256.ToLowerInvariant();
        if (hash.Length != 64 || !hash.All(char.IsAsciiHexDigitLower))
            throw new ArgumentException($"'{sha256}' is not a SHA-256: 64 hexadecimal digits.", nameof(sha256));
        return hash;
    }
}
