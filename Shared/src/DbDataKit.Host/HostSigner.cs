using DbDataKit.Hosting.Startup;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Host;

/// <summary>
/// The suite's signer on the console's machine: a container the host makes from the image it runs itself, in which <c>dbdatakit signer serve</c>
/// holds the suite's keys and answers the signer's protocol. The container has no network, no volume and no published port; its one folder is the
/// host folder <c>signer</c> at <c>/data</c>, and the host reaches it only through the relay it starts there, whose second socket carries the
/// connections the console's container opens with the host API's call <c>signer</c>. The relay also serves the container's endpoint, where the signer
/// asks for its key (<c>key</c>, the one call its container may make).
/// Design: docs/host-service.md#the-signer
/// </summary>
/// <param name="settings">The host's settings.</param>
/// <param name="platform">The container platform.</param>
/// <param name="image">The image the host runs, by its id: the signer runs the host's own program.</param>
/// <param name="endpoints">The relays of the containers' endpoints; null for a host that serves none.</param>
/// <param name="log">Where the signer's starts and problems are written.</param>
public sealed class HostSigner(HostSettings settings, IServiceContainers platform, string image, HostEndpoints? endpoints, ILogger? log = null)
{
    /// <summary>The signer's name as the host's records, its container's label and the host API name it.</summary>
    public const string Service = DbDataKit.Hosting.Startup.HostFolderNames.SignerFolder;

    /// <summary>The numbered account the signer runs as, other than root and other than every service's.</summary>
    public const long Account = 10105;

    /// <summary>The socket in the signer's container where it answers the protocol; the relay connects the host's connections to it.</summary>
    public const string SocketPath = "/tmp/dbdatakit-host/signer.sock";

    /// <summary>
    /// The socket in the signer's container where it takes the commands of its machine (export the root, replace the keys, confirm a restore): only a
    /// process in the container reaches it, which the host starts there for <c>dbdatakit signer ...</c> on the machine.
    /// </summary>
    public const string MachineSocketPath = "/tmp/dbdatakit-signer/machine.sock";

    /// <summary>The signer's program in the host's image.</summary>
    public static readonly IReadOnlyList<string> Command = [HostContainerSpec.ProgramPath, "signer", "serve"];

    /// <summary>The option of <see cref="Command"/> that names the trust domain the signer writes into the root it makes at its first start.</summary>
    public const string TrustDomainOption = "--trust-domain";

    /// <summary>The signer's command under <paramref name="settings"/>: <see cref="Command"/>, with the trust domain <c>signer.trust_domain</c> names.</summary>
    public static IReadOnlyList<string> CommandOf(HostSettings settings) =>
        settings.Signer?.TrustDomain is { } domain ? [.. Command, TrustDomainOption, domain] : Command;

    private readonly ILogger log = log ?? NullLogger.Instance;

    /// <summary>Whether a host with <paramref name="settings"/> runs the signer: it runs on the machine whose host runs the console.</summary>
    public static bool RunsFor(HostSettings settings) => settings.Services.Any(s => s.Service == SuiteServices.Console);

    /// <summary>The signer's host folder: its secret store and its records.</summary>
    public static string FolderOf(HostSettings settings) => Path.Combine(settings.Folders, Service);

    /// <summary>The signer's container: <c>dbdatakit-signer</c>.</summary>
    public string ContainerName => ContainerNameOf(settings);

    /// <summary>The signer's container under <paramref name="settings"/>, for a command that looks at it without running it.</summary>
    public static string ContainerNameOf(HostSettings settings) => $"{settings.Prefix}-{Service}";

    /// <summary>The image the signer runs: the host's own.</summary>
    public string Image => image;

    /// <summary>The account the signer runs as and owns its folder: <see cref="Account"/>; a test gives its own.</summary>
    public (long Uid, long Gid) RunsAs { get; init; } = (Account, Account);

    /// <summary>Why the host did not start the signer at its last try, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>The signer's container as the host makes it.</summary>
    public ServiceContainerSpec Spec() =>
        new(Service, ContainerName, image, $"{RunsAs.Uid}:{RunsAs.Gid}", FolderOf(settings), null, [], [], settings.Prefix)
        {
            RelayFolder = endpoints?.RelayFolder,
            Entrypoint = CommandOf(settings),
        };

    /// <summary>
    /// Starts the signer, adopting a container that runs as asked, and serves its relay. Returns the container's id, or null with the reason in
    /// <see cref="Problem"/> and the host's output; the host tries again at its next look.
    /// </summary>
    public async Task<string?> EnsureAsync(CancellationToken cancel)
    {
        var spec = Spec();
        // a command that works on the signer (the master key's rotation) holds its lock; the watch looks again later
        using var held = ServiceLock.TryTake(settings.Folders, Service);
        if (held is null)
        {
            Problem = $"another dbdatakit command works on it (it holds {ServiceLock.PathOf(settings.Folders, Service)}); the watch looks at it again";
            return null;
        }
        try
        {
            var found = await platform.FindAsync(spec.Name, cancel);
            if (found is not null && found.Host != settings.Prefix)
                return Fail($"a container named {spec.Name} is on {platform.Name} and the host did not make it; remove it or rename it.");
            // a host folder on Windows is judged by its access list, which this host does not read yet
            if (OperatingSystem.IsWindows()) return Fail("this host checks host folders on Linux only.");
            try
            {
                HostFolders.Prepare(spec.HostFolder, RunsAs.Uid, RunsAs.Gid);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Fail($"its host folder {spec.HostFolder} could not be made: {e.Message}", e);
            }
            if (HostFolders.Check(spec.HostFolder, Service, RunsAs.Uid, RunsAs.Gid) is { } wrong) return Fail(wrong);
            if (found is not null && found.Fingerprint != spec.Fingerprint)
            {
                log.LogInformation("The host replaces the signer's container {Container}: the host's image or settings changed; its folder {Folder} is kept.", found.Name, spec.HostFolder);
                await platform.RemoveAsync(found.Id, cancel);
                found = null;
            }
            var id = found?.Id ?? await platform.CreateAsync(spec, cancel);
            if (found is not { State: ServiceContainerState.Running })
            {
                await platform.StartAsync(id, cancel);
                log.LogInformation("The host started the signer in the container {Container}, with no network and its folder {Folder}.", spec.Name, spec.HostFolder);
            }
            if (endpoints is not null && await endpoints.EnsureAsync(Service, id, cancel) is { } closed) return Fail(closed);
            Problem = null;
            return id;
        }
        catch (InvalidOperationException e)
        {
            return Fail(e.Message, e);
        }
    }

    /// <summary>Whether the signer has a container of this host, running or not.</summary>
    public async Task<bool> HasContainerAsync(CancellationToken cancel) =>
        await platform.FindAsync(ContainerName, cancel) is { } found && found.Host == settings.Prefix;

    /// <summary>
    /// Writes the signer's key ring again under the key the host's endpoint gives now (<c>dbdatakit key rotate</c>): the signer is stopped, and
    /// <c>dbdatakit signer rewrap-keys</c> runs in a container of its image with its folder and no network, whose endpoint the caller serves; then the
    /// signer starts again. Calls <paramref name="rewrapped"/> once the ring is under the new key; returns null, or why it did not.
    /// </summary>
    public async Task<string?> RewrapKeysAsync(Action rewrapped, CancellationToken cancel)
    {
        using var held = await ServiceLock.TakeAsync(settings.Folders, Service, ServiceLock.Wait, cancel);
        if (held is null)
            return $"the host service, or another dbdatakit command, works on the signer and kept {ServiceLock.PathOf(settings.Folders, Service)} for {ServiceLock.Wait.TotalMinutes:0} minutes; run the command again.";
        if (await platform.FindAsync(ContainerName, cancel) is not { } found || found.Host != settings.Prefix)
            return "the signer has no container of this host yet; start the host service first.";
        if (found.State == ServiceContainerState.Running) await platform.StopAsync(found.Id, 30, cancel);
        var name = $"{ContainerName}-{ServiceHost.StateResetSuffix}";
        if (await platform.FindAsync(name, cancel) is { } left && left.Host == settings.Prefix) await platform.RemoveAsync(left.Id, cancel);
        // its service label is not one the host runs, so a host that starts removes it if it is ever left behind
        var spec = Spec() with { Service = $"{Service}-{ServiceHost.StateResetSuffix}", Name = name, Entrypoint = ["sleep", "infinity"] };
        var helper = await platform.CreateAsync(spec, cancel);
        string? problem;
        try
        {
            await platform.StartAsync(helper, cancel);
            problem = endpoints is not null ? await endpoints.EnsureAsync(Service, helper, cancel) : null;
            if (problem is null)
            {
                var result = await platform.ExecAsync(helper, [HostContainerSpec.ProgramPath, "signer", "rewrap-keys"], cancel);
                if (result.ExitCode != 0)
                    problem = $"`dbdatakit signer rewrap-keys` exited with {result.ExitCode}: {(result.Stderr.Trim() + " " + result.Stdout.Trim()).Trim()}";
                else rewrapped();
            }
        }
        finally
        {
            // the helper goes whatever happened; removing it never replaces an error already on its way out
            try
            {
                if (endpoints is not null) await endpoints.CloseAsync(Service, CancellationToken.None);
                await platform.RemoveAsync(helper, CancellationToken.None);
            }
            catch (Exception e) when (e is InvalidOperationException or IOException)
            {
                // recovery: the host's next start removes it
                log.LogWarning(e, "The host could not remove the signer's helper container {Container}; the next start of the host removes it.", name);
            }
        }
        await platform.StartAsync(found.Id, cancel);
        return problem;
    }

    private string? Fail(string problem, Exception? cause = null)
    {
        Problem = problem;
        log.LogError(cause, "The host does not run the signer: {Problem}", problem);
        return null;
    }
}
