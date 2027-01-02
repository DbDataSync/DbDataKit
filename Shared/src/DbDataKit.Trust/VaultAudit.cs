namespace DbDataKit.Trust;

/// <summary>
/// What an administrator chooses about the audit logs of the zones' OpenBao nodes, kept in the console's configuration repository
/// (<c>vault-audit.yaml</c>) and given to the host of each node: how many days each node keeps its log, and the syslog server each host sends a copy
/// to. A host uses the settings it was last given while the console is down.
/// Design: docs/vaults.md#the-audit-log
/// </summary>
/// <param name="Days">How many days each node keeps its log.</param>
/// <param name="Syslog">The syslog server a copy is sent to, <c>tcp://host:port</c> or <c>tls://host:port</c>; null for no copy.</param>
/// <param name="SyslogCa">The certificate (PEM) a <c>tls://</c> server's certificate must chain to; null for the machine's own authorities.</param>
public sealed record VaultAuditSettings(int Days = VaultAuditSettings.DefaultDays, string? Syslog = null, string? SyslogCa = null)
{
    /// <summary>The days a node keeps its log when nothing else is chosen.</summary>
    public const int DefaultDays = 30;

    /// <summary>The fewest days that can be chosen, so that a change made by a taken-over console cannot remove last week's log.</summary>
    public const int MinDays = 7;

    /// <summary>The most days that can be chosen.</summary>
    public const int MaxDays = 3650;

    /// <summary>The settings when nothing was chosen.</summary>
    public static VaultAuditSettings Default { get; } = new();

    /// <summary>Why these settings cannot be used, or null when they can.</summary>
    public string? Problem()
    {
        if (Days is < MinDays or > MaxDays) return $"'days' is from {MinDays} to {MaxDays}, and it is {Days}";
        if (Syslog is null) return SyslogCa is null ? null : "'syslog_ca' is given with no 'syslog' server";
        if (SyslogAddress(Syslog) is not { } address) return $"'syslog' is tcp://host:port or tls://host:port, and it is '{Syslog}'";
        if (SyslogCa is null) return null;
        if (!address.Tls) return "'syslog_ca' is used by a tls:// server only";
        try
        {
            var chain = new System.Security.Cryptography.X509Certificates.X509Certificate2Collection();
            chain.ImportFromPem(SyslogCa);
            return chain.Count == 0 ? "'syslog_ca' holds no certificate" : null;
        }
        catch (System.Security.Cryptography.CryptographicException e)
        {
            // recovery: the problem is the answer, naming why
            return $"'syslog_ca' is not a certificate in PEM form: {e.Message}";
        }
    }

    /// <summary>The server of <paramref name="syslog"/>, or null when it is not <c>tcp://host:port</c> or <c>tls://host:port</c>.</summary>
    public static (bool Tls, string Host, int Port)? SyslogAddress(string syslog) =>
        Uri.TryCreate(syslog, UriKind.Absolute, out var uri) && uri.Scheme is "tcp" or "tls" && uri.Host.Length > 0 && uri.Port is > 0 and <= 65535
            && uri.PathAndQuery is "/" or "" && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0
            ? (uri.Scheme == "tls", uri.Host.Trim('[', ']'), uri.Port)
            : null;
}

/// <summary>One request the audit log records, as the log's search answers it.</summary>
/// <param name="Time">When the server answered it, as the log writes it.</param>
/// <param name="Name">The suite name of the certificate the caller signed in with (<c>spiffe://suite.example.com/runner/eu/rn1</c>), empty for a caller that
/// signed in no other way or not at all.</param>
/// <param name="CommonName">The certificate's common name (<c>runner rn1</c>).</param>
/// <param name="Role">The role of the certificate sign-in that took it.</param>
/// <param name="Serial">The certificate's serial number, as the signer's records have it.</param>
/// <param name="Operation">What was done: <c>read</c>, <c>update</c>, <c>delete</c>, <c>list</c>.</param>
/// <param name="Path">The path of the API, which names the secret read.</param>
/// <param name="Allowed">False when the server refused the request.</param>
/// <param name="Error">What the server answered a failed request with.</param>
/// <param name="RemoteAddress">The address the request came from.</param>
public sealed record VaultAuditEntry(string Time, string Name, string CommonName, string Role, string Serial, string Operation, string Path, bool Allowed,
    string? Error, string? RemoteAddress);

/// <summary>A search of one node's audit log.</summary>
/// <param name="Certificate">A part of the certificate's suite name or common name, in any letter case; empty or null for every request.</param>
/// <param name="From">The earliest time; null for a day before <paramref name="To"/>.</param>
/// <param name="To">The latest time; null for now.</param>
/// <param name="Limit">The most entries, the newest first; at most <see cref="MaxEntries"/>.</param>
public sealed record VaultAuditQuery(string? Certificate = null, DateTimeOffset? From = null, DateTimeOffset? To = null, int Limit = VaultAuditQuery.DefaultEntries)
{
    /// <summary>The entries a search answers when it names no limit.</summary>
    public const int DefaultEntries = 200;

    /// <summary>The most entries one search answers.</summary>
    public const int MaxEntries = 500;
}

/// <summary>The answer of a search: the node searched and its entries, newest first; <paramref name="Truncated"/> when there were more.</summary>
public sealed record VaultAuditFound(string Zone, string Node, IReadOnlyList<VaultAuditEntry> Entries, bool Truncated);
