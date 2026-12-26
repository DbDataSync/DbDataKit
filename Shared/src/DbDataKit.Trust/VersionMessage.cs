using System.Text;

namespace DbDataKit.Trust;

/// <summary>
/// The first line of the message a publisher key signs for a version (<c>DefinitionSigning</c> of DbDataKit.State.Api writes the rest). The signer
/// signs with its publisher key only a message that starts with one of these, so the key that vouches for versions never signs a token, a policy or
/// anything else a peer would take.
/// Design: docs/publishing.md#who-signs-a-version
/// </summary>
public static class VersionMessage
{
    /// <summary>A version without a build record.</summary>
    public const string Plain = "dbdatakit-definition/1";

    /// <summary>A version deployed from a build, whose record the signature covers.</summary>
    public const string WithBuild = "dbdatakit-definition/2";

    /// <summary>The scheme a version's signature names: <c>ed25519:&lt;key id&gt;:&lt;signature&gt;</c>.</summary>
    public const string Scheme = "ed25519";

    /// <summary>
    /// The longest message the signer signs: the hashes of a version's manifest, record and files, one line each. A package that carries its
    /// libraries has hundreds of files with long paths (a Sync package's is about 140 KB), so the limit leaves room for tens of thousands.
    /// </summary>
    public const int MaxLength = 4 * 1024 * 1024;

    /// <summary>Whether <paramref name="message"/> is a version's message: one of the first lines above, then text.</summary>
    public static bool Is(ReadOnlySpan<byte> message)
    {
        if (message.Length > MaxLength) return false;
        foreach (var first in new[] { Plain, WithBuild })
            if (message.StartsWith(Encoding.ASCII.GetBytes(first + "\n"))) return true;
        return false;
    }
}
