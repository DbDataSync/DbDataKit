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

/// <summary>A key ring of the host's other than a service's (the signer's), rewrapped in the same rotation after the services'.</summary>
/// <param name="Name">Its name in the rotation's record and report.</param>
/// <param name="HasContainer">Whether it has a container of this host; one that has none has no key ring yet.</param>
/// <param name="Rewrap">Writes its ring again, calling the action once it is under the new key; returns null, or why it did not.</param>
public sealed record HostKeyRotationPart(string Name, Func<CancellationToken, Task<bool>> HasContainer, Func<Action, CancellationToken, Task<string?>> Rewrap);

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

    /// <summary>The host's key rings other than the services', rewrapped after them (<see cref="HostRings"/>).</summary>
    public IReadOnlyList<HostKeyRotationPart> Others { get; init; } = [];

    /// <summary>
    /// Every key ring of the host itself that is wrapped under a key derived from the master key, in the order a rotation rewraps them after the
    /// services': on the console's machine the signer's ring and the copies of its records, which open only under the master key's key; and on every
    /// machine the key of the host's suite certificate (<see cref="HostSuiteKeys"/>) and the vault node's keys (the seal key, the node's certificate key and the cluster's recovery key), which a host that runs no node does
    /// not keep. Something new the host wraps under the master key is added here, or a rotation deletes the only key that opens it.
    /// </summary>
    /// <param name="settings">The host's settings.</param>
    /// <param name="master">The host's master key.</param>
    /// <param name="signer">The signer this host runs, or null.</param>
    public static IReadOnlyList<HostKeyRotationPart> HostRings(HostSettings settings, HostMasterKey master, HostSigner? signer) =>
    [
        .. signer is null ? [] : new[]
        {
            new HostKeyRotationPart(HostSigner.Service, signer.HasContainerAsync, signer.RewrapKeysAsync),
            new HostKeyRotationPart(HostSignerCopies.KeyPurpose, _ => Task.FromResult(true), new HostSignerCopies(settings, master).RewrapAsync),
        },
        new HostKeyRotationPart(HostSuiteKeys.KeyPurpose, _ => Task.FromResult(true), new HostSuiteKeys(settings.KeyFolder, () => master).RewrapAsync),
        new HostKeyRotationPart(HostVaultSecrets.KeyPurpose, _ => Task.FromResult(true), new HostVaultSecrets(settings.KeyFolder, master).RewrapAsync),
    ];

    public async Task<HostKeyRotationResult> RunAsync(CancellationToken cancel)
    {
        var resumed = master.ReadRotation().Running is not null;
        var running = master.BeginRotation(clock.GetUtcNow());
        var steps = new List<HostKeyRotationStep>();
        IEnumerable<HostKeyRotationPart> parts = services
            .Select(service => new HostKeyRotationPart(service.Name, ct => hasContainer(service, ct), (done, ct) => rewrap(service, done, ct)))
            .Concat(Others);
        foreach (var part in parts)
        {
            if (master.ReadRotation().Running!.Rewrapped.Contains(part.Name))
            {
                steps.Add(new HostKeyRotationStep(part.Name, true, null));
                continue;
            }
            if (!await part.HasContainer(cancel))
            {
                // no container, so no ring the host made: the ring is made under the new key at its first start
                master.MarkRewrapped(part.Name);
                steps.Add(new HostKeyRotationStep(part.Name, true, "it has no container yet; its key ring is made under the new key at its first start"));
                continue;
            }
            var problem = await part.Rewrap(() => master.MarkRewrapped(part.Name), cancel);
            steps.Add(new HostKeyRotationStep(part.Name, problem is null, problem));
        }
        DateTimeOffset? finished = steps.All(s => s.Rewrapped) ? master.FinishRotation(clock.GetUtcNow()) : null;
        return new HostKeyRotationResult(running.From, running.To, resumed, steps, finished);
    }
}
