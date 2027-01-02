using System.Globalization;
using System.Text.RegularExpressions;

namespace DbDataKit.Releases;

/// <summary>
/// The version a release is cut with: three numbers, <c>major.minor.patch</c>, with no leading zeros and no suffix. A version never changes once it is cut.
/// Versions compare by their numbers, so <c>2.10.0</c> comes after <c>2.9.1</c>.
/// </summary>
public readonly partial record struct ReleaseVersion(int Major, int Minor, int Patch) : IComparable<ReleaseVersion>
{
    [GeneratedRegex(@"^(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})$")]
    private static partial Regex Pattern();

    /// <summary>The version in <paramref name="text"/>, or null when it is not three numbers with dots between them.</summary>
    public static ReleaseVersion? TryParse(string text)
    {
        var match = Pattern().Match(text);
        if (!match.Success) return null;
        int Part(int group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
        return new ReleaseVersion(Part(1), Part(2), Part(3));
    }

    public int CompareTo(ReleaseVersion other) =>
        Major != other.Major ? Major.CompareTo(other.Major) : Minor != other.Minor ? Minor.CompareTo(other.Minor) : Patch.CompareTo(other.Patch);

    public static bool operator <(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) >= 0;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");
}

/// <summary>
/// A cut release named from another place: <c>release@version</c> for a release of the same workspace, <c>workspace/release@version</c> for one of another
/// workspace. It always names a version, never a branch.
/// </summary>
public sealed record ReleaseReference(string? Workspace, string Release, ReleaseVersion Version)
{
    /// <summary>The reference in <paramref name="text"/>, or null when it is not <c>[workspace/]release@version</c>.</summary>
    public static ReleaseReference? TryParse(string text)
    {
        var at = text.LastIndexOf('@');
        if (at <= 0 || ReleaseVersion.TryParse(text[(at + 1)..]) is not { } version) return null;
        var name = text[..at];
        var slash = name.IndexOf('/');
        var workspace = slash < 0 ? null : name[..slash];
        var release = slash < 0 ? name : name[(slash + 1)..];
        if (workspace is not null && !ReleaseFile.IsValidWorkspaceName(workspace)) return null;
        return ReleaseFile.IsValidName(release) ? new ReleaseReference(workspace, release, version) : null;
    }

    public override string ToString() => Workspace is null ? $"{Release}@{Version}" : $"{Workspace}/{Release}@{Version}";
}
