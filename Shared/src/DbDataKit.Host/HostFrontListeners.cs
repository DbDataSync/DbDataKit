using DbDataKit.Hosting.Startup;

namespace DbDataKit.Host;

/// <summary>
/// The listeners of a service that the host service's Windows front serves on the machine's addresses, each at the service's own port: the console's
/// web address and its listener for members, the Gateway's public listener (its identity home and apps), Flight SQL (gRPC) and management API, and the Runner's and the Workspace's
/// management listener.
/// Design: docs/host-service.md#the-windows-front
/// </summary>
/// <param name="Service">The service.</param>
/// <param name="Name">The listener's name: <c>web</c>, <c>members</c>, <c>public</c>, <c>flight</c> or <c>management</c>.</param>
/// <param name="Port">Its port, the same on the machine and in the service's container.</param>
/// <param name="Grpc">Whether it speaks gRPC, which the front forwards as HTTP/2 only.</param>
/// <param name="Tunnel">
/// Whether the front passes its connections through unopened: a management listener, whose own certificate the console pins and renews, so TLS runs
/// from the console to the service; and the console's listener for members, so a member's certificate reaches the console.
/// </param>
public sealed record HostFrontListener(SuiteService Service, string Name, int Port, bool Grpc = false, bool Tunnel = false)
{
    /// <summary>The front's listeners of <paramref name="service"/>.</summary>
    public static IReadOnlyList<HostFrontListener> Of(SuiteService service)
    {
        var first = SuiteServices.PortsOf(service).Start;
        if (service == SuiteServices.Console) return [new(service, "web", first), new(service, "members", SuiteServices.ConsoleMembersPort, Tunnel: true)];
        if (service == SuiteServices.Gateway) return [new(service, "public", first), new(service, "flight", first + 1, Grpc: true), new(service, "management", HostedService.ManagementPort(service), Tunnel: true)];
        if (service == SuiteServices.Runner || service == SuiteServices.Workspace) return [new(service, "management", HostedService.ManagementPort(service), Tunnel: true)];
        return [];
    }
}
