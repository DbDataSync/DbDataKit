namespace DbDataKit.Host;

/// <summary>What one service's part of a rotation did.</summary>
/// <param name="Service">The service's name.</param>
/// <param name="Rewrapped">True when its key ring is under the new master key now (this run or an earlier one).</param>
/// <param name="Note">What happened, in words for the administrator: why it is not rewrapped, or that it had no container.</param>
public sealed record HostKeyRotationStep(string Service, bool Rewrapped, string? Note);

/// <summary>What a rotation of the master key did.</summary>
/// <param name="From">The old master key's id.</param>
/// <param name="To">The new master key's id.</param>
/// <param name="Resumed">True when it went on with a rotation an earlier run started.</param>
/// <param name="Steps">Each service, in the settings' order.</param>
/// <param name="Finished">When it finished; null while a service's ring is still under the old master key.</param>
public sealed record HostKeyRotationResult(string From, string To, bool Resumed, IReadOnlyList<HostKeyRotationStep> Steps, DateTimeOffset? Finished);

/// <summary>
/// <c>dbdatakit key rotate</c>: makes a new master key and writes every service's key ring again under the key derived from it. Each service is
/// rewrapped in turn (<see cref="ServiceHost.RewrapKeysAsync"/> on the host); one that fails keeps the old master key's key and keeps working, and the
/// rotation waits for it. Once every service's ring is under the new key, the old master key is deleted. Run again, it goes on where it stopped.
/// Design: docs/host-service.md#rotating-the-master-key
/// </summary>
/// <param name="master">The host's master key.</param>
/// <param name="services">The services the host's settings run.</param>
/// <param name="hasContainer">Whether a service has a container of this host; one that has none has no key ring yet, and makes it under the new key.</param>
/// <param name="rewrap">Writes a service's ring again, calling the action once it is under the new key; returns null, or why it did not.</param>
/// <param name="clock">The time of the start and of the end.</param>
public sealed class HostKeyRotation(
    HostMasterKey master,
    IReadOnlyList<HostedService> services,
    Func<HostedService, CancellationToken, Task<bool>> hasContainer,
    Func<HostedService, Action, CancellationToken, Task<string?>> rewrap,
    TimeProvider? clock = null)
{
    private readonly TimeProvider clock = clock ?? TimeProvider.System;

    public async Task<HostKeyRotationResult> RunAsync(CancellationToken cancel)
    {
        var resumed = master.ReadRotation().Running is not null;
        var running = master.BeginRotation(clock.GetUtcNow());
        var steps = new List<HostKeyRotationStep>();
        foreach (var service in services)
        {
            if (master.ReadRotation().Running!.Rewrapped.Contains(service.Name))
            {
                steps.Add(new HostKeyRotationStep(service.Name, true, null));
                continue;
            }
            if (!await hasContainer(service, cancel))
            {
                // no container, so no volume the host made and no ring: the service makes its ring under the new key at its first start
                master.MarkRewrapped(service.Name);
                steps.Add(new HostKeyRotationStep(service.Name, true, "it has no container yet; its key ring is made under the new key at its first start"));
                continue;
            }
            var problem = await rewrap(service, () => master.MarkRewrapped(service.Name), cancel);
            steps.Add(new HostKeyRotationStep(service.Name, problem is null, problem));
        }
        DateTimeOffset? finished = steps.All(s => s.Rewrapped) ? master.FinishRotation(clock.GetUtcNow()) : null;
        return new HostKeyRotationResult(running.From, running.To, resumed, steps, finished);
    }
}
