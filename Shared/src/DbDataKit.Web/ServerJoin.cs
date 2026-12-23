using System.Net;
using System.Text.Json;
using DbDataKit.State;

namespace DbDataKit.Web.Trust;

/// <summary>A join the server's join step could not make: <see cref="Console"/> is the console's address from the join request, <see cref="Answer"/> what it said when it refused (null when it did not answer).</summary>
public sealed class ServerJoinException(string console, string message, string? answer, Exception inner) : Exception(message, inner)
{
    public string Console { get; } = console;

    public string? Answer { get; } = answer;
}

/// <summary>
/// The join step of a server's start: when <c>join-request.yaml</c> is in its data folder, the server joins the console it names (<see cref="JoinClient"/>),
/// keeps the suite certificate the console issued for a key it made and the policy that came with it (<see cref="DbDataKit.Trust.SuiteTrustFolder"/>),
/// and deletes the request. From then on the server takes the console's calls by the console's suite certificate and the key in the policy. The server's HTTPS listener
/// is already up, so it answers the console's callback (<see cref="JoinCallbackEndpoint"/>) during the join. A join that is refused or cannot be made
/// leaves the request in place and throws <see cref="ServerJoinException"/>, so the start fails naming the console and its answer.
/// Design: docs/suite-trust.md#joining
/// </summary>
public static class ServerJoin
{
    /// <summary>Where the join request of a server whose data folder is <paramref name="dataFolder"/> is.</summary>
    public static string RequestPath(string dataFolder) => Path.Combine(dataFolder, JoinRequestFile.FileName);

    /// <summary>
    /// The address the console calls a server back at, from the address it listens on: a listener on every address (<c>0.0.0.0</c>, <c>[::]</c>,
    /// <c>*</c>, <c>+</c>) is called at this machine's name; any other is called as it is.
    /// </summary>
    public static Uri AddressFor(Uri listen) =>
        listen.Host is "0.0.0.0" or "[::]" or "::" or "*" or "+" ? new UriBuilder(listen) { Host = Dns.GetHostName(), Path = "" }.Uri : new Uri(listen.GetLeftPart(UriPartial.Authority));

    /// <summary>
    /// Joins the console when a join request waits; null when there is none. <paramref name="self"/> is asked only when there is a request, so a server
    /// that has none does not make a key for nothing. <c>keep</c> keeps what the console handed over about the server's group (its key, its ports) before the
    /// server keeps its certificate; when it fails, the token is spent, so the request is deleted and the join fails naming what could not be kept. The
    /// server makes the key of its suite certificate and keeps the certificate the console issues in <c>trust</c>.
    /// </summary>
    /// <exception cref="JoinRequestFileException">The request cannot be used; the message names the file.</exception>
    /// <exception cref="ServerJoinException">The console refused the join, or could not be reached.</exception>
    public static async Task<JoinedConsole?> RunAsync(string dataFolder, Func<JoiningServer> self, PendingJoins pending, DbDataKit.Trust.SuiteTrustFolder trust,
        CancellationToken ct = default, TimeSpan? timeout = null, Action<JoinedConsole>? keep = null, DbDataKit.Outbound.OutboundGate? outbound = null)
    {
        var path = RequestPath(dataFolder);
        // the console this server joined earlier is on its outbound list: it renews its certificate and fetches the policy there
        if (outbound is not null && trust.Console() is { } joinedEarlier) outbound.Add(DbDataKit.Outbound.OutboundReasons.Console, joinedEarlier);
        if (JoinRequestFile.Read(path) is not { } file) return null;
        JoinedConsole joined;
        var console = JoinRequestFile.Text(file.Console);
        // the console a server joins is on its outbound list without being listed: the join goes through the gate, and the list shows it
        outbound?.Add(DbDataKit.Outbound.OutboundReasons.Console, file.Console);
        var me = self();
        // the name the pair command was given is the one the console lists the server under; without one the server gives its machine's name
        if (file.Name is { } name) me = me with { Name = name };
        // a server that joined before serves the suite certificate it holds (SuiteListener), not the one it served before its first join, so the
        // console's callback pins that one: a container made again at an upgrade joins again under the certificate it presents
        using (var held = trust.Certificate())
            if (held is not null) me = me with { CertificateFingerprint = DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(held) };
        // the key of the server's suite certificate is made here and never leaves the server; only its request is sent
        using var suiteKey = DbDataKit.Trust.SuiteCredential.NewKey();
        me = me with { CertificateRequest = DbDataKit.Trust.SuiteCredential.Request(suiteKey) };
        try { joined = await JoinClient.JoinAsync(file, me, pending, ct, timeout: timeout, outbound: outbound).ConfigureAwait(false); }
        catch (JoinFailedException ex) { throw new ServerJoinException(console, ex.Message, ex.Answer, ex); }
        try
        {
            keep?.Invoke(joined);
            if (joined.Suite is not { } issued) throw new InvalidDataException("the console's answer carried no suite certificate");
            await trust.KeepIssuedAsync(suiteKey, issued, "from the console's answer to the join", file.Console, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            JoinRequestFile.Delete(path);
            throw new ServerJoinException(console, $"{console} accepted the join, but this server could not keep what it handed over about its group {joined.Group ?? me.InstanceId} and its suite certificate: {ex.Message} " +
                "The join token is used; make a new command on the console once this is fixed.", null, ex);
        }
        JoinRequestFile.Delete(path);
        return joined;
    }
}
