using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using DbDataKit.Hosting.Startup;

namespace DbDataOdbcProxy;

/// <summary>
/// Which of the proxy's two programs this is, where it keeps its folder and the addresses it listens on.
/// Design: docs/odbc-proxy.md#the-proxy-as-a-windows-service
/// </summary>
public static partial class ProxyProgram
{
    public static string Version { get; } =
        (typeof(ProxyProgram).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    /// <summary>The program this process is: the 64-bit one in a 64-bit process, the 32-bit one in a 32-bit process.</summary>
    public static SuiteService Current => Environment.Is64BitProcess ? SuiteServices.OdbcProxy64 : SuiteServices.OdbcProxy32;

    /// <summary>The name of the data root variable every DbDataKit program reads (<c>DBDATAKIT_DATA</c>).</summary>
    public const string DataRootVariable = DbDataKit.State.SuiteEnvironment.DataRootVariable;

    /// <summary>
    /// The folder the program uses when <c>--repo</c> names none: <c>&lt;DBDATAKIT_DATA&gt;\proxy-x64</c> when the variable is set (a Scoop install sets it
    /// for the machine), else the machine's folder, <c>C:\ProgramData\DbDataKit\proxy-x64</c>.
    /// </summary>
    public static string DefaultFolder(SuiteService service, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        return environment(DataRootVariable) is { } root && !string.IsNullOrWhiteSpace(root)
            ? Path.Combine(root, service.DataFolder)
            : SuiteServices.MachineDataFolder(service);
    }

    /// <summary>The management API's address when nothing configures one: every address of the machine, because the console that manages the proxy is on another machine.</summary>
    public static Uri DefaultListen(SuiteService service) => new($"https://0.0.0.0:{service.Ports.Start}");

    /// <summary>The top-level key of <c>server.yaml</c> that holds the Flight listener's address, pinned at the first start like <c>listen:</c>.</summary>
    public const string FlightKey = DbDataKit.Trust.JoinedProxy.FlightListenSetting;

    /// <summary>
    /// The Flight listener's address: the <c>flight_listen:</c> line of <paramref name="settingsFile"/>, else the management API's host with the first
    /// port of the program's block that is not the management API's port and can be bound. A chosen one is pinned by <see cref="PinFlight"/> once the
    /// proxy listens on it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The line is not an https address with a port, or no port of the block is free; the message names the file or the block.</exception>
    public static (Uri Address, bool Chosen) ResolveFlight(SuiteService service, string settingsFile, ListenChoice management, IReadOnlyList<PortRange> excluded,
        Func<IPAddress, int, bool>? canBind = null)
    {
        if (ReadFlight(settingsFile) is { } pinned) return (pinned, false);
        var others = management.Ports.ToHashSet();
        var address = ListenPorts.AddressOf(management.Address);
        var port = ListenPorts.Choose(service.Ports, address, excluded, (a, p) => !others.Contains(p) && (canBind ?? ListenPorts.CanBind)(a, p))
            ?? throw new InvalidOperationException($"No port of {service.Program}'s block {service.Ports} is free for its Flight listener; name one with '{FlightKey}: https://0.0.0.0:<port>' in {settingsFile}.");
        return (new UriBuilder(management.Address) { Port = port, Path = "" }.Uri, true);
    }

    /// <summary>The <c>flight_listen:</c> line of the settings file, or null when it has none.</summary>
    public static Uri? ReadFlight(string settingsFile)
    {
        if (!File.Exists(settingsFile)) return null;
        var found = FlightLine().Match(File.ReadAllText(settingsFile));
        if (!found.Success) return null;
        var text = found.Groups["url"].Value.Trim('"', '\'');
        return Uri.TryCreate(text, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps && !url.IsDefaultPort
            ? url
            : throw new InvalidOperationException($"{settingsFile}: '{FlightKey}: {text}' is not an https address with a port, such as https://0.0.0.0:7881.");
    }

    /// <summary>Writes the Flight listener's address to the settings file, so the next start listens on the same port.</summary>
    public static void PinFlight(string settingsFile, Uri address)
    {
        var existing = File.Exists(settingsFile) ? File.ReadAllText(settingsFile) : "";
        if (FlightLine().IsMatch(existing)) return;
        var line = $"# The address of the Flight listener the services read through, chosen at the first start. Change it to move the listener; --flight-listen overrides it.\n{FlightKey}: {address.GetLeftPart(UriPartial.Authority)}\n";
        File.WriteAllText(settingsFile, existing.Length == 0 || existing.EndsWith('\n') ? existing + line : existing + "\n" + line);
    }

    [GeneratedRegex(@"^flight_listen:[ \t]*(?<url>\S+)[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex FlightLine();
}
