using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace DbDataKit.Secrets;

/// <summary>
/// The target of a <c>vault:</c> reference: <c>&lt;connection&gt;/&lt;path&gt;[@&lt;version&gt;][#&lt;field&gt;]</c>. The connection is a vault connection by name (kind <c>openbao</c>,
/// <c>hashicorp-vault</c> or <c>azure-key-vault</c>), the path is the secret's path in it (<c>db/orders</c> in a key-value engine, a secret's name in Azure Key
/// Vault), the version pins one version of the secret (a copy is read at the version written to it), and the field is one field of a key-value secret
/// (<c>password</c>). Names only: a reference never holds a value.
/// Design: docs/vaults.md#the-vault-reference
/// </summary>
public sealed partial record VaultReference(string Connection, string Path, string? Field, string? Version = null)
{
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_.-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex ConnectionName();

    [GeneratedRegex("^[A-Za-z0-9_.-]+(/[A-Za-z0-9_.-]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex PathText();

    [GeneratedRegex("^[A-Za-z0-9]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionText();

    [GeneratedRegex("^[A-Za-z0-9_.-]{1,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex FieldName();

    public static VaultReference Parse(string target) =>
        TryParse(target, out var r, out var error) ? r : throw new FormatException(error);

    /// <summary>Reads <c>&lt;connection&gt;/&lt;path&gt;[@&lt;version&gt;][#&lt;field&gt;]</c>; the error names the part that is wrong, and never repeats a value.</summary>
    public static bool TryParse(string? target, [NotNullWhen(true)] out VaultReference? result, [NotNullWhen(false)] out string? error)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(target)) { error = "A vault: reference needs <connection>/<path>."; return false; }
        string? field = null;
        var hash = target.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
        {
            field = target[(hash + 1)..];
            target = target[..hash];
            if (!FieldName().IsMatch(field)) { error = "The field of a vault: reference (after '#') is letters, digits, '.', '_' and '-'."; return false; }
        }
        string? version = null;
        var at = target.LastIndexOf('@');
        if (at >= 0)
        {
            version = target[(at + 1)..];
            target = target[..at];
            if (!VersionText().IsMatch(version)) { error = "The version of a vault: reference (after '@') is letters and digits, such as @3."; return false; }
        }
        var slash = target.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0) { error = "A vault: reference is vault:<connection>/<path>[#<field>], such as vault:corp/db/orders#password."; return false; }
        var connection = target[..slash];
        var path = target[(slash + 1)..];
        if (!ConnectionName().IsMatch(connection)) { error = $"'{connection}' is not a connection name: a letter, then letters, digits, '.', '_' and '-'."; return false; }
        if (!PathText().IsMatch(path) || path.Split('/').Any(p => p is "." or ".."))
        {
            error = "The path of a vault: reference is segments of letters, digits, '.', '_' and '-' separated by '/', with no '.' or '..' segment.";
            return false;
        }
        result = new VaultReference(connection, path, field, version);
        error = null;
        return true;
    }

    /// <summary>The reference as written: <c>vault:&lt;connection&gt;/&lt;path&gt;[@&lt;version&gt;][#&lt;field&gt;]</c>.</summary>
    public override string ToString() => $"vault:{Connection}/{Path}{(Version is null ? "" : "@" + Version)}{(Field is null ? "" : "#" + Field)}";
}
