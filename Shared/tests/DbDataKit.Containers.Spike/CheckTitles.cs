namespace DbDataKit.Containers.Spike;

/// <summary>What each check of the spike checks, as README.md's table names it.</summary>
public static class CheckTitles
{
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["S01"] = "The machine: Windows, WSL and wslc, the domain, virtualization, Defender",
        ["S02"] = "A session from the spike's service under a virtual account, with its data folder's access list",
        ["S03"] = "The service started at boot with nobody signed in",
        ["S04"] = "The service's process restarted: whether the containers survived and the session came back",
        ["S05"] = "wsl --shutdown and a restart of WSLService: the session's end is seen and it comes back",
        ["S06"] = "Two service images with different users: each container runs as its image's user",
        ["S07"] = "A volume per service, owned by the image's user, kept across a session restart, apart from the other service",
        ["S08"] = "A host folder mounted for configuration: both directions, owner and mode inside, small-file speed",
        ["S09"] = "Two containers over container networking by name, and over a Unix socket on a shared volume",
        ["S10"] = "A folder per run: a volume per run (twenty times), and a socket in a per-run host folder",
        ["S11"] = "A container's capabilities, seccomp, AppArmor, no_new_privs, root, and setuid files",
        ["S12"] = "One container exhausting the session's memory",
        ["S13"] = "Host loopback: a container reaches a listener on the host's 127.0.0.1, and what else it reaches",
        ["S14"] = "Outbound: DNS, TCP to the domain controllers, SQL Server and a web address, and the proxy",
        ["S15"] = "The front: a signed header with the client's address, and an unsigned request to the container's port",
        ["S16"] = "The front with Windows sign-in from the second machine: Kerberos, NTLM, the person and their SIDs",
        ["S17"] = "Throughput through the front and directly: a download and an HTTP/2 gRPC stream",
        ["S18"] = "The client address a container sees on a port wslc publishes, from the second machine",
        ["S19"] = "A keytab made from the service account's password in a container, kinit -k, and the ticket's encryption type",
        ["S20"] = "With that ticket from .NET in the container: SQL Server, PostgreSQL, HTTP Negotiate, LDAP tokenGroups",
        ["S21"] = "A Negotiate endpoint in a container accepting a person's ticket for HTTP/<name>, with groups from LDAP",
        ["S23"] = "S19 to S21 under Docker on Linux",
        ["S24"] = "The soak: health, clock difference and memory, every minute",
        ["S25"] = "The host channel with host loopback off: a relay per container, two networks, and a run reaching the Runner through the host",
    };

    public static string Of(string id) => All.TryGetValue(id, out var title) ? title : id;
}
