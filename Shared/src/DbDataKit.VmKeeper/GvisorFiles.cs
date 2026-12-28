using System.Security.Cryptography;

namespace DbDataKit.VmKeeper;

/// <summary>
/// gVisor's pinned release as the keeper reads it from <c>gvisor.pin</c> (the pin <c>install-gvisor.sh</c> reads on Linux, built into the library):
/// the release, the address of its archive for the VM's architecture with the archive's sha512, the files of the archive Docker runs gVisor with, each
/// with its sha512 (<c>runsc</c> and the helpers it starts from <c>gvisor-bin/</c>), and the options <c>runsc</c> is registered with.
/// </summary>
/// <param name="Release">gVisor's release, such as <c>20261116</c>.</param>
/// <param name="Url">The address gVisor publishes the archive at.</param>
/// <param name="Sha512">The sha512 of the archive.</param>
/// <param name="Files">Each file of the archive the VM keeps, by its path in the archive, with its sha512.</param>
/// <param name="RuntimeArgs">The options <c>runsc</c> is registered with, on one line.</param>
public sealed record GvisorPin(string Release, string Url, string Sha512, IReadOnlyList<(string Path, string Sha512)> Files, string RuntimeArgs)
{
    /// <summary>The architecture of the keeper's VMs, as the pin names it: the pinned images of the system are x86_64.</summary>
    public const string Architecture = "x86_64";

    private static readonly Lazy<GvisorPin> Pinned = new(() =>
    {
        using var stream = typeof(GvisorPin).Assembly.GetManifestResourceStream("gvisor.pin")
            ?? throw new InvalidOperationException("The library carries no gvisor.pin.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd(), "gvisor.pin");
    });

    /// <summary>The pin built into the library.</summary>
    public static GvisorPin Current => Pinned.Value;

    /// <summary>The name of the archive, the last part of its address (<c>gvisor.tar.bz2</c>): the name it has beside the program a Scoop package installs.</summary>
    public string ArchiveName => Url[(Url.LastIndexOf('/') + 1)..];

    /// <summary>Reads a pin's text; <paramref name="source"/> names it in an error.</summary>
    public static GvisorPin Parse(string text, string source)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var files = new List<(string, string)>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var equals = line.IndexOf('=');
            if (equals <= 0) throw new VmKeeperException($"{source} has the line '{line}', which is not '<name>=<value>'.");
            var (name, value) = (line[..equals], line[(equals + 1)..]);
            if (name.StartsWith($"{Architecture}.file.", StringComparison.Ordinal))
            {
                var path = name[$"{Architecture}.file.".Length..];
                if (!IsPath(path) || !IsSha512(value)) throw new VmKeeperException($"{source} has the line '{line}', which is not '{Architecture}.file.<path>=<sha512>'.");
                files.Add((path, value));
            }
            else values[name] = value;
        }
        string Value(string name) => values.TryGetValue(name, out var value) && value.Length > 0
            ? value
            : throw new VmKeeperException($"{source} has no {name}.");
        var sha = Value($"{Architecture}.sha512");
        if (!IsSha512(sha)) throw new VmKeeperException($"{source} has the {Architecture}.sha512 '{sha}', which is not a sha512.");
        if (files.Count == 0) throw new VmKeeperException($"{source} lists no {Architecture}.file.<path>.");
        return new GvisorPin(Value("release"), Value($"{Architecture}.url"), sha, files, Value("runtime_args"));
    }

    // a path inside the archive, of letters, digits, '-', '_', '.' and '/', never going out of it
    private static bool IsPath(string path) => path.Length > 0 && !path.StartsWith('/') && !path.Split('/').Any(p => p is "" or "." or "..")
        && path.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/');

    private static bool IsSha512(string text) => text.Length == 128 && text.All(char.IsAsciiHexDigit);
}

/// <summary>
/// gVisor on its way to the VM. The keeper is given gVisor's own archive of the pinned release (on Windows, the one the Scoop package downloads beside
/// the program), checks it against the pin and puts it on the seed disk in <c>gvisor/</c>, with <c>SHA512SUMS</c> (each file the VM keeps with its
/// sha512 from the pin) and <c>runtime-args</c> (the options Docker starts <c>runsc</c> with). The guest unpacks those files onto the data disk, checks
/// them against the list and registers <c>runsc</c> with Docker at each boot, so the host's sandboxed runs run on gVisor. A seed without them leaves the
/// VM's gVisor as it was: a new VM then runs its runs on <c>runc</c>.
/// Design: docs/vm-keeper.md#gvisor
/// </summary>
public static class GvisorFiles
{
    /// <summary>The folder of gVisor's files on the seed disk.</summary>
    public const string Folder = "gvisor";

    /// <summary>The name of gVisor's archive on the seed disk, whatever its name where the keeper was given it.</summary>
    public const string ArchiveFile = "gvisor.tar.bz2";

    /// <summary>The list of gVisor's files with their sha512, in the form <c>sha512sum -c</c> reads.</summary>
    public const string SumsFile = "SHA512SUMS";

    /// <summary>The options <c>runsc</c> is registered with, on one line.</summary>
    public const string ArgsFile = "runtime-args";

    /// <summary>
    /// Checks the archive <paramref name="archive"/> against the pin <paramref name="pin"/>; one that is missing or of another sha512 is refused naming
    /// both hashes and the address of the pinned one.
    /// </summary>
    public static void Check(string archive, GvisorPin pin)
    {
        if (!File.Exists(archive)) throw new VmKeeperException($"gVisor's archive {archive} is not there: give the archive of gVisor {pin.Release} ({pin.Url}).");
        string actual;
        using (var stream = File.OpenRead(archive)) actual = Convert.ToHexStringLower(SHA512.HashData(stream));
        if (!string.Equals(actual, pin.Sha512, StringComparison.OrdinalIgnoreCase))
            throw new VmKeeperException($"{archive} has the sha512 {actual}, not the {pin.Sha512} of gVisor {pin.Release} that gvisor.pin pins ({pin.Url}); nothing was changed.");
    }

    /// <summary>The list the guest checks the unpacked files against: one line <c>&lt;sha512&gt;  &lt;path&gt;</c> for each file the pin names.</summary>
    public static string Sums(GvisorPin pin) => string.Concat(pin.Files.Select(f => $"{f.Sha512}  {f.Path}\n"));
}
