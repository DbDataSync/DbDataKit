using System.Net;

namespace DbDataKit.Kerberos;

/// <summary>
/// Where a domain's KDCs are: the ones an administrator named, else the SRV records <c>_kerberos._tcp.&lt;domain&gt;</c> from the machine's name
/// servers (<c>/etc/resolv.conf</c>), in the order of their priority and weight, else the domain's own name, whose address records in Active
/// Directory are its domain controllers.
/// </summary>
public static class KdcLocator
{
    public static async Task<IReadOnlyList<string>> FindAsync(string domain, IReadOnlyList<string> named, CancellationToken ct)
    {
        if (named.Count > 0) return named;
        foreach (var server in NameServers())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var records = await DnsSrv.SrvAsync($"_kerberos._tcp.{domain}", server, TimeSpan.FromSeconds(5));
                if (records.Count > 0)
                    return [.. records.OrderBy(r => r.Priority).ThenByDescending(r => r.Weight).Select(r => r.Port == KdcClient.DefaultPort ? r.Target : $"{r.Target}:{r.Port}")];
            }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or IOException or OperationCanceledException or InvalidDataException or IndexOutOfRangeException or ArgumentException)
            {
                // this name server does not answer or knows no such records: the next one, then the domain's own name
            }
        }
        return [domain];
    }

    /// <summary>The name servers of <c>/etc/resolv.conf</c>; none where the file is missing (Windows).</summary>
    internal static IReadOnlyList<IPAddress> NameServers(string path = "/etc/resolv.conf")
    {
        if (!File.Exists(path)) return [];
        return [.. File.ReadAllLines(path)
            .Select(l => l.Split(' ', '\t', StringSplitOptions.RemoveEmptyEntries))
            .Where(f => f.Length >= 2 && f[0] == "nameserver" && IPAddress.TryParse(f[1], out _))
            .Select(f => IPAddress.Parse(f[1]))];
    }
}
