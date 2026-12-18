using System.DirectoryServices.Protocols;
using System.Globalization;
using System.Net;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;

namespace DbDataKit.Kerberos;

/// <summary>A domain account as the directory describes it: what the home's Windows sign-in on Linux reads for a person whose ticket it accepted.</summary>
/// <param name="Sid">The account's security identifier (<c>S-1-5-21-...</c>).</param>
/// <param name="Name">The account's name as Windows writes it, <c>DOMAIN\sAMAccountName</c>.</param>
/// <param name="Upn">The account's user principal name, when it has one.</param>
/// <param name="GroupSids">Every group the account is in, nested ones and the primary group included (its <c>tokenGroups</c>).</param>
/// <param name="GroupNames">The same groups as <c>DOMAIN\name</c>, for those the directory names.</param>
public sealed record DomainAccount(string Sid, string Name, string? Upn, IReadOnlyList<string> GroupSids, IReadOnlyList<string> GroupNames);

/// <summary>
/// The domain's directory over LDAP, bound with the Kerberos ticket of the account the process signs in as (GSSAPI): a person's SID, name and groups,
/// and an account's <c>msDS-SupportedEncryptionTypes</c>. It reads <c>tokenGroups</c>, which the directory computes for every account, so a person in no
/// group but their primary one has that one group.
/// Design: docs/kerberos.md#windows-sign-in-on-linux
/// </summary>
/// <param name="domain">The domain's DNS name (<c>corp.example.com</c>).</param>
/// <param name="servers">The domain controllers to read from, as <c>host</c> or <c>host:port</c> (389 by default), by the names their SPNs carry (<c>dc1.corp.example.com</c>).</param>
/// <param name="timeout">How long one call may take.</param>
[UnsupportedOSPlatform("browser")]
public sealed class DomainDirectory(string domain, IReadOnlyList<string> servers, TimeSpan? timeout = null)
{
    /// <summary>LDAP's port.</summary>
    public const int DefaultPort = 389;

    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(10);
    private string? _namingContext;
    private string? _netbios;

    /// <summary>The domain controllers it reads from.</summary>
    public IReadOnlyList<string> Servers { get; } = servers.Count > 0 ? servers : [domain];

    /// <summary>
    /// The servers to read a domain's directory from: the ones named, else the hosts of the account's KDCs (each a domain controller), else the
    /// domain's own name.
    /// </summary>
    public static IReadOnlyList<string> ServersFor(KerberosAccount account, IReadOnlyList<string> named) =>
        named.Count > 0 ? named
        : account.Kdcs.Count > 0 ? [.. account.Kdcs.Select(HostOf).Distinct(StringComparer.OrdinalIgnoreCase)]
        : [account.Domain];

    /// <summary>The account whose Kerberos principal is <paramref name="principal"/> (<c>ana@CORP.EXAMPLE.COM</c>).</summary>
    public Task<DomainAccount> FindAsync(string principal, CancellationToken ct) => Task.Run(() => Find(principal), ct);

    /// <summary>An account's <c>msDS-SupportedEncryptionTypes</c> by its <c>sAMAccountName</c>; null when the attribute is not set.</summary>
    public Task<int?> SupportedEncryptionTypesAsync(string account, CancellationToken ct) => Task.Run(() => SupportedEncryptionTypes(account), ct);

    private DomainAccount Find(string principal)
    {
        using var ldap = Connect();
        var naming = NamingContext(ldap);
        var at = principal.LastIndexOf('@');
        var sam = at > 0 ? principal[..at] : principal;
        var filter = $"(&(objectClass=user)(|(sAMAccountName={Escape(sam)})(userPrincipalName={Escape(principal)})))";
        var found = Search(ldap, naming, filter, SearchScope.Subtree, "objectSid", "sAMAccountName", "userPrincipalName");
        if (found.Entries.Count == 0) throw new KerberosException($"The directory of {domain} has no account for {principal}.");
        var entry = found.Entries[0];
        var sid = Sids.ToText(Bytes(entry, "objectSid") ?? throw new KerberosException($"The directory's entry {entry.DistinguishedName} has no objectSid."));
        var netbios = Netbios(ldap, naming);
        var name = $"{netbios}\\{Text(entry, "sAMAccountName") ?? sam}";
        var upn = Text(entry, "userPrincipalName");

        var tokens = Search(ldap, entry.DistinguishedName, "(objectClass=*)", SearchScope.Base, "tokenGroups");
        var groupSids = tokens.Entries.Count == 0 ? [] : Values(tokens.Entries[0], "tokenGroups").Select(Sids.ToText).ToList();
        var groupNames = new List<string>();
        // the names of the groups in the domain itself; a well-known or foreign SID (S-1-5-32-545) keeps its SID only
        var own = groupSids.Where(g => g.StartsWith(DomainPrefix(sid), StringComparison.Ordinal)).ToList();
        foreach (var chunk in own.Chunk(50))
        {
            var or = string.Concat(chunk.Select(g => $"(objectSid={EscapeBytes(Sids.ToBytes(g))})"));
            foreach (SearchResultEntry group in Search(ldap, naming, $"(|{or})", SearchScope.Subtree, "sAMAccountName").Entries)
                if (Text(group, "sAMAccountName") is { } groupName) groupNames.Add($"{netbios}\\{groupName}");
        }
        return new DomainAccount(sid, name, upn, groupSids, groupNames);
    }

    private int? SupportedEncryptionTypes(string account)
    {
        using var ldap = Connect();
        var found = Search(ldap, NamingContext(ldap), $"(sAMAccountName={Escape(account)})", SearchScope.Subtree, EncryptionTypes.DirectoryAttribute);
        if (found.Entries.Count == 0) throw new KerberosException($"The directory of {domain} has no account {account}.");
        return Text(found.Entries[0], EncryptionTypes.DirectoryAttribute) is { } text && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    private LdapConnection Connect()
    {
        // OpenLDAP replaces the server's name with its reverse DNS name before a GSSAPI bind unless told not to, and the ticket is for the name given
        NativeEnvironment.Set("LDAPSASL_NOCANON", "on");
        var failures = new List<string>();
        foreach (var server in Servers)
        {
            var (host, port) = Split(server);
            var ldap = new LdapConnection(new LdapDirectoryIdentifier(host, port), null, AuthType.Negotiate) { Timeout = _timeout };
            try
            {
                ldap.SessionOptions.ProtocolVersion = 3;
                ldap.SessionOptions.ReferralChasing = ReferralChasingOptions.None;
                ldap.Bind();
                return ldap;
            }
            catch (Exception ex) when (ex is LdapException or DirectoryOperationException or InvalidOperationException)
            {
                ldap.Dispose();
                failures.Add($"{server}: {ex.Message}");
            }
        }
        throw new KerberosException($"No domain controller of {domain} let this service read the directory with its Kerberos ticket ({string.Join("; ", failures)}). Check that the service reaches LDAP (port {DefaultPort}) on a domain controller by the name its SPN carries, or name one in the setting that lists them.");
    }

    private string NamingContext(LdapConnection ldap) =>
        _namingContext ??= Text(Search(ldap, "", "(objectClass=*)", SearchScope.Base, "defaultNamingContext").Entries[0], "defaultNamingContext")
            ?? throw new KerberosException($"The directory of {domain} names no default naming context.");

    /// <summary>The domain's NetBIOS name (<c>CORP</c>), from the partitions of the configuration; the first label of the DNS name when the directory does not say.</summary>
    private string Netbios(LdapConnection ldap, string naming)
    {
        if (_netbios is not null) return _netbios;
        var configuration = Text(Search(ldap, "", "(objectClass=*)", SearchScope.Base, "configurationNamingContext").Entries[0], "configurationNamingContext");
        string? name = null;
        if (configuration is not null)
        {
            var partitions = Search(ldap, "CN=Partitions," + configuration, $"(&(nETBIOSName=*)(nCName={Escape(naming)}))", SearchScope.OneLevel, "nETBIOSName");
            if (partitions.Entries.Count > 0) name = Text(partitions.Entries[0], "nETBIOSName");
        }
        return _netbios = name ?? domain.Split('.')[0].ToUpperInvariant();
    }

    private SearchResponse Search(LdapConnection ldap, string root, string filter, SearchScope scope, params string[] attributes) =>
        (SearchResponse)ldap.SendRequest(new SearchRequest(root, filter, scope, attributes), _timeout);

    private static string? Text(SearchResultEntry entry, string attribute) =>
        entry.Attributes.Contains(attribute) && entry.Attributes[attribute].Count > 0 ? entry.Attributes[attribute].GetValues(typeof(string)).Cast<string>().FirstOrDefault() : null;

    private static byte[]? Bytes(SearchResultEntry entry, string attribute) => Values(entry, attribute).FirstOrDefault();

    private static IEnumerable<byte[]> Values(SearchResultEntry entry, string attribute) =>
        entry.Attributes.Contains(attribute) ? entry.Attributes[attribute].GetValues(typeof(byte[])).Cast<byte[]>() : [];

    private static string DomainPrefix(string sid) => sid[..(sid.LastIndexOf('-') + 1)];

    private static string HostOf(string kdc) => Split(kdc).Host;

    private static (string Host, int Port) Split(string server)
    {
        var colon = server.LastIndexOf(':');
        return colon > 0 && int.TryParse(server[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? (server[..colon], port) : (server, DefaultPort);
    }

    /// <summary>A value in an LDAP filter, with <c>\ * ( )</c> and NUL escaped (RFC 4515).</summary>
    internal static string Escape(string value) => Regex.Replace(value, @"[\\*()\0]", m => "\\" + ((int)m.Value[0]).ToString("x2", CultureInfo.InvariantCulture));

    private static string EscapeBytes(byte[] value) => string.Concat(value.Select(b => "\\" + b.ToString("x2", CultureInfo.InvariantCulture)));
}

/// <summary>Security identifiers as LDAP holds them (<c>objectSid</c>, <c>tokenGroups</c>): revision, sub-authority count, a 48-bit authority (big-endian), then 32-bit sub-authorities (little-endian).</summary>
public static class Sids
{
    /// <summary>A binary SID as text: <c>S-1-5-21-...</c>.</summary>
    public static string ToText(byte[] value)
    {
        long authority = 0;
        for (var i = 2; i < 8; i++) authority = (authority << 8) | value[i];
        var text = new StringBuilder($"S-{value[0]}-{authority}");
        for (var i = 0; i < value[1]; i++) text.Append('-').Append(BitConverter.ToUInt32(value, 8 + (i * 4)).ToString(CultureInfo.InvariantCulture));
        return text.ToString();
    }

    /// <summary>A SID's text as its binary form.</summary>
    public static byte[] ToBytes(string sid)
    {
        var parts = sid.Split('-');
        if (parts.Length < 3 || parts[0] != "S") throw new FormatException($"'{sid}' is not a security identifier.");
        var subs = parts[3..].Select(p => uint.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        var bytes = new byte[8 + (subs.Length * 4)];
        bytes[0] = byte.Parse(parts[1], CultureInfo.InvariantCulture);
        bytes[1] = (byte)subs.Length;
        var authority = long.Parse(parts[2], CultureInfo.InvariantCulture);
        for (var i = 7; i >= 2; i--) { bytes[i] = (byte)(authority & 0xff); authority >>= 8; }
        for (var i = 0; i < subs.Length; i++) BitConverter.TryWriteBytes(bytes.AsSpan(8 + (i * 4)), subs[i]);
        return bytes;
    }
}
