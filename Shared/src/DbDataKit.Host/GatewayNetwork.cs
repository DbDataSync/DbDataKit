using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DbDataKit.Hosting.Startup;
using DbDataKit.Outbound;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Host;

/// <summary>
/// The names of the gateway network (<c>network: gateway</c>): its networks, the sidecar's container and interfaces, and the name a service reaches
/// the machine at.
/// Design: docs/host-service.md#the-gateway-network
/// </summary>
public static class GatewayNetwork
{
    /// <summary>The name a service reaches the machine's own ports at, through the sidecar, when its list allows them.</summary>
    public const string MachineName = "host.internal";

    /// <summary>The service the sidecar's container carries in its label, and the last part of its name: <c>dbdatakit-egress</c>.</summary>
    public const string Service = "egress";

    /// <summary>What a person calls the egress sidecar: <c>egress sidecar</c>.</summary>
    public const string Word = "egress sidecar";

    /// <summary>The sidecar's interface on its network toward the machine and beyond.</summary>
    public const string OutsideInterface = "outside";

    /// <summary>
    /// The version of the settings the host gives the sidecar (<see cref="EgressSidecar.Input"/>), their first line. The sidecar's program refuses
    /// settings of another version, so a sidecar image of another release fails naming both versions instead of reading them wrongly.
    /// </summary>
    public const int SettingsVersion = 1;

    /// <summary>The sidecar's program in its image, which puts the host's settings for it in force.</summary>
    public static IReadOnlyList<string> ApplyCommand { get; } = ["dbdatakit-egress", "apply"];

    /// <summary>The sidecar's network toward the machine: <c>dbdatakit-egress</c>.</summary>
    public static string OutsideNetworkOf(string prefix) => $"{prefix}-{Service}";

    /// <summary>A service's own network, which it shares with the sidecar alone and whose gateway is the sidecar: <c>dbdatakit-egress-runner</c>.</summary>
    public static string NetworkOf(string prefix, string service) => $"{prefix}-{Service}-{service}";

    /// <summary>
    /// A network with no route out between two of the host's containers: <c>dbdatakit-internal-console-runner</c>. Its name differs from the network
    /// of the same pair under <c>network: relay</c>, which does route out, so a host that changes its setting never reuses one for the other.
    /// </summary>
    public static string InternalNetworkOf(string prefix, string a, string b) => $"{prefix}-internal-{a}-{b}";

    /// <summary>The sidecar's interface on a service's own network: <c>svc-runner</c>.</summary>
    public static string InterfaceOf(string service) => $"svc-{service}";

    /// <summary>
    /// The sidecar's hardware address on a service's network, made from the gateway address it takes there (<c>02:dd:ac:19:00:01</c> for
    /// 172.25.0.1). A new sidecar keeps the address of the one before, so the services' kernels, which remember the gateway's hardware address,
    /// reach the new one at once.
    /// </summary>
    public static string MacOf(string gateway)
    {
        var bytes = IPAddress.Parse(gateway).GetAddressBytes();
        return "02:dd:" + string.Join(':', bytes.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
    }

    /// <summary>
    /// The networks a service joins with the gateway network: its own network first, then one with no route out for each service it calls or is
    /// called by among <paramref name="running"/>. A service whose partners run on other machines has its own network only.
    /// </summary>
    public static IReadOnlyList<string> NetworksOf(string prefix, SuiteService service, IReadOnlyCollection<SuiteService> running) =>
        [NetworkOf(prefix, HostedService.NameOf(service)), .. PairsOf(service, running).Select(p => InternalNetworkOf(prefix, p.A, p.B))];

    /// <summary>
    /// The pairs <paramref name="service"/> calls or is called by among <paramref name="running"/>, each as the two services' short names in the
    /// order of the network's name: the members of the network with no route out between them.
    /// </summary>
    public static IReadOnlyList<(string A, string B)> PairsOf(SuiteService service, IReadOnlyCollection<SuiteService> running) =>
    [
        .. ServicePairs.All
            .Where(p => (p.A == service || p.B == service) && running.Contains(p.A) && running.Contains(p.B))
            .Select(p => (HostedService.NameOf(p.A), HostedService.NameOf(p.B))),
    ];
}

/// <summary>
/// The egress sidecar's container as the host asks for it: the release's image as root with NET_ADMIN as its one capability, a read-only root, an
/// in-memory <c>/tmp</c> and <c>/run</c>, forwarding on in its own network namespace, the outside network and each service's own network under
/// fixed interface names, and the ports the services publish, which reach them through it.
/// </summary>
/// <param name="Name">The container's name (<c>dbdatakit-egress</c>).</param>
/// <param name="Image">The pinned image.</param>
/// <param name="Outside">The outside network.</param>
/// <param name="Services">Each service's own network, with the sidecar's interface and hardware address there.</param>
/// <param name="Publish">The ports published on the machine's addresses, each the port of the service that publishes it.</param>
/// <param name="Host">The host's prefix, the value of its label.</param>
public sealed record EgressContainerSpec(string Name, string Image, string Outside, IReadOnlyList<EgressAttachment> Services, IReadOnlyList<int> Publish, string Host)
{
    /// <summary>
    /// The settings the sidecar is given (<see cref="EgressSidecar.Input"/>). They are part of the fingerprint, so a change of a service's list makes
    /// a new sidecar, which starts with empty sets.
    /// </summary>
    public string Settings { get; init; } = "";

    /// <summary>The labels the container carries: the host's mark, the service <c>egress</c> and the fingerprint.</summary>
    public IReadOnlyDictionary<string, string> Labels => new Dictionary<string, string>
    {
        [ServiceContainerSpec.HostLabel] = Host,
        [ServiceContainerSpec.ServiceLabel] = GatewayNetwork.Service,
        [ServiceContainerSpec.FingerprintLabel] = Fingerprint,
    };

    /// <summary>A hash of everything the spec asks for; a container of another fingerprint is replaced.</summary>
    public string Fingerprint =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize<object[]>([Name, Image, Outside, Services, Publish, Host, Settings]))))[..32];
}

/// <summary>The sidecar on one service's own network.</summary>
/// <param name="Service">The service's short name.</param>
/// <param name="Network">The service's own network.</param>
/// <param name="Interface">The sidecar's interface there (<c>svc-runner</c>).</param>
/// <param name="MacAddress">The sidecar's hardware address there (<see cref="GatewayNetwork.MacOf"/>).</param>
public sealed record EgressAttachment(string Service, string Network, string Interface, string MacAddress);

/// <summary>
/// The egress sidecar of the gateway network and its networks. Before the services start, the host makes the outside network, each service's own
/// network and the networks with no route out, then starts the sidecar from the image the settings name and gives it the services' lists. Once a
/// service (re)starts, the host gives the sidecar its settings again, so the ports the service publishes reach its new address.
/// Design: docs/host-service.md#the-gateway-network
/// </summary>
public sealed class EgressSidecar(HostSettings settings, IServiceContainers platform, EgressLists lists, ILogger? log = null)
{
    private readonly ILogger log = log ?? NullLogger.Instance;
    private readonly Dictionary<string, NetworkAddress> networks = new(StringComparer.Ordinal);
    private NetworkAddress? outside;

    /// <summary>The sidecar's container name: <c>dbdatakit-egress</c>.</summary>
    public string ContainerName => $"{settings.Prefix}-{GatewayNetwork.Service}";

    /// <summary>Whether the networks are made (<see cref="PrepareAsync"/>).</summary>
    public bool Prepared => outside is not null;

    /// <summary>
    /// Why the gateway network cannot be built on this platform at all (its kind or version, or no image named), or null. While it is set, the host
    /// starts no service: a service started on networks the platform did not make as asked could reach the outside past the sidecar.
    /// </summary>
    public string? Blocked { get; private set; }

    /// <summary>
    /// Makes the networks of the gateway network: the outside network, each service's own network and, among the services this machine runs, one
    /// network with no route out per pair that calls each other and, with a state container, per service and the state container. Returns false,
    /// with the reason in <see cref="Blocked"/> or logged, when they could not be made.
    /// </summary>
    public async Task<bool> PrepareAsync(CancellationToken cancel)
    {
        if (settings.Egress is null)
        {
            Blocked = "the settings name no image for the egress sidecar (`egress`), which network: gateway needs";
            return false;
        }
        if (platform is not IContainerNetworks made)
        {
            Blocked = $"the container platform {platform.Name} cannot carry the gateway network";
            return false;
        }
        try
        {
            if (await made.GatewayProblemAsync(cancel) is { } problem)
            {
                Blocked = problem;
                return false;
            }
            var prefix = settings.Prefix;
            outside = await made.EnsureNetworkAsync(new ContainerNetworkSpec(GatewayNetwork.OutsideNetworkOf(prefix), ContainerNetworkKind.Outside, prefix), cancel);
            var running = settings.Services.Select(s => s.Service).ToList();
            foreach (var service in settings.Services)
            {
                // each network names its members in a fixed order: on a platform whose networks have no DNS server for them, their addresses
                networks[service.Name] = await made.EnsureNetworkAsync(new ContainerNetworkSpec(GatewayNetwork.NetworkOf(prefix, service.Name), ContainerNetworkKind.Egress, prefix)
                {
                    Members = [GatewayNetwork.Service, service.Name],
                }, cancel);
                foreach (var (a, b) in GatewayNetwork.PairsOf(service.Service, running))
                    await made.EnsureNetworkAsync(new ContainerNetworkSpec(GatewayNetwork.InternalNetworkOf(prefix, a, b), ContainerNetworkKind.Internal, prefix) { Members = [a, b] }, cancel);
                if (settings.State?.Image is not null)
                    await made.EnsureNetworkAsync(new ContainerNetworkSpec(HostStateServer.NetworkOf(settings, service.Name), ContainerNetworkKind.Internal, prefix)
                    {
                        Members = [HostStateDatabase.ContainerHost, service.Name],
                    }, cancel);
            }
            Blocked = null;
            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or DbDataKit.Sandbox.ContainerPlatformUnavailableException)
        {
            // recovery: the caller starts the services without the gateway network and reports it
            outside = null;
            log.LogError(e, "The host could not make the networks of the gateway network on {Platform}: {Problem}", platform.Name, e.Message);
            return false;
        }
    }

    /// <summary>The networks <paramref name="service"/> joins: its own network first, then those with no route out.</summary>
    public IReadOnlyList<string> NetworksOf(HostedService service) =>
        GatewayNetwork.NetworksOf(settings.Prefix, service.Service, settings.Services.Select(s => s.Service).ToList());

    /// <summary>The DNS server <paramref name="service"/> asks: the sidecar, at the gateway address of the service's own network.</summary>
    public IReadOnlyList<string> DnsOf(HostedService service) => [Address(service.Name).Gateway];

    /// <summary>
    /// What the sidecar is told, one item a line (the program <c>dbdatakit-egress apply</c> in its image reads it): the version, the outside network and the
    /// machine's address there, the name of the machine, each service's network, and each service's list and published ports.
    /// </summary>
    public string Input
    {
        get
        {
            var text = new StringBuilder();
            text.Append("version ").Append(GatewayNetwork.SettingsVersion.ToString(CultureInfo.InvariantCulture)).Append('\n');
            text.Append("outside ").Append(GatewayNetwork.OutsideInterface).Append(' ').Append(Outside.Gateway).Append('\n');
            text.Append("host-name ").Append(GatewayNetwork.MachineName).Append('\n');
            foreach (var service in settings.Services)
                text.Append("service ").Append(service.Name).Append(' ').Append(GatewayNetwork.InterfaceOf(service.Name)).Append(' ').Append(Address(service.Name).GatewayWithBits).Append('\n');
            foreach (var service in settings.Services)
            {
                // a console on another machine is on every joining service's list without being listed, as a service's own outbound gate adds it
                var items = settings.Console is { } console && service.Service != DbDataKit.Hosting.Startup.SuiteServices.Console
                    ? [.. lists.Of(service.Name).Items, .. DbDataKit.Outbound.OutboundList.Parse([$"tcp://{console.Address.Authority}"], "the console's address").Items]
                    : lists.Of(service.Name).Items;
                foreach (var entry in items)
                {
                    var port = entry.Port.ToString(CultureInfo.InvariantCulture);
                    if (!entry.Wildcard && entry.Host == GatewayNetwork.MachineName) text.Append("host ").Append(service.Name).Append(' ').Append(port).Append('\n');
                    else if (!entry.Wildcard && IPAddress.TryParse(entry.Host, out _)) text.Append("allow-address ").Append(service.Name).Append(' ').Append(entry.Host).Append(' ').Append(port).Append('\n');
                    else text.Append("allow ").Append(service.Name).Append(' ').Append(entry.Host).Append(' ').Append(port).Append('\n');
                }
                // a name stands for itself alone, as in the services' own outbound lists: the names under it stay unknown unless a wildcard allows them
                foreach (var name in items.Where(e => !e.Wildcard && e.Host != GatewayNetwork.MachineName && !IPAddress.TryParse(e.Host, out _)).Select(e => e.Host).Distinct()
                    .Where(name => !items.Any(w => w.Wildcard && ("." + name).EndsWith(w.Host[1..], StringComparison.Ordinal))))
                    text.Append("below ").Append(service.Name).Append(' ').Append(name).Append('\n');
                foreach (var port in service.Publish) text.Append("publish ").Append(service.Name).Append(' ').Append(port.ToString(CultureInfo.InvariantCulture)).Append('\n');
            }
            return text.ToString();
        }
    }

    /// <summary>The sidecar's container as the settings ask for it.</summary>
    public EgressContainerSpec Spec() =>
        new(ContainerName, settings.Egress!, GatewayNetwork.OutsideNetworkOf(settings.Prefix),
            [.. settings.Services.Select(s => new EgressAttachment(s.Name, GatewayNetwork.NetworkOf(settings.Prefix, s.Name), GatewayNetwork.InterfaceOf(s.Name),
                GatewayNetwork.MacOf(Address(s.Name).Gateway)))],
            [.. settings.Services.SelectMany(s => s.Publish)], settings.Prefix)
        {
            Settings = Input,
        };

    /// <summary>
    /// Starts the sidecar when it does not run as the settings ask: adopts a running one of the same settings, replaces one of other settings, pulls
    /// its image when the machine does not have it. Returns the container's id, or null with the reason logged.
    /// </summary>
    public async Task<string?> EnsureAsync(CancellationToken cancel)
    {
        if (!Prepared || platform is not IContainerNetworks made) return null;
        var image = settings.Egress!;
        try
        {
            var found = await platform.FindAsync(ContainerName, cancel);
            if (found is not null && found.Host != settings.Prefix)
            {
                log.LogError("The host does not start the egress sidecar: a container named {Container} is on {Platform} and the host did not make it; remove it or rename it.", ContainerName, platform.Name);
                return null;
            }
            if (await platform.ImageAsync(image, cancel) is null)
            {
                log.LogInformation("The host pulls the egress sidecar's image {Image}.", image);
                await platform.PullAsync(image, cancel);
            }
            var spec = Spec();
            if (found is not null && found.Fingerprint != spec.Fingerprint)
            {
                log.LogInformation("The host replaces the egress sidecar's container {Container}: the settings changed.", found.Name);
                await platform.RemoveAsync(found.Id, cancel);
                found = null;
            }
            var id = found?.Id ?? await made.CreateAsync(spec, cancel);
            if (found is not { State: ServiceContainerState.Running })
            {
                await platform.StartAsync(id, cancel);
                log.LogInformation("The host started the egress sidecar ({Image}) in the container {Container}.", image, ContainerName);
            }
            return id;
        }
        catch (Exception e) when (e is InvalidOperationException or DbDataKit.Sandbox.ContainerPlatformUnavailableException)
        {
            // recovery: the caller starts the services without the egress sidecar and reports it
            log.LogError(e, "The host could not start the egress sidecar: {Problem}", e.Message);
            return null;
        }
    }

    /// <summary>
    /// Gives the running sidecar <paramref name="container"/> its settings (<see cref="Input"/>) on the standard input of its program. Returns false,
    /// with what the program wrote logged, when it refused them or could not put them in force.
    /// </summary>
    public async Task<bool> ApplyAsync(string container, CancellationToken cancel)
    {
        try
        {
            var (code, stdout, stderr) = await platform.ExecAsync(container, GatewayNetwork.ApplyCommand, Encoding.UTF8.GetBytes(Input), cancel);
            if (code == 0) return true;
            log.LogError("The egress sidecar could not put its settings in force (exit code {ExitCode}): {Output}", code, (stderr + " " + stdout).Trim());
            return false;
        }
        catch (InvalidOperationException e)
        {
            // recovery: the caller reports the sidecar as not set
            log.LogError(e, "The host could not give the egress sidecar its settings: {Problem}", e.Message);
            return false;
        }
    }

    private NetworkAddress Outside => outside ?? throw new InvalidOperationException("The networks of the gateway network are not made yet.");

    private NetworkAddress Address(string service) =>
        networks.TryGetValue(service, out var address) ? address : throw new InvalidOperationException($"The {service}'s own network of the gateway network is not made yet.");
}
