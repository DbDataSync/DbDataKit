using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Host;

/// <summary>
/// The host service's work on the service containers: at its start it adopts the containers it finds running as the settings ask, replaces those
/// made from other settings, starts the rest and removes those of services the machine no longer runs; then it watches them and starts again a
/// container that stops. Every call to the platform goes through <see cref="IServiceContainers"/>.
/// Design: docs/host-service.md#what-the-host-does-at-its-start
/// </summary>
public sealed class ServiceHost(HostSettings settings, IServiceContainers platform, ILogger? log = null, TimeProvider? clock = null)
{
    private readonly ILogger log = log ?? NullLogger.Instance;
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly Dictionary<string, Restart> restarts = new(StringComparer.Ordinal);

    /// <summary>The settings the host runs with.</summary>
    public HostSettings Settings => settings;

    /// <summary>
    /// The host API's endpoint in each container, or null for a host that serves none: each container then gets the host's relay folder and the
    /// variable that names its endpoint, and the host starts the container's relay once it runs and again whenever it finds the relay gone.
    /// </summary>
    public HostEndpoints? Endpoints { get; init; }

    /// <summary>
    /// Brings the platform to what the settings ask, and returns each service's state. A service whose image or host folder is not right is not started,
    /// and its state says why; the other services start all the same.
    /// </summary>
    public async Task<IReadOnlyList<ServiceStatus>> StartAsync(CancellationToken cancel)
    {
        var mine = await platform.ListAsync(settings.Prefix, cancel);
        var names = settings.Services.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var stale in mine.Where(c => c.Service is null || !names.Contains(c.Service)))
        {
            log.LogInformation("The host removes the container {Container}: this machine no longer runs the {Service} (its volume is kept).", stale.Name, stale.Service);
            await platform.RemoveAsync(stale.Id, cancel);
        }
        var statuses = new List<ServiceStatus>();
        foreach (var service in settings.Services)
            statuses.Add(await StartServiceAsync(service, cancel));
        return statuses;
    }

    /// <summary>Each service's state as the platform reports it, without changing anything.</summary>
    public async Task<IReadOnlyList<ServiceStatus>> StatusAsync(CancellationToken cancel)
    {
        var statuses = new List<ServiceStatus>();
        foreach (var service in settings.Services)
        {
            var found = await platform.FindAsync(ContainerName(service), cancel);
            statuses.Add(found is null || found.Host != settings.Prefix
                ? new ServiceStatus(service.Name, null, null, null, "no container")
                : new ServiceStatus(service.Name, found.Id, found.State, found.Health, null));
        }
        return statuses;
    }

    /// <summary>Watches the containers until <paramref name="cancel"/> ends, looking at them every <see cref="HostSettings.WatchSeconds"/>.</summary>
    public async Task WatchAsync(CancellationToken cancel)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(settings.WatchSeconds), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(cancel))
            {
                try
                {
                    await CheckAsync(cancel);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    log.LogError(e, "The host could not look at its containers on {Platform}; it tries again in {Seconds} seconds.", platform.Name, settings.WatchSeconds);
                }
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// One look at the containers: a container that stopped is started again, at once the first time and then after a wait that doubles up to
    /// <see cref="HostSettings.MaxRestartDelaySeconds"/>, so a service that fails at its start does not run in a tight loop. A container that has
    /// run for that long since its last start counts as well again. A container that is missing is made again from the settings.
    /// </summary>
    public async Task CheckAsync(CancellationToken cancel)
    {
        foreach (var service in settings.Services)
        {
            var found = await platform.FindAsync(ContainerName(service), cancel);
            var now = clock.GetUtcNow();
            if (found is { State: ServiceContainerState.Running })
            {
                if (restarts.TryGetValue(service.Name, out var r) && now - r.At > TimeSpan.FromSeconds(settings.MaxRestartDelaySeconds))
                    restarts.Remove(service.Name);
                if (Endpoints is { } endpoints && found.Host == settings.Prefix && !endpoints.IsOpen(service.Name, found.Id))
                    await endpoints.EnsureAsync(service.Name, found.Id, cancel);
                continue;
            }
            var restart = restarts.GetValueOrDefault(service.Name);
            if (restart is not null && now < restart.At + restart.Delay) continue;
            if (found is not null)
                log.LogWarning("The {Service}'s container {Container} stopped (exit code {ExitCode}); the host starts it again.", service.Name, found.Name, found.ExitCode);
            else
                log.LogWarning("The {Service}'s container is gone; the host makes it again.", service.Name);
            var status = await StartServiceAsync(service, cancel);
            var delay = restart is null ? TimeSpan.FromSeconds(settings.WatchSeconds)
                : TimeSpan.FromSeconds(Math.Min(settings.MaxRestartDelaySeconds, restart.Delay.TotalSeconds * 2));
            restarts[service.Name] = new Restart(now, delay);
            if (status.Problem is not null) log.LogError("The host could not start the {Service}: {Problem}", service.Name, status.Problem);
        }
    }

    /// <summary>The container's name of <paramref name="service"/>: <c>dbdatakit-runner</c>.</summary>
    public string ContainerName(HostedService service) => $"{settings.Prefix}-{service.Name}";

    /// <summary>The service's volume: <c>dbdatakit-runner</c>.</summary>
    public string VolumeName(HostedService service) => $"{settings.Prefix}-{service.Name}";

    /// <summary>The service's host folder: <c>/etc/dbdatakit/runner</c>.</summary>
    public string HostFolder(HostedService service) => Path.Combine(settings.Folders, service.Name);

    private async Task<ServiceStatus> StartServiceAsync(HostedService service, CancellationToken cancel)
    {
        var image = await platform.ImageAsync(service.Image, cancel);
        if (image is null)
        {
            log.LogInformation("The host pulls the {Service}'s image {Image}.", service.Name, service.Image);
            try
            {
                await platform.PullAsync(service.Image, cancel);
            }
            catch (InvalidOperationException e)
            {
                return Refused(service, $"its image {service.Image} is not on this machine, and pulling it failed: {e.Message}", e);
            }
            image = await platform.ImageAsync(service.Image, cancel);
            if (image is null) return Refused(service, $"its image {service.Image} is not on this machine after the pull.");
        }
        // a host folder on Windows is judged by its access list, which this host does not read yet
        if (OperatingSystem.IsWindows()) return Refused(service, "this host checks host folders on Linux only.");
        if (HostFolders.ImageAccount(image.User) is not { } account)
            return Refused(service, $"its image {service.Image} runs as '{image.User}'; the host runs a service only as the numbered account other than root that its image names (USER 10103:10103).");

        var folder = HostFolder(service);
        try
        {
            HostFolders.Prepare(folder, account.Uid, account.Gid);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Refused(service, $"its host folder {folder} could not be made: {e.Message}", e);
        }
        if (HostFolders.Check(folder, service.Name, account.Uid, account.Gid) is { } wrong) return Refused(service, wrong);

        var running = settings.Services.Select(s => s.Service).ToList();
        var spec = new ServiceContainerSpec(service.Name, ContainerName(service), service.Image, $"{account.Uid}:{account.Gid}", folder, VolumeName(service),
            ServicePairs.NetworksOf(settings.Prefix, service.Service, running), service.Publish, settings.Prefix)
        {
            RelayFolder = Endpoints?.RelayFolder,
        };

        var found = await platform.FindAsync(spec.Name, cancel);
        if (found is not null && found.Host != settings.Prefix)
            return Refused(service, $"a container named {spec.Name} is on {platform.Name} and the host did not make it; remove it or rename it.");
        if (found is not null && found.Fingerprint != spec.Fingerprint)
        {
            log.LogInformation("The host replaces the {Service}'s container {Container}: the settings changed (image {Image}).", service.Name, found.Name, service.Image);
            await platform.RemoveAsync(found.Id, cancel);
            found = null;
        }
        if (found is { State: ServiceContainerState.Running })
        {
            log.LogInformation("The host adopts the {Service}'s running container {Container}.", service.Name, found.Name);
            if (Endpoints is { } adopted) await adopted.EnsureAsync(service.Name, found.Id, cancel);
            return new ServiceStatus(service.Name, found.Id, found.State, found.Health, null);
        }
        var id = found?.Id ?? await platform.CreateAsync(spec, cancel);
        await platform.StartAsync(id, cancel);
        log.LogInformation("The host started the {Service} ({Image}) in the container {Container}.", service.Name, service.Image, spec.Name);
        if (Endpoints is { } endpoints) await endpoints.EnsureAsync(service.Name, id, cancel);
        var started = await platform.FindAsync(id, cancel);
        return new ServiceStatus(service.Name, id, started?.State ?? ServiceContainerState.Other, started?.Health, null);
    }

    private ServiceStatus Refused(HostedService service, string problem, Exception? cause = null)
    {
        log.LogError(cause, "The host does not start the {Service}: {Problem}", service.Name, problem);
        return new ServiceStatus(service.Name, null, null, null, problem);
    }

    private sealed record Restart(DateTimeOffset At, TimeSpan Delay);
}

/// <summary>One service's state as the host sees it.</summary>
/// <param name="Service">The service's short name.</param>
/// <param name="Container">Its container's id, or null when it has none.</param>
/// <param name="State">Whether the container runs.</param>
/// <param name="Health">The image's health check's last result, or null.</param>
/// <param name="Problem">Why the host did not start it, or null.</param>
public sealed record ServiceStatus(string Service, string? Container, ServiceContainerState? State, string? Health, string? Problem);
