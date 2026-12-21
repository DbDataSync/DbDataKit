using System.Text.Json.Nodes;
using DbDataKit.Web.Trust;
using DbDataKit.Secrets.Store;

namespace DbDataKit.Server;

/// <summary>A name the front of the console's machine answers on and the fingerprint (lowercase hex SHA-256) of the certificate it serves for it.</summary>
public sealed record FrontServed(string Name, string Fingerprint);

/// <summary>
/// The certificates the host on Windows serves in front of this console, as the host gives them in its configuration report (<c>machine.front</c>).
/// A client on another machine reaches the console through that front and is served the front's certificate, not the console's own, so a join command
/// for such a client names the front's certificate, and a join pinned to it is accepted. A console on Linux, or outside a host, has no front, and every
/// join names and checks its own certificate. The list is asked of the host at most once a minute.
/// Design: docs/host-service.md#the-configuration-report
/// </summary>
/// <param name="ask">Asks the host for its configuration report; null when the console runs outside a host.</param>
/// <param name="clock">The clock the list's age is measured by.</param>
public sealed class ConsoleFront(Func<JsonObject>? ask, TimeProvider? clock = null)
{
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private (DateTimeOffset At, IReadOnlyList<FrontServed> Served)? _last;

    /// <summary>The front of this process: the host the endpoint the host gave its container names, if any.</summary>
    public static ConsoleFront FromEnvironment() =>
        Environment.GetEnvironmentVariable(HostApiProtocol.VariableName) is { Length: > 0 } endpoint
            ? new ConsoleFront(() => HostApiProtocol.GetConfig(endpoint, TimeSpan.FromSeconds(5)))
            : new ConsoleFront(null);

    /// <summary>
    /// The certificates the front serves; none when the console has no front, and none when the host cannot be asked now (a join then names the
    /// console's own certificate, as a console without a front does).
    /// </summary>
    public IReadOnlyList<FrontServed> Served()
    {
        if (ask is null) return [];
        var now = _clock.GetUtcNow();
        lock (_gate)
            if (_last is { } last && now - last.At < Fresh) return last.Served;
        IReadOnlyList<FrontServed> served;
        try
        {
            served = Read(ask());
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or System.Net.Sockets.SocketException or TimeoutException)
        {
            served = [];
        }
        lock (_gate) _last = (now, served);
        return served;
    }

    /// <summary>
    /// The fingerprint of the certificate a client that reaches the console at <paramref name="name"/> is served: the front's certificate for that
    /// name, else the front's first certificate (which it serves for any other name), or null when the console has no front.
    /// </summary>
    public string? FingerprintFor(string? name)
    {
        var served = Served();
        if (served.Count == 0) return null;
        return (name is null ? null : served.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)))?.Fingerprint ?? served[0].Fingerprint;
    }

    /// <summary>The certificates of the host's report <paramref name="report"/>; an entry that is not a name and a thumbprint is left out.</summary>
    public static IReadOnlyList<FrontServed> Read(JsonObject report) =>
        report["machine"]?["front"] is not JsonArray front ? [] :
        [.. front.OfType<JsonObject>()
            .Select(c => (Name: c["name"] is JsonValue n && n.TryGetValue<string>(out var name) ? name : null,
                Hex: c["thumbprint"] is JsonValue t && t.TryGetValue<string>(out var thumbprint) ? Thumbprints.Parse(thumbprint) : null))
            .Where(c => c.Name is not null && c.Hex is not null)
            .Select(c => new FrontServed(c.Name!, c.Hex!))];
}
