using System.Security.Cryptography;
using System.Text;

namespace DbDataKit.Kerberos;

/// <summary>
/// Where a file system is kept, from <c>/proc/self/mountinfo</c>: a keytab, a ticket cache and krb5.conf are written only under a folder whose file
/// system is in memory (<c>tmpfs</c> or <c>ramfs</c>), so a key never reaches a disk, a volume or a backup of one.
/// </summary>
public static class MemoryBackedStorage
{
    /// <summary>The folder the files go under unless a service names another: <c>/dev/shm</c>, which every Linux and every container has in memory.</summary>
    public const string DefaultRoot = "/dev/shm";

    private static readonly string[] MemoryFileSystems = ["tmpfs", "ramfs"];

    /// <summary>The type of the file system <paramref name="path"/> is on (the mount with the longest matching mount point), or null where the system does not say (not Linux).</summary>
    public static string? FileSystemOf(string path, string mountInfo = "/proc/self/mountinfo")
    {
        if (!File.Exists(mountInfo)) return null;
        // mountinfo names Linux paths: an absolute one is compared as it is written, so a copy of the file reads the same on any system
        var full = (path.StartsWith('/') && !OperatingSystem.IsWindows() ? Path.GetFullPath(path) : path).TrimEnd('/') + "/";
        string? best = null, type = null;
        foreach (var line in File.ReadLines(mountInfo))
        {
            // id parent major:minor root mount-point options [optional fields...] - type source super-options
            var fields = line.Split(' ');
            var separator = Array.IndexOf(fields, "-");
            if (fields.Length < 5 || separator < 0 || separator + 1 >= fields.Length) continue;
            var mountPoint = Unescape(fields[4]).TrimEnd('/') + "/";
            if (!full.StartsWith(mountPoint, StringComparison.Ordinal) || (best is not null && mountPoint.Length < best.Length)) continue;
            best = mountPoint;
            type = fields[separator + 1];
        }
        return type;
    }

    public static bool IsMemoryBacked(string path, string mountInfo = "/proc/self/mountinfo") =>
        FileSystemOf(path, mountInfo) is { } type && MemoryFileSystems.Contains(type);

    // mountinfo writes a space, a tab, a new line and a backslash in a path as \040, \011, \012 and \134
    private static string Unescape(string field)
    {
        if (!field.Contains('\\')) return field;
        var text = new StringBuilder();
        for (var i = 0; i < field.Length; i++)
        {
            if (field[i] == '\\' && i + 3 < field.Length && field.AsSpan(i + 1, 3).ToString() is var octal && octal.All(c => c is >= '0' and <= '7'))
            {
                text.Append((char)Convert.ToInt32(octal, 8));
                i += 3;
            }
            else text.Append(field[i]);
        }
        return text.ToString();
    }
}

/// <summary>
/// The files one use of a Kerberos account signs in with, in a folder of their own under memory-backed storage, readable by this user only: the
/// keytab, krb5.conf for the account's realm, and the place of the ticket cache. <see cref="Environment"/> is what a Kerberos library or MIT's
/// tools read. Disposing it overwrites the keytab and removes the folder.
/// </summary>
public sealed class KerberosFiles : IDisposable
{
    private bool _disposed;

    private KerberosFiles(string folder, bool hasKeytab)
    {
        Folder = folder;
        HasKeytab = hasKeytab;
    }

    /// <summary>Whether the folder holds the keytab; false for the folder a child process gets with a ticket cache only (<see cref="KerberosTicket"/>).</summary>
    public bool HasKeytab { get; }

    public string Folder { get; }

    public string KeytabPath => Path.Combine(Folder, "keytab");

    public string ConfigPath => Path.Combine(Folder, "krb5.conf");

    public string CachePath => Path.Combine(Folder, "ccache");

    /// <summary><c>KRB5_CONFIG</c>, <c>KRB5_KTNAME</c> and <c>KRB5_CLIENT_KTNAME</c> (the keytab, for accepting and for signing in, when the folder holds it), and <c>KRB5CCNAME</c>.</summary>
    public IReadOnlyDictionary<string, string> Environment
    {
        get
        {
            var variables = new Dictionary<string, string> { [KerberosVariables.Config] = ConfigPath, [KerberosVariables.Cache] = "FILE:" + CachePath };
            if (HasKeytab)
            {
                variables[KerberosVariables.Keytab] = "FILE:" + KeytabPath;
                variables[KerberosVariables.ClientKeytab] = "FILE:" + KeytabPath;
            }
            return variables;
        }
    }

    /// <summary>Writes the files under <paramref name="root"/>, which must be in memory; anything else is refused, naming the folder and its file system.</summary>
    internal static KerberosFiles Write(string root, KerberosAccount account, byte[] keytab, IReadOnlyList<string> kdcs)
    {
        if (!OperatingSystem.IsLinux()) throw NotLinux();
        var files = NewFolder(root, hasKeytab: true);
        try
        {
            WriteRestricted(files.KeytabPath, keytab);
            WriteRestricted(files.ConfigPath, Encoding.UTF8.GetBytes(Krb5Config(account, kdcs)));
            return files;
        }
        catch (Exception ex)
        {
            // the folder is removed; when that fails too, both errors go out
            try { files.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException($"Writing the Kerberos files to {files.Folder} failed, and removing the folder failed too.", ex, cleanup); }
            throw;
        }
    }

    /// <summary>A folder under <paramref name="root"/> with krb5.conf for the account's realm and no keytab: where a child process's ticket cache is put.</summary>
    internal static KerberosFiles WriteWithoutKeytab(string root, KerberosAccount account)
    {
        if (!OperatingSystem.IsLinux()) throw NotLinux();
        var files = NewFolder(root, hasKeytab: false);
        try
        {
            WriteRestricted(files.ConfigPath, Encoding.UTF8.GetBytes(Krb5Config(account, account.Kdcs)));
            return files;
        }
        catch (Exception ex)
        {
            try { files.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException($"Writing krb5.conf to {files.Folder} failed, and removing the folder failed too.", ex, cleanup); }
            throw;
        }
    }

    private static PlatformNotSupportedException NotLinux() =>
        new("A Kerberos account's keytab is written for a sign-in on Linux only; a service on Windows signs in as the Windows account it runs as.");

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static KerberosFiles NewFolder(string root, bool hasKeytab)
    {
        if (!MemoryBackedStorage.IsMemoryBacked(root))
            throw new InvalidOperationException($"{root} is on {MemoryBackedStorage.FileSystemOf(root) ?? "an unknown file system"}, not in memory; a keytab is written only to memory-backed storage (tmpfs). Name a folder on tmpfs, such as {MemoryBackedStorage.DefaultRoot}.");
        var folder = Path.Combine(root, "dbdatakit-kerberos-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)));
        Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new KerberosFiles(folder, hasKeytab);
    }

    // the file is made with mode 0600 before a byte is written
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static void WriteRestricted(string path, byte[] content)
    {
        using var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        });
        stream.Write(content);
    }

    /// <summary>
    /// krb5.conf for the account's realm: its KDCs when they were named, else DNS; AES only, as the keytab holds; TCP before UDP, as a domain's
    /// tickets with group memberships outgrow a datagram; no reverse lookup of a host's name, which a container's resolver does not answer as the domain does.
    /// </summary>
    public static string Krb5Config(KerberosAccount account, IReadOnlyList<string> kdcs)
    {
        var types = string.Join(" ", account.EncryptionTypes.Select(EncryptionTypes.Name));
        var text = new StringBuilder();
        text.Append("[libdefaults]\n");
        text.Append($"    default_realm = {account.Realm}\n");
        text.Append("    dns_lookup_realm = false\n");
        text.Append($"    dns_lookup_kdc = {(kdcs.Count == 0 ? "true" : "false")}\n");
        text.Append("    rdns = false\n");
        text.Append("    udp_preference_limit = 1\n");
        text.Append($"    default_tkt_enctypes = {types}\n");
        text.Append($"    default_tgs_enctypes = {types}\n");
        text.Append($"    permitted_enctypes = {types}\n");
        text.Append("[realms]\n");
        text.Append($"    {account.Realm} = {{\n");
        foreach (var kdc in kdcs) text.Append($"        kdc = {kdc}\n");
        text.Append("    }\n");
        text.Append("[domain_realm]\n");
        text.Append($"    .{account.Domain} = {account.Realm}\n");
        text.Append($"    {account.Domain} = {account.Realm}\n");
        return text.ToString();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (File.Exists(KeytabPath))
            {
                var length = new FileInfo(KeytabPath).Length;
                using (var stream = new FileStream(KeytabPath, FileMode.Open, FileAccess.Write)) stream.Write(new byte[length]);
            }
        }
        finally
        {
            if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
        }
    }
}
