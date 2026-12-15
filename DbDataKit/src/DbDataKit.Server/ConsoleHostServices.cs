using DbDataKit.Secrets.Store;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <summary>One service the host runs, as the posture page lists it.</summary>
/// <param name="Service">The service's short name (<c>runner</c>), or <c>state</c> for the state database the host starts.</param>
/// <param name="Image">The image the host's settings name for it, pinned by digest.</param>
/// <param name="Digest">The image's digest (<c>sha256:...</c>), the part of <paramref name="Image"/> after <c>@</c>; null when the image names none.</param>
/// <param name="Status">One word for the page: <c>running</c>, <c>starting</c>, <c>unhealthy</c>, <c>stopped</c>, <c>refused</c> (the host did not start
/// it, <paramref name="Problem"/> says why) or <c>not started</c>.</param>
/// <param name="ContainerState">The container's state as the host reports it (<c>running</c>, <c>exited</c>, ...), or null with no container.</param>
/// <param name="Health">The image's health check's last result, or null.</param>
/// <param name="Problem">Why the host did not start it, such as the host folder check that refused it, or null.</param>
public sealed record HostServiceRow(string Service, string? Image, string? Digest, string Status, string? ContainerState, string? Health, string? Problem);

/// <summary>What the host this console runs under runs; <paramref name="Problem"/> says why the list is empty when it could not be read.</summary>
/// <param name="UnderHost">Whether the console runs in a container the host service started (it was given the host's endpoint).</param>
/// <param name="Problem">Why the host's answer could not be read, or null.</param>
/// <param name="Services">Each service the host runs.</param>
public sealed record HostServicesView(bool UnderHost, string? Problem, IReadOnlyList<HostServiceRow> Services);

/// <summary>
/// Reads what the host service runs through its endpoint in the console's container (the host API's call <c>health</c>, which tells the console's
/// container of every service). Read only: nothing here writes the host's settings. A console that runs outside a host has no endpoint and says so.
/// Design: docs/host-service.md#the-host-api
/// </summary>
/// <param name="endpoint">The host's endpoint (<c>DBDATAKIT_HOST_ENDPOINT</c>), or null when the console runs outside a host.</param>
/// <param name="wait">How long to wait for the endpoint to answer.</param>
public sealed class ConsoleHostServices(string? endpoint, TimeSpan wait)
{
    /// <summary>The reader for this process: the endpoint the host gave its container, if any.</summary>
    public static ConsoleHostServices FromEnvironment() =>
        new(Environment.GetEnvironmentVariable(HostApiProtocol.VariableName) is { Length: > 0 } e ? e : null, TimeSpan.FromSeconds(5));

    /// <summary>Asks the host; a host that cannot be reached, refuses the call or reports no health gives an empty list and the reason.</summary>
    public async Task<HostServicesView> ReadAsync(CancellationToken ct)
    {
        if (endpoint is null) return new HostServicesView(false, null, []);
        try
        {
            var services = await Task.Run(() => HostApiProtocol.GetHealth(endpoint, wait), ct);
            return new HostServicesView(true, null, [.. services.Select(Row)]);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or ArgumentException or System.Net.Sockets.SocketException)
        {
            return new HostServicesView(true, e.Message, []);
        }
    }

    /// <summary>The page's row for one service of the host's answer.</summary>
    public static HostServiceRow Row(HostServiceHealth s)
    {
        var at = s.Image?.IndexOf('@') ?? -1;
        var digest = at >= 0 ? s.Image![(at + 1)..] : null;
        var status = s.Problem is not null ? "refused"
            : s.State is null ? "not started"
            : s.State != "running" ? "stopped"
            : s.Health switch { "unhealthy" => "unhealthy", "starting" => "starting", _ => "running" };
        return new HostServiceRow(s.Service, s.Image, digest, status, s.State, s.Health, s.Problem);
    }
}

/// <summary><c>GET api/host/services</c>: what the host service runs, read only, for the posture page.</summary>
[ApiController]
[Route("api/host")]
public sealed class HostServicesController(ConsoleHostServices host) : ControllerBase
{
    [HttpGet("services")]
    [Authorize(Policies.Viewer)]
    public async Task<IActionResult> Services(CancellationToken ct) => Ok(await host.ReadAsync(ct));
}
