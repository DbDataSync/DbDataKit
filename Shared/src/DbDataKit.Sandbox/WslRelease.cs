using System.Text.Json;
using System.Text.RegularExpressions;

namespace DbDataKit.Sandbox;

/// <summary>
/// The WSL release the suite is tested on and installs on Windows: <c>dist/wsl.json</c> names its version, its MSI and the MSI's SHA-256, and is the
/// one place the version is written. The install scripts read the same file, and the host's start-up check compares the installed WSL with it.
/// Design: docs/host-service.md#installing-wsl
/// </summary>
public sealed partial record WslRelease(string Version, string Msi, string Url, string Sha256)
{
    private static readonly Lazy<WslRelease> Loaded = new(Load);

    /// <summary>The tested release.</summary>
    public static WslRelease Tested => Loaded.Value;

    private static WslRelease Load()
    {
        using var stream = typeof(WslRelease).Assembly.GetManifestResourceStream("wsl.json")
            ?? throw new InvalidOperationException("The assembly does not carry dist/wsl.json.");
        var read = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidOperationException("dist/wsl.json is empty.");
        return new WslRelease(read["version"], read["msi"], read["url"], read["sha256"]);
    }

    /// <summary>What an installed WSL is, compared with the tested release.</summary>
    public enum Match
    {
        /// <summary>The installed version is the tested one.</summary>
        Tested,

        /// <summary>A later version than the tested one: the suite has not been run on it.</summary>
        Newer,

        /// <summary>An earlier version: the install replaces it with the tested MSI.</summary>
        Older,

        /// <summary>WSL is not installed, or its version could not be read.</summary>
        Unknown,
    }

    /// <summary>
    /// Compares the text of <c>wsl.exe --version</c> (its first line is <c>WSL version: 3.1.0.0</c>; read as UTF-8 the UTF-16 text has a zero byte
    /// between letters, which is dropped) with the tested release.
    /// </summary>
    public static Match Compare(string? versionOutput, WslRelease? tested = null)
    {
        var found = Installed(versionOutput);
        if (found is null) return Match.Unknown;
        var order = found.CompareTo((tested ?? Tested).AsVersion());
        return order == 0 ? Match.Tested : order > 0 ? Match.Newer : Match.Older;
    }

    /// <summary>The version in the first line of <c>wsl.exe --version</c>, or null.</summary>
    public static System.Version? Installed(string? versionOutput)
    {
        if (string.IsNullOrWhiteSpace(versionOutput)) return null;
        var text = versionOutput.Replace("\0", "", StringComparison.Ordinal);
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        var number = NumberPattern().Match(line);
        return number.Success && System.Version.TryParse(number.Value, out var version) ? Pad(version) : null;
    }

    /// <summary>The release's version as a four-part number, so <c>3.1.0</c> equals <c>3.1.0.0</c>.</summary>
    public System.Version AsVersion() => Pad(System.Version.Parse(Version));

    private static System.Version Pad(System.Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    [GeneratedRegex(@"\d+(\.\d+){1,3}")]
    private static partial Regex NumberPattern();

    /// <summary>The release as the host writes it in its messages.</summary>
    public override string ToString() => $"WSL {Version}";
}
