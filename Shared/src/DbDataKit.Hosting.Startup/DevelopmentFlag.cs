namespace DbDataKit.Hosting.Startup;

/// <summary>
/// The development flag of <c>server run</c> (<c>--development</c>): a server started with it treats every request that brings no credentials as the
/// development administrator, a person every server of the suite names the same way, so nobody signs in to a development instance on this machine.
/// The folder step refuses the flag, naming it, when a listener is not a loopback address or when the process runs as a service (a systemd unit or a
/// Windows service), since either would give that person to whoever reaches the server.
/// </summary>
public static class DevelopmentFlag
{
    /// <summary>The flag on the command line.</summary>
    public const string Flag = "--development";

    /// <summary>The flag's name as a command line parser takes it, without the dashes.</summary>
    public const string FlagName = "development";

    /// <summary>Whether the server binds only a loopback address for <paramref name="listen"/>: <c>localhost</c>, <c>127.0.0.0/8</c> or <c>::1</c>.</summary>
    public static bool IsLoopback(Uri listen) => System.Net.IPAddress.IsLoopback(ListenPorts.AddressOf(listen));

    /// <summary>
    /// Why the flag is refused for a server with these listeners, or null when it is not: the first listener that is not on a loopback address, or the
    /// service manager the process runs under (<paramref name="service"/>, such as <c>a systemd unit</c>; null when it runs from a shell).
    /// </summary>
    public static StartupStepException? Refusal(IEnumerable<Uri> listens, string? service)
    {
        ArgumentNullException.ThrowIfNull(listens);
        if (service is not null)
            return StartupStepException.Development($"The server runs as {service}.", new StartupFact("Runs as", service));
        foreach (var listen in listens)
            if (!IsLoopback(listen))
                return StartupStepException.Development($"The server would listen on {listen.GetLeftPart(UriPartial.Authority)}, which is not a loopback address.", new StartupFact("Listener", listen.GetLeftPart(UriPartial.Authority)));
        return null;
    }

    /// <summary>Throws the refusal of <see cref="Refusal"/>, if there is one.</summary>
    /// <exception cref="StartupStepException">The flag does not belong on this server; the message names it.</exception>
    public static void Check(IEnumerable<Uri> listens, string? service)
    {
        if (Refusal(listens, service) is { } refusal) throw refusal;
    }
}
