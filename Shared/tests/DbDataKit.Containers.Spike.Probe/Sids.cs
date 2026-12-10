using System.Text;

namespace DbDataKit.Containers.Spike.Probe;

/// <summary>Security identifiers as LDAP returns them (<c>tokenGroups</c>, <c>objectSid</c>).</summary>
internal static class Sids
{
    /// <summary>A binary SID as text: revision, a 48-bit authority (big-endian), then 32-bit sub-authorities (little-endian).</summary>
    public static string ToText(byte[] value)
    {
        long authority = 0;
        for (var i = 2; i < 8; i++) authority = (authority << 8) | value[i];
        var text = new StringBuilder($"S-{value[0]}-{authority}");
        for (var i = 0; i < value[1]; i++) text.Append('-').Append(BitConverter.ToUInt32(value, 8 + i * 4));
        return text.ToString();
    }
}
