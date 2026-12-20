namespace DbDataKit.Host.Front;

/// <summary>
/// The front's routes for a machine's settings: each port a service publishes (<see cref="HostedService.Publish"/>) is answered on the machine's
/// addresses by the front and forwarded to that service's listener, wherever the platform puts it.
/// Design: docs/host-service.md#the-windows-front
/// </summary>
public static class FrontRoutes
{
    /// <summary>
    /// The routes of <paramref name="settings"/>; <paramref name="destination"/> gives the address of a service's listener on the platform, such as
    /// <c>https://10.78.70.2:7820/</c> in the keeper's VM. A published port that is not one of the front's listeners is refused naming it.
    /// </summary>
    public static IReadOnlyList<FrontRoute> Of(HostSettings settings, Func<HostedService, HostFrontListener, Uri> destination)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(destination);
        var routes = new List<FrontRoute>();
        foreach (var service in settings.Services)
        {
            var listeners = HostFrontListener.Of(service.Service);
            foreach (var port in service.Publish)
            {
                var listener = listeners.FirstOrDefault(l => l.Port == port)
                    ?? throw new FrontException($"`services.{service.Name}.publish` names {port}, which is not a listener the front serves; the {service.Name}'s are " +
                        $"{string.Join(", ", listeners.Select(l => $"{l.Port} ({l.Name})"))}.");
                routes.Add(new FrontRoute(service.Name, listener.Name, port, destination(service, listener), listener.Grpc, listener.Tunnel));
            }
        }
        return routes;
    }
}
