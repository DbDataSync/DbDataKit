using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Outbound;

/// <summary>
/// What the audit records for a refusal: when, which service, the operation and the destination, and for a connection that does not go where it says, the address it says (<paramref name="Stored"/>).
/// Never a path, a query, a login or a secret.
/// </summary>
public sealed record OutboundRefusal(DateTimeOffset At, string Service, string Operation, string Host, int Port, string? Stored = null);

/// <summary>Where a service writes its refusals to its audit; the host adapts it to the service's audit log.</summary>
public interface IOutboundAudit
{
    void Refused(OutboundRefusal refusal);
}

/// <summary>A destination the service added to its own list, and why (<c>the console this server joined</c>, <c>the telemetry endpoint</c>).</summary>
public sealed record OutboundAddition(string Reason, OutboundDestination Destination);

/// <summary>
/// The one door of a service's own code to the network: <see cref="Check(string, OutboundDestination)"/> before any connection, or a handler or connect helper that checks for it. A destination that is not on the
/// <see cref="List"/> is refused before anything connects, logged as a warning and written to the audit with the operation and the destination. The gate sees the code of the service itself: a program the
/// service starts (git, <c>dotnet restore</c>) opens its own connections, so the destinations of its operation are checked by the caller with <see cref="Check(string, OutboundDestination)"/> before it starts.
/// <para>
/// The list the gate checks is the <c>outbound:</c> setting (<see cref="Configured"/>) and the destinations the service adds itself (<see cref="Additions"/>): the console it joined and its telemetry endpoint, which a
/// person does not have to list. An edit of the setting while the service runs is applied with <see cref="Replace"/>; the additions stay.
/// </para>
/// </summary>
public sealed class OutboundGate(OutboundList list, string service, IOutboundAudit? audit = null, ILogger? logger = null, TimeProvider? time = null)
{
    private readonly Lock sync = new();
    private OutboundList configured = list;
    private List<OutboundAddition> additions = [];
    private OutboundList effective = list;

    /// <summary>What the gate checks: the setting and the additions. <see cref="OutboundList.Unrestricted"/> when the service has no setting.</summary>
    public OutboundList List => Volatile.Read(ref effective);

    /// <summary>The <c>outbound:</c> setting as it was read or last replaced, without the additions.</summary>
    public OutboundList Configured => Volatile.Read(ref configured);

    /// <summary>The destinations the service added itself, in the order it added them.</summary>
    public IReadOnlyList<OutboundAddition> Additions => Volatile.Read(ref additions);

    public string Service { get; } = service;

    /// <summary>Adds a destination the service itself needs, such as the console it joined; adding the same destination for the same reason twice changes nothing.</summary>
    public void Add(string reason, OutboundDestination destination)
    {
        lock (sync)
        {
            var addition = new OutboundAddition(reason, destination with { Host = OutboundDestination.NormalizeHost(destination.Host) });
            if (additions.Contains(addition)) return;
            additions = [.. additions, addition];
            Volatile.Write(ref effective, configured.With(additions.Select(a => a.Destination)));
        }
    }

    /// <summary>Adds the host and port of an absolute address (never its path); an address with no usable port adds nothing.</summary>
    public void Add(string reason, Uri address)
    {
        if (OutboundDestination.FromUri(address) is { } destination) Add(reason, destination);
    }

    /// <summary>
    /// Makes <paramref name="destinations"/> the additions of <paramref name="reason"/>, in place of those it had: for a set the service follows, such as the
    /// servers a console manages, where one that leaves the set leaves the list too. The additions of other reasons stay.
    /// </summary>
    public void Reset(string reason, IEnumerable<OutboundDestination> destinations)
    {
        ArgumentNullException.ThrowIfNull(destinations);
        lock (sync)
        {
            var kept = additions.Where(a => a.Reason != reason).ToList();
            foreach (var destination in destinations)
            {
                var addition = new OutboundAddition(reason, destination with { Host = OutboundDestination.NormalizeHost(destination.Host) });
                if (!kept.Contains(addition)) kept.Add(addition);
            }
            additions = kept;
            Volatile.Write(ref effective, configured.With(additions.Select(a => a.Destination)));
        }
    }

    /// <summary>Checks against <paramref name="replacement"/> from now on (the setting was edited); the additions stay.</summary>
    public void Replace(OutboundList replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        lock (sync)
        {
            Volatile.Write(ref configured, replacement);
            Volatile.Write(ref effective, replacement.With(additions.Select(a => a.Destination)));
        }
    }

    /// <summary>Whether the destination is on the list; nothing is logged or audited.</summary>
    public bool IsAllowed(OutboundDestination destination) => List.Allows(destination);

    /// <summary>Throws <see cref="OutboundRefusedException"/>, after logging and auditing it, when the destination is not on the list.</summary>
    public void Check(string operation, OutboundDestination destination)
    {
        if (List.Allows(destination)) return;
        var refusal = new OutboundRefusal((time ?? TimeProvider.System).GetUtcNow(), Service, operation, destination.Host, destination.Port);
        logger?.LogWarning("Outbound refused: the {Service} service may not connect to {Destination} for {Operation}.", Service, destination.ToString(), operation);
        try { audit?.Refused(refusal); }
        // recovery: the connection is refused all the same
        catch (Exception ex) { logger?.LogError(ex, "The outbound refusal of {Destination} for {Operation} could not be written to the audit.", destination.ToString(), operation); }
        throw new OutboundRefusedException(Service, operation, destination);
    }

    /// <summary>
    /// Refuses a connection whose secret names another address than the one stored with the connection (<paramref name="stored"/>, what the list was checked against): logs it, audits it naming both
    /// addresses, and throws <see cref="OutboundRefusedException"/>.
    /// </summary>
    public void RefuseMismatch(string operation, string connection, OutboundDestination stored, OutboundDestination actual)
    {
        var refusal = new OutboundRefusal((time ?? TimeProvider.System).GetUtcNow(), Service, operation, actual.Host, actual.Port, stored.ToString());
        logger?.LogWarning("Outbound refused: the connection {Connection} of the {Service} service names {Actual} in its secret and {Stored} in its definition ({Operation}).", connection, Service, actual.ToString(), stored.ToString(), operation);
        try { audit?.Refused(refusal); }
        // recovery: the connection is refused all the same
        catch (Exception ex) { logger?.LogError(ex, "The outbound refusal of {Destination} for {Operation} could not be written to the audit.", actual.ToString(), operation); }
        throw new OutboundRefusedException(Service, operation, actual,
            $"The connection '{connection}' was refused: its secret names {actual}, and the connection was saved with {stored}. Save the connection again so its address is read from the secret, then check that address is on the outbound list.");
    }

    public void Check(string operation, string host, int port) => Check(operation, new OutboundDestination(OutboundDestination.NormalizeHost(host), port));

    /// <summary>Checks an absolute address (its host and port, never its path or query); an address with no usable port is refused.</summary>
    public void Check(string operation, Uri address)
    {
        var destination = OutboundDestination.FromUri(address) ?? new OutboundDestination(address.IsAbsoluteUri ? OutboundDestination.NormalizeHost(address.Host) : "", 0);
        Check(operation, destination);
    }

    /// <summary>
    /// Checks the remote of a git operation. A folder on this machine passes (it opens no connection).
    /// </summary>
    public void CheckGitRemote(string operation, string remote)
    {
        if (OutboundDestination.FromGitRemote(remote) is { } destination) Check(operation, destination);
    }

    /// <summary>
    /// A handler for an <see cref="HttpClient"/> that checks every connection it opens, redirects included, before it connects. The destination is the one the handler connects to: behind a proxy that is the proxy.
    /// </summary>
    public SocketsHttpHandler CreateHttpHandler(string operation, SocketsHttpHandler? inner = null)
    {
        var handler = inner ?? new SocketsHttpHandler();
        handler.ConnectCallback = (context, cancellation) => ConnectAsync(operation, context.DnsEndPoint.Host, context.DnsEndPoint.Port, cancellation);
        return handler;
    }

    /// <summary>Checks, then opens a TCP connection and returns its stream; for a client that takes a stream, or a caller that connects by hand.</summary>
    public async ValueTask<Stream> ConnectAsync(string operation, string host, int port, CancellationToken cancellation = default)
    {
        Check(operation, host, port);
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new DnsEndPoint(host, port), cancellation).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

/// <summary>
/// The audit of a gate made before the service's audit exists (a gate the shared host needs before the service's container is built): refusals go to <see cref="Target"/> once the service
/// sets it. A refusal before then is logged by the gate and not audited.
/// </summary>
public sealed class OutboundAuditLater : IOutboundAudit
{
    private IOutboundAudit? target;

    /// <summary>Where refusals go from now on.</summary>
    public IOutboundAudit? Target
    {
        get => Volatile.Read(ref target);
        set => Volatile.Write(ref target, value);
    }

    public void Refused(OutboundRefusal refusal) => Target?.Refused(refusal);
}

/// <summary>The reasons and operations the suite's shared host code names on the gate.</summary>
public static class OutboundReasons
{
    /// <summary>The addition of the console a server joined (or is joining).</summary>
    public const string Console = "the console this server joined";

    /// <summary>The addition of a server a console manages.</summary>
    public const string ManagedServer = "a server this console manages";

    /// <summary>The addition of the telemetry endpoint of the <c>telemetry:</c> section.</summary>
    public const string Telemetry = "the telemetry endpoint";

    public const string JoinOperation = "console.join";
    public const string TelemetryOperation = "telemetry.export";

    /// <summary>A restore of NuGet packages: an integration's build, a Sync draft's libraries and drivers.</summary>
    public const string NuGetRestoreOperation = "nuget.restore";

    /// <summary>A download of a dependency an integration project declares in <c>downloaded-dependencies.yaml</c>, for its build.</summary>
    public const string DependencyDownloadOperation = "dependency.download";
}

public static class OutboundGateExtensions
{
    /// <summary>
    /// Registers the service's gate. The audit sink is the <see cref="IOutboundAudit"/> the host registered, when it did. <paramref name="configure"/> runs once the gate is made, to add the destinations the service needs itself.
    /// </summary>
    public static IServiceCollection AddOutboundGate(this IServiceCollection services, OutboundList list, string service, Action<OutboundGate>? configure = null) =>
        services.AddSingleton(sp =>
        {
            var gate = new OutboundGate(list, service, sp.GetService<IOutboundAudit>(), sp.GetService<ILoggerFactory>()?.CreateLogger("DbDataKit.Outbound"), sp.GetService<TimeProvider>());
            configure?.Invoke(gate);
            return gate;
        });

    /// <summary>The named client's connections go through the service's <see cref="OutboundGate"/> under <paramref name="operation"/> (for example <c>nuget.restore</c>).</summary>
    public static IHttpClientBuilder AddOutboundGate(this IHttpClientBuilder builder, string operation) =>
        builder.ConfigurePrimaryHttpMessageHandler(sp => sp.GetRequiredService<OutboundGate>().CreateHttpHandler(operation));
}
