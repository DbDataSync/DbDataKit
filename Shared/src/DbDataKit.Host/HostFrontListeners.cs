using DbDataKit.Hosting.Startup;

namespace DbDataKit.Host;

/// <summary>
/// The listeners of a service that the host service's Windows front serves on the machine's addresses, each at the service's own port: the console's
/// web address, the Gateway's public listener (its identity home and apps), Flight SQL (gRPC) and management API, and the Runner's and the Workspace's
/// management listener.
/// Design: docs/host-service.md#the-windows-front
/// </summary>
/// <param name="Service">The service.</param>
/// <param name="Name">The listener's name: <c>web</c>, <c>public</c>, <c>flight</c> or <c>management</c>.</param>
/// <param name="Port">Its port, the same on the machine and in the service's container.</param>
/// <param name="Grpc">Whether it speaks gRPC, which the front forwards as HTTP/2 only.</param>
public sealed record HostFrontListener(SuiteService Service, string Name, int Port, bool Grpc = false)
{
    /// <summary>The front's listeners of <paramref name="service"/>.</summary>
    public static IReadOnlyList<HostFrontListener> Of(SuiteService service)
    {
        var first = SuiteServices.PortsOf(service).Start;
        if (service == SuiteServices.Console) return [new(service, "web", first)];
        if (service == SuiteServices.Gateway) return [new(service, "public", first), new(service, "flight", first + 1, Grpc: true), new(service, "management", HostedService.ManagementPort(service))];
        if (service == SuiteServices.Runner || service == SuiteServices.Workspace) return [new(service, "management", HostedService.ManagementPort(service))];
        return [];
    }
}
