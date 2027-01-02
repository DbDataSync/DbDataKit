using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Web.Trust;

namespace DbDataKit.Host;

/// <summary>This machine's full host name, which the console knows a machine by unless <c>dbdatakit join --machine</c> names another.</summary>
public static class HostMachine
{
    public static string Name()
    {
        try
        {
            return Dns.GetHostEntry(Dns.GetHostName()).HostName;
        }
        catch (System.Net.Sockets.SocketException)
        {
            // recovery: a machine whose resolver does not know its own name is named by its short host name
            return Dns.GetHostName();
        }
    }
}

/// <summary>
/// The host of the console's machine joins its own console, so it holds a suite certificate of its own (<c>spiffe://&lt;trust domain&gt;/host/&lt;id&gt;</c>) and the
/// published policy, as a host that joined a console elsewhere with <c>dbdatakit join</c> does. Nobody types a command: when the host holds no
/// certificate and the console's container runs, the host has the console make a machine's token for the machine's full host name that names no
/// service (<c>setup invite host --machine --vault-node</c>, run in the console's container as the console's account), and spends it at the console's listener
/// for peers, published on this machine, under that name. The same command names the machine in the trust policy as the machine of the OpenBao node
/// of its one zone when the policy names no zones and no vault yet, so the policy the join brings back places the node here. The services beside the console keep joining it as they did (<see cref="ServiceJoins"/>); the host's certificate is for
/// what the host itself asks of the console: its policy, its renewals and its vault node's certificate.
/// Design: docs/host-service.md#the-host-of-the-consoles-machine
/// </summary>
public sealed class ConsoleMachineJoin(HostSettings settings, IServiceContainers platform, Func<ConsoleSigningKey> machineKey, string? machine = null,
    Func<Uri, string, string, string, ConsoleSigningKey, byte[], CancellationToken, Task<HostJoinAnswer>>? join = null)
{
    /// <summary>
    /// Where the host reaches the console's listener for peers: the machine's loopback address, at the port the console publishes it on. The host
    /// runs on the machine's own network, so the console's published port answers there.
    /// </summary>
    public static Uri ConsoleAt(int port) => new($"https://127.0.0.1:{port}");

    /// <summary>The machine's name the host joins under.</summary>
    public string Machine { get; } = machine ?? HostMachine.Name();

    /// <summary>
    /// Joins when the host holds no suite certificate: returns true when it holds one afterwards. <paramref name="console"/> is the console's running
    /// container.
    /// </summary>
    /// <exception cref="ServiceJoinException">The console's command failed, it refused the join, or what it answered could not be kept; the message says which.</exception>
    public async Task<bool> EnsureAsync(string console, CancellationToken cancel)
    {
        var folder = settings.SuiteTrust();
        using (var held = folder.Certificate())
            if (held is not null) return true;
        var (exit, stdout, stderr) = await platform.ExecAsync(console,
            [ServiceJoins.ConsoleProgram, "setup", "invite", "host", "--machine", Machine, "--vault-node", "--url", ServiceJoins.ConsoleAddress, "--minutes", ServiceJoins.TokenMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture), "--format", "json"], cancel);
        JsonNode? data;
        try { data = JsonNode.Parse(stdout)?["data"]; }
        catch (System.Text.Json.JsonException e) { throw new ServiceJoinException($"The console's `setup invite host` did not answer with JSON (exit {exit}): {stderr.Trim()}", e); }
        if (exit != 0 || (string?)data?["token"] is not { } token || (string?)data["suite_root"] is not { } root || (string?)data["console"] is not { } peers
            || !Uri.TryCreate(peers, UriKind.Absolute, out var peersAddress) || Thumbprints.Parse(root) is not { } thumbprint)
            throw new ServiceJoinException($"The console's `setup invite host` gave no machine's token the host can use (exit {exit}): {stderr.Trim()} {stdout.Trim()}");
        var address = ConsoleAt(peersAddress.Port);
        using var suiteKey = DbDataKit.Trust.SuiteCredential.NewKey();
        HostJoinAnswer answer;
        try
        {
            answer = await (join ?? Join)(address, thumbprint, token, Machine, machineKey(), DbDataKit.Trust.SuiteCredential.Request(suiteKey), cancel);
        }
        catch (HostJoinException e)
        {
            throw new ServiceJoinException($"The host of the console's machine did not join its console at {address}: {e.Message}", e);
        }
        if (answer.Suite is not { } issued) throw new ServiceJoinException($"The console at {address} answered the join of its own machine with no suite certificate.");
        try
        {
            await folder.KeepIssuedAsync(suiteKey, issued, "from the console's answer to the join of its own machine", address, cancel);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or DbDataKit.Trust.PublishedPolicyException)
        {
            throw new ServiceJoinException($"The console at {address} took this machine as {answer.Machine}, and the host could not keep its suite certificate in {folder.Folder}: {e.Message}", e);
        }
        return true;
    }

    private static Task<HostJoinAnswer> Join(Uri console, string thumbprint, string token, string machine, ConsoleSigningKey key, byte[] request, CancellationToken cancel) =>
        HostJoinClient.JoinAsync(console, thumbprint, token, machine, key, [], cancel, certificateRequest: request);
}
