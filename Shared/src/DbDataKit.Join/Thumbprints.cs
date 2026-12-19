namespace DbDataKit.Web.Trust;

/// <summary>A certificate thumbprint as the join command writes it: <c>sha256:</c> and 64 hex digits.</summary>
public static class Thumbprints
{
    public const string Prefix = "sha256:";

    /// <summary>The 64 lower-case hex digits of <paramref name="text"/>, or null when it is not a thumbprint.</summary>
    public static string? Parse(string? text)
    {
        if (text is null) return null;
        var trimmed = text.Trim();
        if (!trimmed.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var hex = trimmed[Prefix.Length..].Replace(":", "", StringComparison.Ordinal).ToLowerInvariant();
        return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? hex : null;
    }

    public static string Format(string fingerprint) => Prefix + fingerprint.ToLowerInvariant();
}
