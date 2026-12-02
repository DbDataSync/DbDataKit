using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace DbDataKit.Apps.Bundling;

/// <summary>Where Bun was found (<see cref="Path"/>, and <see cref="Source"/> says which rule found it), or why it was not (<see cref="Problem"/>, a message that names the pin and the script that fetches it).</summary>
public sealed record BunLocation(string? Path, string? Source, string? Problem)
{
    public bool Found => Path is not null;
}

/// <summary>A Bun program: its path, its SHA-256, and the version and pin file that record that hash (both null when no pin records it).</summary>
public sealed record BunIdentity(string Path, string Sha256, string? Version, string? Pin)
{
    /// <summary>
    /// One line for a build's notes: "Bun 1.3.14 (SHA-256 9fd3..., the program bun.pin records) at /opt/.../bun", or, for a program no pin
    /// records, that its version is not known.
    /// </summary>
    public string Describe(string? foundBy = null) => (Version is not null
            ? $"Bun {Version} (SHA-256 {Sha256}, the program {Pin} records) at {Path}"
            : $"Bun at {Path} (SHA-256 {Sha256}); no bun.pin records this program, so its version is not known")
        + (foundBy is null ? "." : $", found by {foundBy}.");
}

/// <summary>
/// Finds the Bun a build runs (plan 26 AP23): the one the repository pins in <c>bun.pin</c>. The rules, in order: a path named by the caller
/// (<c>--bun</c>, the Workspace's <c>apps.bun</c>), the <see cref="EnvironmentVariable"/> variable, <c>bun/</c> in the program's own folder (where the
/// Workspace's release package puts the pinned Bun), <c>.bun/&lt;rid&gt;/</c> in a folder above the start folders (where <c>scripts/fetch-bun.sh</c> puts it
/// in a checkout; checked against the program hash in the <c>bun.pin</c> beside it, so a changed byte is refused), then <c>bun</c> on the PATH.
/// <see cref="Check"/> then holds whatever was found against the pin, wherever it came from. Nothing is downloaded here, and no package install
/// script ever runs (the bundler passes <c>--ignore-scripts</c>).
/// </summary>
public static class BunLocator
{
    public const string EnvironmentVariable = "DBDATAKIT_BUN";

    /// <summary>The folder, beside the program, where a release package puts the pinned Bun and a copy of <c>bun.pin</c>.</summary>
    public const string PackageFolder = "bun";

    /// <summary>How a build's record says the Bun was found in the program's own folder.</summary>
    public const string ProgramFolderSource = "the program's own folder (bun/)";

    /// <summary>The .NET runtime identifier the pin names this platform by (<c>linux-x64</c>, <c>win-x64</c>, <c>osx-arm64</c>...).</summary>
    public static string CurrentRid()
    {
        var os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        var arch = RuntimeInformation.ProcessArchitecture switch { Architecture.Arm64 => "arm64", _ => "x64" };
        return $"{os}-{arch}";
    }

    /// <param name="explicitPath">A Bun the caller named; it must exist.</param>
    /// <param name="environment">Reads an environment variable (tests replace it).</param>
    /// <param name="startFolders">Where to look upwards for <c>.bun/&lt;rid&gt;</c> and <c>bun.pin</c>: the working folder and the program's folder by default.</param>
    /// <param name="path">The PATH value (tests replace it).</param>
    /// <param name="rid">The platform (tests replace it).</param>
    /// <param name="programFolder">The program's own folder, whose <c>bun/</c> holds the Bun its release package carries: <see cref="AppContext.BaseDirectory"/> by default.</param>
    public static BunLocation Locate(string? explicitPath = null, Func<string, string?>? environment = null, IEnumerable<string>? startFolders = null, string? path = null, string? rid = null, string? programFolder = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        rid ??= CurrentRid();
        var starts = (startFolders ?? [Directory.GetCurrentDirectory(), AppContext.BaseDirectory]).Select(System.IO.Path.GetFullPath).Distinct().ToList();
        var pinFile = starts.Select(FindPin).FirstOrDefault(p => p is not null);

        if (explicitPath is { Length: > 0 })
            return File.Exists(explicitPath) ? new(System.IO.Path.GetFullPath(explicitPath), "--bun", null) : new(null, null, $"The Bun named with --bun, {explicitPath}, does not exist.");
        if (environment(EnvironmentVariable) is { Length: > 0 } named)
            return File.Exists(named) ? new(System.IO.Path.GetFullPath(named), EnvironmentVariable, null) : new(null, null, $"The Bun named by {EnvironmentVariable}, {named}, does not exist.");

        var binary = rid.StartsWith("win", StringComparison.Ordinal) ? "bun.exe" : "bun";
        var own = System.IO.Path.Combine(programFolder ?? AppContext.BaseDirectory, PackageFolder, binary);
        if (File.Exists(own)) return new(System.IO.Path.GetFullPath(own), ProgramFolderSource, null);
        foreach (var start in starts)
            for (var folder = start; folder is not null; folder = System.IO.Path.GetDirectoryName(folder))
            {
                var candidate = System.IO.Path.Combine(folder, ".bun", rid, binary);
                if (!File.Exists(candidate)) continue;
                var pin = System.IO.Path.Combine(folder, "bun.pin");
                if (File.Exists(pin) && PinValue(pin, "BIN_SHA256_" + rid.Replace('-', '_')) is { } expected && !string.Equals(Sha256(candidate), expected, StringComparison.OrdinalIgnoreCase))
                    return new(null, null, $"{candidate} does not match the program hash in {pin}, so it is not run. Fetch it again with scripts/fetch-bun.sh.");
                return new(System.IO.Path.GetFullPath(candidate), pin is not null && File.Exists(pin) ? ".bun (checked against bun.pin)" : ".bun", null);
            }

        var separator = OperatingSystem.IsWindows() ? ';' : ':';
        foreach (var folder in (path ?? environment("PATH") ?? "").Split(separator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = System.IO.Path.Combine(folder, binary);
            if (File.Exists(candidate)) return new(candidate, "PATH", null);
        }

        var version = pinFile is null ? null : PinValue(pinFile, "VERSION");
        return new(null, null, $"Bun is not installed. Building an app uses the Bun pinned in bun.pin{(version is null ? "" : $" (version {version})")}, downloaded and checked against the SHA-256 recorded there by scripts/fetch-bun.sh: "
            + $"run scripts/fetch-bun.sh from a checkout of the repository (it installs .bun/{rid}/{binary}), or name a Bun with --bun <path> or the {EnvironmentVariable} variable.");
    }

    /// <summary>
    /// Which Bun the program at <paramref name="path"/> is: its SHA-256, and its version when the hash is one that a <c>bun.pin</c> records (the
    /// pin beside the <c>.bun</c> folder that holds it, or one above the start folders). A program no pin records has no known version.
    /// </summary>
    public static BunIdentity Identify(string path, IEnumerable<string>? startFolders = null)
    {
        var full = System.IO.Path.GetFullPath(path);
        var hash = Sha256(full);
        var starts = new[] { System.IO.Path.GetDirectoryName(full)! }.Concat(startFolders ?? [Directory.GetCurrentDirectory(), AppContext.BaseDirectory]);
        foreach (var pin in starts.Select(System.IO.Path.GetFullPath).Distinct().Select(FindPin).OfType<string>().Distinct())
        {
            var recorded = File.ReadLines(pin).Select(l => l.Trim()).Where(l => l.StartsWith("BIN_SHA256_", StringComparison.Ordinal))
                .Any(l => string.Equals(l[(l.IndexOf('=') + 1)..], hash, StringComparison.OrdinalIgnoreCase));
            if (recorded) return new BunIdentity(full, hash, PinValue(pin, "VERSION"), pin);
        }
        return BunPin.BuiltIn.Records(hash) ? new BunIdentity(full, hash, BunPin.BuiltIn.Version, BunPin.BuiltInSource) : new BunIdentity(full, hash, null, null);
    }

    /// <summary>
    /// Holds the Bun <paramref name="location"/> found against the pin, wherever it was found: the program is run only when its SHA-256 is the
    /// one <paramref name="pin"/> (the built-in pin by default) records for this platform, or one an administrator allowed in
    /// <paramref name="allowedSha256"/> (the setting <paramref name="allowSetting"/> names). Any other program is refused, and the refusal names its
    /// path, how it was found and its SHA-256. A location that found nothing keeps its own problem.
    /// </summary>
    public static BunCheck Check(BunLocation location, IReadOnlyCollection<string>? allowedSha256 = null, BunPin? pin = null, string? rid = null, string allowSetting = "apps.allowedBunSha256")
    {
        if (!location.Found) return new BunCheck(location, null, false, false, location.Problem);
        pin ??= BunPin.BuiltIn;
        rid ??= CurrentRid();
        var identity = Identify(location.Path!);
        var expected = pin.ProgramSha256(rid);
        if (expected is not null && string.Equals(identity.Sha256, expected, StringComparison.OrdinalIgnoreCase))
            return new BunCheck(location, identity with { Version = pin.Version, Pin = identity.Pin ?? pin.Source }, true, false, null);
        if (allowedSha256 is not null && allowedSha256.Any(a => string.Equals(a, identity.Sha256, StringComparison.OrdinalIgnoreCase)))
            return new BunCheck(location, identity, false, true, null);
        var pinned = expected is null
            ? $"{pin.Source} records no Bun for this platform ({rid})"
            : $"it is not the Bun {pin.Version} that {pin.Source} records for this platform (SHA-256 {expected})";
        return new BunCheck(location, identity, false, false,
            $"The Bun at {identity.Path} (found by {location.Source}) has SHA-256 {identity.Sha256}, and {pinned}, so it is not run. "
            + $"Use the pinned Bun (the server's release package carries it in its {PackageFolder}/ folder), or allow this program by adding its SHA-256 to {allowSetting} in server.yaml.");
    }

    private static string? FindPin(string start)
    {
        for (var folder = start; folder is not null; folder = System.IO.Path.GetDirectoryName(folder))
            if (File.Exists(System.IO.Path.Combine(folder, "bun.pin"))) return System.IO.Path.Combine(folder, "bun.pin");
        return null;
    }

    private static string? PinValue(string pinFile, string key) =>
        File.ReadLines(pinFile).Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(key + "=", StringComparison.Ordinal)) is { } line ? line[(key.Length + 1)..] : null;

    private static string Sha256(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

}

/// <summary>
/// Whether a build may run the Bun that was found: <see cref="Pinned"/> when its SHA-256 is the pinned program's, <see cref="AllowedBySetting"/>
/// when an administrator allowed that SHA-256; otherwise <see cref="Problem"/> says why it is refused, naming the program's path and SHA-256.
/// </summary>
public sealed record BunCheck(BunLocation Location, BunIdentity? Identity, bool Pinned, bool AllowedBySetting, string? Problem)
{
    public bool Usable => Problem is null;

    /// <summary>
    /// One line for a build's notes: the pinned Bun as <see cref="BunIdentity.Describe"/> says it, or, for an allowed program, that it is not the
    /// pinned Bun and which setting allowed its SHA-256.
    /// </summary>
    public string Describe(string allowSetting = "apps.allowedBunSha256") => Identity is null ? Problem ?? ""
        : AllowedBySetting
            ? $"Bun at {Identity.Path} (SHA-256 {Identity.Sha256}), allowed by {allowSetting}: it is not the pinned Bun{(BunPin.BuiltIn.Version is { } v ? " " + v : "")}, found by {Location.Source}."
            : Identity.Describe(Location.Source);
}
