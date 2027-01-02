using DbDataKit.Host;
using DbDataKit.Sandbox;
using Microsoft.Extensions.Logging;

namespace DbDataHost;

/// <summary>
/// The commands of <c>dbdatakit</c>, the host service:
/// <list type="bullet">
/// <item><c>serve [--settings &lt;file&gt;]</c>: starts the services the settings name (adopting the containers already running as they ask), then
/// watches them and starts again one that stops, until it is stopped. Stopping it leaves the containers running. It also runs the upgrades, rollbacks
/// and finishes the console asks for through its endpoint (<see cref="HostUpgrades"/>).</item>
/// <item><c>check [--settings &lt;file&gt;]</c>: reads the settings and asks the container platform whether it answers, then exits: 0 when both are right.</item>
/// <item><c>status [--settings &lt;file&gt;]</c>: prints the release the services run and the commit it was built from, the further commits the machine
/// trusts, and each service's container, whether it runs, its health, and whether it runs an unreleased build.</item>
/// <item><c>key export &lt;file&gt; [--settings &lt;file&gt;]</c> and <c>key import &lt;file&gt; [--settings &lt;file&gt;]</c>: write the host's master key,
/// sealed under a passphrase, or read one another host wrote and derive the services' keys from it. At a terminal the passphrase is asked without
/// echo (twice for an export); otherwise it is the first line of standard input.</item>
/// <item><c>key rotate [--settings &lt;file&gt;]</c>: makes a new master key and writes each service's key ring again under the key derived from it, one
/// service at a time in a container of its image, then deletes the old master key; a run that stopped is gone on with by the next
/// (<see cref="HostKeyRotation"/>).</item>
/// <item><c>settings init --images &lt;images.json&gt; [--state-database postgres|none] [--trusted-release-commit &lt;commit&gt;]... [--settings &lt;file&gt;]</c>: writes a settings file that names the
/// images of a release, each by its digest, when there is none, with the state container the host starts from the release's PostgreSQL image
/// (<c>postgres</c>, the default) or with no state database (<c>none</c>); a file that is there is kept.</item>
/// <item><c>state logins [&lt;service&gt;] --admin &lt;login&gt; [--settings &lt;file&gt;]</c>: on the external state server the settings name, makes each
/// service's login (or the one named) through an administrator's login, whose password is asked without echo, or read from piped standard input, and kept nowhere, and stores
/// each login's new password in its service's own store; a login whose password the running service holds already is kept.</item>
/// <item><c>state grants [&lt;service&gt;] [--settings &lt;file&gt;]</c>: prints the statements that make each service's login on the external state server the
/// settings name, for an administrator who makes them without the host.</item>
/// <item><c>state password &lt;service&gt; [--settings &lt;file&gt;]</c>: stores the password of the service's login (asked twice without echo, or the first line of piped standard input) in the
/// service's own store, through its <c>secret set</c> in its running container, or in a short-lived container of its image when it does not run.</item>
/// <item><c>state reset &lt;service&gt; [--admin &lt;login&gt;] [--settings &lt;file&gt;]</c>: gives the service's login a new password and stores it in the
/// service's own store in one step, then starts the service again; for when the two no longer match. On an external server it needs an
/// administrator's login, as <c>state logins</c> does.</item>
/// <item><c>upgrade --images &lt;images.json&gt; [--admin &lt;login&gt;] [--settings &lt;file&gt;]</c>: with the host service stopped, checks the release, pulls its
/// images, keeps a way back of the state and the host folders, and writes the release's images into the settings; <c>upgrade rollback</c> puts the
/// state, the host folders and the old images back, and <c>upgrade finish</c> drops the way back. An external state server's administrator login is
/// named with <c>--admin</c>, its password asked without echo or the first line of piped standard input.</item>
/// <item><c>release check &lt;folder&gt; [--settings &lt;file&gt;]</c>: checks a release's files in the folder (<c>install.sh</c> keeps them in
/// <c>/etc/dbdatakit/releases/&lt;version&gt;</c>) against the release's attestation, as an upgrade does, with the further commits the settings trust when the file is there, and prints who
/// signed it at which commit and each file and image the attestation names.</item>
/// <item><c>join --console &lt;address&gt; --token &lt;token|-&gt; --suite-root sha256:&lt;hex&gt; [--machine &lt;name&gt;] [--settings &lt;file&gt;]</c>: joins this
/// machine to a console on another machine with the single-use token the console made for it (the argument, or with <c>-</c> asked without echo
/// or the first line of standard input), writes the console into the settings' <c>console:</c> section, and starts the host service again, so each service joins
/// at its start and a service added later joins with no command (<see cref="RemoteServiceJoins"/>).</item>
/// <item><c>vm create|start|stop|status|upgrade|rollback|run --folder &lt;dir&gt; ...</c>: keeps the suite's Linux host in a VM of its own on a vendor's image of
/// Fedora CoreOS (KVM and QEMU on Linux, Hyper-V on Windows), upgrades it by swapping the image and goes back, and passes a <c>dbdatakit</c> command to the host inside
/// through the channel (<see cref="DbDataKit.VmKeeper.VmKeeper"/>), which the host in its container serves in the VM.</item>
/// <item>A command whose first word names a service of the machine (<c>runner secret set ...</c>) is that service's: the host runs the service's program with the
/// other words in its running container, as its account. Any other command is the console's: the host runs <c>dbdatakit-console</c> with the same words in the
/// console's running container. Either way it prints what the program answers, checked (<see cref="ConsoleCommands"/>); <c>--settings &lt;file&gt;</c> among the
/// words is the host's and is not passed on.</item>
/// </list>
/// The commands are for the machine's administrator: they read the host's settings and reach the container platform's socket, which root holds.
/// Design: docs/host-service.md
/// </summary>
public static partial class HostProgram
{
    private static readonly string Usage =
        $"Usage: dbdatakit serve|check|status [--settings <file>]   (default {HostSettingsFile.Describe(HostSettingsFile.MachineDefaultPath)})\n" +
        "       dbdatakit logs <service> [--lines <n>] [--settings <file>]   (the last lines of a service's output, the state container's: state, or the vault node's: vault)\n" +
        "       dbdatakit config show [<service>] [--json] [--settings <file>]   (the host's report of the machine and its services, as the console's Bootstrap tab shows it)\n" +
        "       dbdatakit key export|import <file> [--settings <file>]   (the passphrase is asked without echo, or the first line of piped standard input)\n" +
        "       dbdatakit key rotate [--settings <file>]\n" +
        "       dbdatakit settings init --images <images.json> [--state-database postgres|none] [--trusted-release-commit <commit>]... [--settings <file>]\n" +
        "       dbdatakit settings trust <commit>... [--settings <file>]   (also trust a release the suite's release workflow built at each commit, from any ref)\n" +
        "       dbdatakit state logins [<service>] --admin <login> [--settings <file>]   (the --admin login's password is asked without echo, or the first line of piped standard input)\n" +
        "       dbdatakit state grants [<service>] [--settings <file>]\n" +
        "       dbdatakit state password <service> [--settings <file>]   (the password is asked twice without echo, or the first line of piped standard input)\n" +
        "       dbdatakit state reset <service> [--admin <login>] [--settings <file>]\n" +
        "       dbdatakit release check <folder> [--settings <file>]   (a release's images.json, SHA256SUMS and attestation)\n" +
        "       dbdatakit upgrade --images <images.json> [--admin <login>] [--settings <file>]\n" +
        "       dbdatakit upgrade rollback|finish [--admin <login>] [--settings <file>]   (the --admin login's password is asked without echo, or the first line of piped standard input)\n" +
        "       dbdatakit join --console <address> --token <token|-> --suite-root sha256:<hex> [--machine <name>] [--settings <file>]   (with -, the token is asked without echo, or read from the first line piped in)\n" +
        "       dbdatakit vm create|start|stop|status|upgrade|rollback|run --folder <dir> ...   (keeps the suite's Linux host in a VM of its own; `dbdatakit vm` lists the options)\n" +
        "       dbdatakit container install|wrapper|handover|health|platform ...   (the host in its own image; `dbdatakit container` lists the options)\n" +
        "       dbdatakit signer export-root|replace-keys <file> | export-policy <part> <file> | revoke-console|confirm-restore|status [--settings <file>]   (the suite's signer on the console's machine)\n" +
        "       dbdatakit policy import <file> [--settings <file>]   (a group's part of the policy that `dbdatakit signer export-policy` wrote, for a machine that cannot reach the console)\n" +
        "       dbdatakit vault reset [--settings <file>]   (on the machine of a zone's first OpenBao node whose volume was lost: the host sets the cluster up again, with no secrets)\n" +
        "       dbdatakit console|gateway|runner|workspace <command> [--settings <file>]   (asked of that service: runs as `dbdatakit-<service> <command>` in its container)\n" +
        "       dbdatakit <any other command> [--settings <file>]   (asked of the console: runs as `dbdatakit-console <command>` in its container)";

    /// <summary>Runs the command <paramref name="args"/>; a release is checked against <paramref name="trust"/>, by default the suite's, built into the program.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken stop, ILoggerFactory? logging = null, TextReader? input = null,
        ReleaseTrust? trust = null)
    {
        var releaseTrust = trust ?? ReleaseTrust.Suite;
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            await output.WriteLineAsync(Usage);
            return args.Length == 0 ? 2 : 0;
        }
        var command = args[0];
        // on Windows the host runs its services in the VM keeper's VM: it runs serve, status, check and service itself and passes the rest to the
        // host in the VM; the keeper's own commands are the same on both systems
        if (OperatingSystem.IsWindows() && command != "vm") return await WindowsAsync(args, output, error, input, stop, logging, releaseTrust);
        if (command == "settings") return await InstallAsync(args, output, error);
        if (command == "state") return await StateAsync(args, output, error, input, stop, logging);
        if (command == "upgrade") return await UpgradeAsync(args, output, error, input, stop, logging, releaseTrust);
        if (command == "release") return await ReleaseAsync(args, output, error, releaseTrust);
        if (command == "join") return await JoinAsync(args, output, error, input, stop);
        if (command == "vm") return await VmAsync(args, output, error, stop, releaseTrust);
        if (command == "seed") return await SeedAsync(args, output, error);
        if (command == "config") return await ConfigAsync(args, output, error);
        if (command == "journal") return await JournalAsync(args, output, error, stop);
        if (command == "container") return await HostAsync(args, output, error, stop, logging);
        if (command == "signer") return await SignerAsync(args, output, error, input, stop);
        if (command == "policy") return await PolicyAsync(args, output, error, input);
        if (command == "vault") return await VaultAsync(args, output, error);
        if (!ConsoleCommands.HostCommands.Contains(command)) return await ConsoleAsync(args, output, error, input ?? (Console.IsInputRedirected ? Console.In : null), stop);
        var first = 1;
        string? keyFile = null;
        string? logsOf = null;
        var logLines = HostApi.DefaultLogLines;
        if (command == "logs")
        {
            if (args.Length < 2 || args[1].StartsWith('-'))
            {
                await error.WriteLineAsync($"dbdatakit: logs takes the service whose output to print: {string.Join(", ", DbDataKit.Hosting.Startup.SuiteServices.All.Select(HostedService.NameOf))}, {HostStateServer.Service}, {VaultNodeContainerSpec.Service} or {HostSigner.Service}. {Usage}");
                return 2;
            }
            logsOf = args[1];
            first = 2;
            if (args.Length > 3 && args[2] == "--lines")
            {
                if (!int.TryParse(args[3], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out logLines) || logLines is < 1 or > HostApi.MaxLogLines)
                {
                    await error.WriteLineAsync($"dbdatakit: --lines is a whole number from 1 to {HostApi.MaxLogLines}, not '{args[3]}'.");
                    return 2;
                }
                first = 4;
            }
        }
        else if (command == "front")
        {
            if (args.Length < 2 || args[1] is not "show")
            {
                await error.WriteLineAsync("dbdatakit: front takes show, which the host on Windows asks of the host in its VM.");
                return 2;
            }
            command = "front " + args[1];
            first = 2;
        }
        else if (command == "key")
        {
            if (args.Length > 1 && args[1] == "rotate")
            {
                command = "key rotate";
                first = 2;
            }
            else if (args.Length < 3 || args[1] is not ("export" or "import"))
            {
                await error.WriteLineAsync($"dbdatakit: key takes rotate, or export or import and a file. {Usage}");
                return 2;
            }
            else
            {
                command = "key " + args[1];
                keyFile = args[2];
                first = 3;
            }
        }
        var path = HostSettingsFile.MachineDefaultPath;
        for (var i = first; i < args.Length; i++)
        {
            if (args[i] != "--settings" || i + 1 == args.Length)
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of {command}. {Usage}");
                return 2;
            }
            path = args[++i];
        }
        if (!OperatingSystem.IsLinux())
        {
            await error.WriteLineAsync("dbdatakit: the host service runs on Linux.");
            return 2;
        }

        HostSettings settings;
        try
        {
            settings = HostSettingsFile.Load(path);
        }
        catch (HostSettingsException e)
        {
            await error.WriteLineAsync(e.Message);
            return 1;
        }
        // a machine that has a join to make runs no service (docs/host-service.md, "Installing a machine that joins a console")
        var joinPending = HostJoinPending.IsPending(settings);
        if (command == "serve") settings = HostJoinPending.Apply(settings);
        if (keyFile is not null) return await KeyAsync(command, keyFile, settings, path, input, output, error, stop);
        if (command == "front show") return await FrontShowAsync(settings, path, output, error);
        using var docker = new DockerApi(settings.Platform);
        if (!await docker.PingAsync(stop))
        {
            await error.WriteLineAsync($"No container platform answers on {settings.Platform}: start Docker (or rootful Podman's socket), or name its socket as `platform` in {HostSettingsFile.Describe(path)}.");
            return 1;
        }
        // the gateway network needs a platform that makes its networks as the host asks; the host starts no service on one that cannot, and
        // status still reports what runs
        if (command != "status" && settings.Network == HostNetwork.Gateway && await new DockerServiceContainers(docker).GatewayProblemAsync(stop) is { } gatewayProblem)
        {
            await error.WriteLineAsync($"{HostSettingsFile.Describe(path)}: `network` is {HostNetworks.Gateway}, and {gatewayProblem}. Use `network: {HostNetworks.Relay}` on this platform.");
            return 1;
        }
        if (command == "check")
        {
            try
            {
                HostMasterKey.For(settings, path).CheckProtection();
            }
            catch (HostSettingsException e)
            {
                await error.WriteLineAsync(e.Message);
                return 1;
            }
            // where Podman uses AppArmor, every container runs under the host's own profile, which must be loaded and allow a signal in a container
            if (await HostAppArmor.OptionAsync(docker, stop) is not null)
            {
                if (await CheckImageAsync(docker, settings, stop) is not { } image)
                    await output.WriteLineAsync($"Podman on {settings.Platform} uses AppArmor, and no image of the settings is on this machine yet to check the profile {HostAppArmor.ProfileName} with; " +
                        "run `dbdatakit check` again once the host has pulled the images.");
                else if (await HostAppArmor.ProblemAsync(docker, image, settings.Prefix + "-apparmor-check", stop) is { } appArmorProblem)
                {
                    await error.WriteLineAsync(appArmorProblem);
                    return 1;
                }
                else await output.WriteLineAsync($"Podman on {settings.Platform} uses AppArmor, and a container under the profile {HostAppArmor.ProfileName} ends a process of its own with a signal.");
            }
            await output.WriteLineAsync($"The settings in {HostSettingsFile.Describe(path)} are right, and the container platform answers on {settings.Platform}.");
            return 0;
        }

        if (command == "key rotate") return await RotateAsync(settings, path, output, error, stop, logging);

        using var ownLogging = logging is null ? OwnLogging(LogLevel.Information) : null;
        var loggers = logging ?? ownLogging!;
        if (logsOf is not null)
        {
            var text = await new ServiceHost(settings, new DockerServiceContainers(docker), loggers.CreateLogger<ServiceHost>()).LogsAsync(logsOf, logLines, stop);
            if (text is null)
            {
                await error.WriteLineAsync($"dbdatakit: the host has no container of '{logsOf}': it runs {string.Join(", ", settings.Services.Select(s => s.Name).Concat(settings.State?.Image is null ? [] : [HostStateServer.Service]).Concat(settings.VaultImage is null ? [] : [VaultNodeContainerSpec.Service]))}.");
                return 1;
            }
            await output.WriteAsync(text);
            return 0;
        }
        if (command == "status")
        {
            var platform = new DockerServiceContainers(docker);
            var releases = HostAttestedImages.For(settings, releaseTrust);
            await WriteReleaseAsync(output, releases.Running(settings), releaseTrust.For(settings));
            // the host's own container, as it last became ready: an upgrade moves it to the release's host image, and its way back returns it
            if (HostContainerRecord.Read(settings.Folders) is { } own)
                await output.WriteLineAsync($"{"host",-10} {own.Name}, from the host image {own.Image}");
            await WriteAsync(output, releases.Mark(await new ServiceHost(settings, platform, loggers.CreateLogger<ServiceHost>()).StatusAsync(stop)));
            if (joinPending)
                await output.WriteLineAsync($"{"join",-10} this machine has a join to make, so the host starts no service: run `dbdatakit join` with a command from the console (to run these services with no join, delete {settings.Describe(HostJoinPending.PathIn(settings.Folders))} and restart the host's container (`{(DockerApi.IsPodman(await docker.VersionAsync(stop)) ? "podman" : "docker")} restart {HostContainerSelf.Name ?? settings.Prefix}`))");
            if (settings.Runtime is not null) await output.WriteLineAsync(RunsLine(HostRuns.RuntimeOf(await docker.RuntimesAsync(stop)), settings.Platform));
            await output.WriteLineAsync(MasterKeyLine(settings, path));
            foreach (var line in LinkLines(DbDataKit.Monitoring.LinkBook.ReadFile(settings.LinksPath), DateTimeOffset.UtcNow)) await output.WriteLineAsync(line);
            if (HostSigner.RunsFor(settings)) await output.WriteLineAsync(SignerCopiesLine(settings, path));
            foreach (var line in await VaultLinesAsync(settings, path, stop)) await output.WriteLineAsync(line);
            if (WayBack(settings, path, platform) is { } pending)
                await output.WriteLineAsync($"{"upgrade",-10} to release {pending.Release} (commit {pending.Commit}) on {pending.Taken:yyyy-MM-dd HH:mm} UTC, with its way back: `dbdatakit upgrade rollback` goes back, `dbdatakit upgrade finish` keeps it");
            return 0;
        }

        if (HostSuiteKeys.PlainKeyProblem(settings.KeyFolder) is { } plainKey)
        {
            await error.WriteLineAsync(plainKey);
            return 1;
        }

        // one serve at a time, and none while an upgrade or a rollback runs: each holds the lock until it ends. A host in its own container waits for
        // it, since the host it takes over from in a handover lets it go only once it has stopped the services
        var self = HostContainerSelf.Name;
        using var held = new HostLockHold(settings.Folders);
        if (self is not null)
        {
            try
            {
                File.Delete(HostContainerSelf.ReadyFile);
            }
            catch (IOException)
            {
                // no mark of an earlier start: nothing to remove
            }
            var waitLog = loggers.CreateLogger("DbDataKit.Host.HostContainer");
            try
            {
                await held.WaitAsync(null, waited => waitLog.LogInformation("The host in {Container} waits for the lock {Lock}, which another host holds ({Seconds} so far).",
                    self, HostLock.PathIn(settings.Folders), HostContainerSelf.Seconds(waited)), stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return 0;
            }
        }
        else
        {
            try
            {
                held.Take();
            }
            catch (HostUpgradeException)
            {
                await error.WriteLineAsync($"dbdatakit: another host service, or an upgrade or a rollback, runs on {settings.Describe(settings.Folders)} (it holds {settings.Describe(HostLock.PathIn(settings.Folders))}); the host does not start a second time.");
                return 1;
            }
        }

        // the master key the services' keys come from, made at the first start; and the relay that serves each container's endpoint
        var master = HostMasterKey.For(settings, path);
        try
        {
            master.Ensure();
        }
        catch (HostSettingsException e)
        {
            await error.WriteLineAsync(e.Message);
            return 1;
        }
        catch (Exception e) when (e is DbDataKit.Secrets.Store.KeyPermissionException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await error.WriteLineAsync($"The host's master key in {settings.Describe(settings.KeyFolder)} cannot be used: {e.Message}");
            return 1;
        }
        var api = new HostApi(master.ServiceKey, loggers.CreateLogger<HostApi>())
        {
            State = settings.State,
            Stopping = stop,
            OtherKey = master.OtherServiceKey,
            MasterKeyRotated = () => master.ReadRotation().LastRotated,
            Config = only => ConfigReport(path, only, master.ReadRotation().LastRotated),
        };
        var processes = new DockerContainerProcesses(settings.Platform);
        // a host in its own container gives the platform a relay folder of the machine: its own relay, copied into its folders
        var relay = self is null ? RelayFolder : HostContainerSelf.RelayFolderIn(settings.Folders);
        if (self is not null) HostContainerSelf.CopyRelay(RelayFolder, relay);
        await using var endpoints = new HostEndpoints(relay, api, processes, loggers.CreateLogger<HostEndpoints>());
        if (endpoints.Check() is { } noRelay)
        {
            await error.WriteLineAsync(noRelay);
            return 1;
        }
        // the upgrades the console asks for: the host runs each with its watch stopped, then reads its settings again and starts the services from them
        // an image the host pulls must be one a release it holds attests (docs/host-service.md, "Signed releases")
        var attested = HostAttestedImages.For(settings, releaseTrust);
        var containers = new DockerServiceContainers(docker) { BeforePull = attested.CheckAsync };
        // a host in its own container moves to another host image by a handover, with the upgrade as its work; a host started by hand upgrades in place
        HostHandoverResult? handedOver = null;
        HostUpgrades upgrades = null!;
        upgrades = new HostUpgrades(settings, path, containers, loggers.CreateLogger<HostUpgrades>())
        {
            Stopping = stop,
            Trust = releaseTrust,
            Releases = attested,
            Self = self,
            Handover = self is null || !OperatingSystem.IsLinux() ? null : HandoverOf(self, () => upgrades, path, containers, held, loggers),
            HandedOver = done => handedOver = done,
        };
        api.Upgrades = upgrades;
        HostRuns? runs = null;
        // gVisor's runsc for the runs where the platform has it, asked once at the start: install-gvisor.sh restarts the platform, and the host with it
        string? containerRuntime = null;
        // the AppArmor profile of the runs' containers where Podman uses AppArmor, asked once with the runtime
        string? runsAppArmor = null;
        // the parts of a host in its own container: the control socket that takes the machine's commands, and the keeper's channel in the keeper's VM
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var parts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var containerParts = self is null ? [] : StartContainerParts(settings, upgrades, () => answered.TrySetResult(), loggers, parts.Token);
        var seedWork = Task.CompletedTask;
        try
        {
            for (var firstStart = true; ; firstStart = false)
            {
                // the next host of a refused handover may have put its own relay there
                if (self is not null && !firstStart) HostContainerSelf.CopyRelay(RelayFolder, relay);
                // the Runner's and the Workspace's sandboxed runs, from the runtime image the settings name; the runs an earlier host left are removed first
                runs?.Dispose();
                if (containerRuntime is null && settings.Runtime is not null)
                {
                    containerRuntime = await ContainerRuntimeAsync(docker, settings.Platform, settings.Channel is not null, loggers.CreateLogger<HostRuns>(), error, stop);
                    if (containerRuntime is null) return 1;
                    runsAppArmor = await HostAppArmor.OptionAsync(docker, stop);
                }
                runs = new HostRuns(settings.Prefix, settings.Runtime, relay, docker, processes, endpoints.OpenAsync, loggers.CreateLogger<HostRuns>())
                {
                    BeforePull = attested.CheckAsync,
                    ContainerRuntime = containerRuntime ?? SandboxLauncherSettings.RuncRuntime,
                    AppArmor = runsAppArmor,
                };
                if (settings.Runtime is null)
                    loggers.CreateLogger<HostRuns>().LogWarning("The settings in {Path} name no runtime image (`runtime`), so the host runs no sandboxed runs; the Runner and the Workspace then do what their sandbox.missing says.", path);
                try
                {
                    await runs.CleanAsync(stop);
                }
                catch (Exception e) when (e is InvalidOperationException or ContainerPlatformUnavailableException)
                {
                    await error.WriteLineAsync($"The host could not remove the sandboxed runs an earlier host left on {settings.Platform}: {e.Message}");
                    return 1;
                }
                api.Runs = runs;
                // the host's links: its renewal and its policy at the console it joined, recorded by the keeper, and its vault node's cluster and
                // snapshots, kept in its links file; the console's container is given them with the host's health
                var hostLinks = new DbDataKit.Monitoring.LinkBook(file: settings.LinksPath);
                api.Links = () => hostLinks.Describe(DateTimeOffset.UtcNow, withMessages: true);
                // the signer on the console's machine, in a container of the image this host runs: a host started by hand runs none, and its
                // console keeps the suite's keys in its own process. A host in its container that cannot find its own image stops here, rather than
                // leave the console to make keys of its own that the signer would never take
                HostSigner? signer = null;
                if (self is not null && HostSigner.RunsFor(settings))
                {
                    if ((await containers.FindAsync(self, stop))?.ImageId is not { } ownImage)
                    {
                        await error.WriteLineAsync($"The host could not find the image of its own container {self} on {settings.Platform}, which it runs the suite's signer from.");
                        return 1;
                    }
                    signer = new HostSigner(settings, containers, ownImage, endpoints, loggers.CreateLogger<HostSigner>());
                }
                api.Signer = signer is null ? null : ct => endpoints.OpenAsync(HostSigner.Service, ct);
                var runsConsole = settings.Services.Any(s => s.Service == DbDataKit.Hosting.Startup.SuiteServices.Console);
                // a host keeps its suite certificate and policy current whether its console runs here or on another machine; the host of the
                // console's machine joins its own console first (ConsoleMachineJoin)
                var trustKeeper = settings.Console is null && !runsConsole ? null
                    : new DbDataKit.Trust.SuiteTrustKeeper(settings.SuiteTrust(master), () => settings.Console?.Address ?? settings.SuiteTrust().Console(), links: hostLinks,
                        fetchAfter: DbDataKit.Trust.SuiteTrustKeeper.Interval);
                var vaultSecrets = new HostVaultSecrets(settings.KeyFolder, master);
                // the set-up presents the node's certificate: the node's listener takes only a caller with a certificate under the suite's root
                var vaultSetUp = trustKeeper is null ? null : new HostVaultSetUp(vaultSecrets,
                    node => HostVaultSetUp.NodeClient(settings.SuiteTrust(), node, vaultSecrets.ClientCertificate(), vaultSecrets.ClientIntermediates()),
                    trustKeeper.SealSetUpAsync, trustKeeper.SealStateAsync, log: loggers.CreateLogger<HostVaultSetUp>());
                await using var audit = new HostVaultAudit(containers, Path.Combine(settings.Folders, DbDataKit.Hosting.Startup.HostFolderNames.VaultAuditFile),
                    trustKeeper is null ? null : trustKeeper.VaultAuditSettingsAsync, hostLinks, log: loggers.CreateLogger<HostVaultAudit>(), trustDomain: () => settings.SuiteTrust().TrustDomain());
                var host = new ServiceHost(settings, containers, loggers.CreateLogger<ServiceHost>())
                {
                    Endpoints = endpoints,
                    VaultSecrets = vaultSecrets,
                    VaultCertificate = trustKeeper is null ? null
                        : new HostVaultCertificate(vaultSecrets, trustKeeper, log: loggers.CreateLogger<HostVaultCertificate>(), keys: settings.SuiteTrust(master).Keys),
                    ReconcilerCertificate = trustKeeper is null ? null
                        : new HostVaultCertificate(vaultSecrets, trustKeeper, log: loggers.CreateLogger<HostVaultCertificate>(), kind: DbDataKit.Trust.SuiteKinds.Reconciler,
                            keys: settings.SuiteTrust(master).Keys),
                    VaultReconciler = trustKeeper is null ? null : new HostVaultReconciler(vaultSecrets, trustKeeper.ZonePartAsync,
                        (node, certificate, intermediates) => HostVaultSetUp.NodeClient(settings.SuiteTrust(), node, certificate, intermediates), log: loggers.CreateLogger<HostVaultReconciler>(),
                        links: hostLinks, refusal: vaultSetUp!.RefusalAsync, repin: vaultSetUp!.RepinClusterRolesAsync),
                    VaultSealKey = trustKeeper is null ? null : new HostVaultSealKey(vaultSecrets, trustKeeper, settings.SuiteTrust(), log: loggers.CreateLogger<HostVaultSealKey>()),
                    VaultSetUp = vaultSetUp,
                    VaultWatch = trustKeeper is null ? null : new HostVaultWatch(vaultSecrets,
                        (node, certificate) => HostVaultSetUp.NodeClient(settings.SuiteTrust(), node, certificate, vaultSecrets.ClientIntermediates()),
                        new HostVaultSnapshots(settings.VaultBackupDirectory), hostLinks, log: loggers.CreateLogger<HostVaultWatch>()),
                    VaultAudit = audit,
                    Signer = signer,
                    SignerCopies = signer is null ? null : new HostSignerCopies(settings, master),
                    RemoteJoins = settings.Console is { } remote ? RemoteServiceJoins.For(remote, settings.SuiteTrust(master)) : null,
                    Trust = trustKeeper,
                    OwnJoin = runsConsole ? new ConsoleMachineJoin(settings, containers, () =>
                    {
                        var master = HostMasterKey.For(settings, path);
                        master.Ensure();
                        return master.MachineKey();
                    }) : null,
                };
                api.Statuses = async ct => attested.Mark(await host.StatusAsync(ct));
                api.Logs = host.LogsAsync;
                api.Outbound = host.OutboundAsync;
                api.VaultAudit = host.VaultAuditAsync;
                api.ImportedPolicy = new HostImportedPolicies(settings).Read;

                IReadOnlyList<ServiceStatus> started;
                try
                {
                    started = await host.StartAsync(stop);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    return 0;
                }
                await WriteAsync(output, attested.Mark(started));
                var watch = upgrades.WatchToken(stop);
                var ready = self is null ? Task.CompletedTask : MarkReadyAsync(self, settings, path, host, containers, loggers.CreateLogger("DbDataKit.Host.HostContainer"), watch);
                // in the keeper's VM, a newer seed's release is applied once the host is first ready
                if (self is not null && firstStart && OperatingSystem.IsLinux())
                    seedWork = WatchSeedAsync(ready, upgrades, path, () => answered.TrySetResult(), loggers.CreateLogger("DbDataKit.VmKeeper.GuestSeed"), parts.Token);
                await host.WatchAsync(watch);
                await ready;
                if (stop.IsCancellationRequested) break;
                if (!await upgrades.RunWaitingAsync(stop)) continue;
                if (handedOver is not null)
                {
                    // the next host runs the services: once the work has kept how it ended and the command that asked has its answer (or 10 seconds
                    // later, when the console asked), this host removes its own container, which ends it
                    await Task.WhenAny(Task.WhenAll(upgrades.Settled, answered.Task), Task.Delay(TimeSpan.FromSeconds(10), stop)).ContinueWith(_ => { }, TaskScheduler.Default);
                    await RemoveOwnContainerAsync(self!, handedOver, containers, loggers.CreateLogger("DbDataKit.Host.HostContainer"));
                    await Task.Delay(Timeout.Infinite, stop).ContinueWith(_ => { }, TaskScheduler.Default);
                    break;
                }
                try
                {
                    settings = HostSettingsFile.Load(path);
                }
                catch (HostSettingsException e)
                {
                    await error.WriteLineAsync($"After the upgrade the host cannot read its settings again, so it stops: {e.Message}");
                    return 1;
                }
                settings = HostJoinPending.Apply(settings);
                upgrades.Settings = settings;
            }
        }
        finally
        {
            runs?.Dispose();
            await parts.CancelAsync();
            try
            {
                await Task.WhenAll([.. containerParts, seedWork]);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or System.Net.Sockets.SocketException)
            {
                // recovery: one part of the container ended, and the others stop with it
                loggers.CreateLogger("DbDataKit.Host.HostContainer").LogDebug(e, "A part of the host's container ended with: {Problem}", e.Message);
            }
        }
        await output.WriteLineAsync("The host service stopped; the service containers keep running.");
        return 0;
    }

    /// <summary><c>settings init</c>, which the install runs: writes the first settings file from a release's image list.</summary>
    /// <summary>
    /// An image on this machine that <c>check</c> starts its AppArmor check from: the image of the host's container this command runs in, or that its
    /// one-off container was told, else the first image of the settings (the runtime image, then each service's) the platform has. Null when none is
    /// there yet, before the host's first start pulled them.
    /// </summary>
    private static async Task<string?> CheckImageAsync(DockerApi docker, HostSettings settings, CancellationToken stop)
    {
        if (HostContainerSelf.Name is { } self && await docker.TryInspectAsync(self, stop) is { } inspected && inspected["Config"]?["Image"]?.GetValue<string>() is { Length: > 0 } own)
            return own;
        if (Environment.GetEnvironmentVariable(HostContainerSpec.ImageVariable) is { Length: > 0 } told) return told;
        foreach (var image in new[] { settings.Runtime }.Concat(settings.Services.Select(s => s.Image)).OfType<string>())
            if (await docker.ImageExistsAsync(image, stop)) return image;
        return null;
    }

    // the container runtimes the platform has, asked when the host starts; a platform that does not answer ends the host's start, with the whole
    // exception in the host's log and its words and id on the error output
    [DbDataKit.Failures.FailureEdge("the host's start, when it asks the container platform for its runtimes")]
    private static async Task<string?> ContainerRuntimeAsync(DockerApi docker, string platform, bool keeperVm, ILogger log, TextWriter error, CancellationToken stop)
    {
        try
        {
            return await HostRuns.ContainerRuntimeAsync(docker, log, keeperVm, stop);
        }
        catch (Exception e) when (e is InvalidOperationException or ContainerPlatformUnavailableException)
        {
            var failure = DbDataKit.Failures.FailureLog.Fail(log, e, "asking the container platform which runtimes it has");
            await error.WriteLineAsync($"The host could not ask {platform} which container runtimes it has: {e.Message} (failure {failure.Id})");
            return null;
        }
    }

    private static async Task<int> InstallAsync(string[] args, TextWriter output, TextWriter error)
    {
        var command = args[0] + (args.Length > 1 ? " " + args[1] : "");
        if (command is not ("settings init" or "settings trust"))
        {
            await error.WriteLineAsync($"dbdatakit: '{command}' is not a command. {Usage}");
            return 2;
        }
        var path = HostSettingsFile.MachineDefaultPath;
        string? images = null;
        var stateDatabase = HostInstall.StateContainerEngine;
        var commits = new List<string>();
        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] == "--settings" && i + 1 < args.Length) path = args[++i];
            else if (args[i] == "--trusted-release-commit" && i + 1 < args.Length && command == "settings init")
            {
                if (!ReleaseAttestation.IsCommit(args[i + 1]))
                {
                    await error.WriteLineAsync($"dbdatakit: --trusted-release-commit is a full commit id (40 hex digits), not '{args[i + 1]}'.");
                    return 2;
                }
                commits.Add(args[++i].ToLowerInvariant());
            }
            else if (command == "settings trust" && !args[i].StartsWith("--", StringComparison.Ordinal)) commits.Add(args[i].ToLowerInvariant());
            else if (args[i] == "--images" && i + 1 < args.Length && command == "settings init") images = args[++i];
            else if (args[i] == "--state-database" && i + 1 < args.Length && command == "settings init") stateDatabase = args[++i];
            else
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of {command}. {Usage}");
                return 2;
            }
        }
        if (!OperatingSystem.IsLinux())
        {
            await error.WriteLineAsync("dbdatakit: the host service runs on Linux.");
            return 2;
        }
        path = Path.GetFullPath(path);
        try
        {
            if (command == "settings trust")
            {
                if (commits.Count == 0 || !File.Exists(path))
                {
                    await error.WriteLineAsync(commits.Count == 0 ? $"dbdatakit: settings trust needs at least one commit. {Usage}" : $"dbdatakit: {HostSettingsFile.Describe(path)} is not there; settings trust adds to the settings file of the machine.");
                    return commits.Count == 0 ? 2 : 1;
                }
                var added = HostInstall.AddTrustedCommits(path, commits);
                await output.WriteLineAsync(added.Count == 0
                    ? $"{HostSettingsFile.Describe(path)} lists the commit{(commits.Count == 1 ? "" : "s")} already."
                    : $"Added {string.Join(", ", added)} to trusted_release_commits of {HostSettingsFile.Describe(path)}.");
                return 0;
            }
            if (images is null)
            {
                await error.WriteLineAsync($"dbdatakit: settings init needs --images, the release's images.json. {Usage}");
                return 2;
            }
            HostInstall.CheckStateDatabase(stateDatabase);
            var release = HostInstall.ReadImages(images);
            if (HostInstall.WriteSettings(path, release, stateDatabase, commits))
            {
                await output.WriteLineAsync($"Wrote {HostSettingsFile.Describe(path)}: the console, the Gateway, the Runner and the Workspace, each from its image of release {release.Version}, " + (stateDatabase == HostInstall.StateContainerEngine
                    ? $"and their state database in a PostgreSQL container the host starts ({release.State})."
                    : "and no state database: name yours in its state: section before the first start."));
                return 0;
            }
            var named = HostSettingsFile.Load(path).Services.ToDictionary(s => s.Name, s => s.Image, StringComparer.Ordinal);
            var other = release.Images.Where(i => named.TryGetValue(i.Key, out var image) && image != i.Value).Select(i => i.Key).ToList();
            await output.WriteLineAsync(other.Count == 0
                ? $"Kept {HostSettingsFile.Describe(path)}: it is the administrator's, and its services run the images of release {release.Version}."
                : $"Kept {HostSettingsFile.Describe(path)}: it is the administrator's. It names other images than release {release.Version} for {string.Join(", ", other)}; "
                  + $"to run this release's, run `dbdatakit upgrade --images {images}`, which keeps a way back.");
            return 0;
        }
        catch (Exception e) when (e is HostSettingsException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync(e is HostSettingsException ? e.Message : $"dbdatakit: {e.Message}");
            return 1;
        }
    }

    /// <summary>
    /// The commands of the state database. For an external server, <c>state logins</c> makes each service's login through an administrator's login
    /// and stores its password in the service's store; <c>state grants</c> prints the statements for an administrator who makes them without the
    /// host, and <c>state password</c> gives one login's password to its service's store. A state container the host starts needs none of them: the
    /// host makes the logins and their passwords itself. <c>state reset</c> makes a service's password again when its login and its store no longer
    /// agree, on either kind.
    /// </summary>
    private static async Task<int> StateAsync(string[] args, TextWriter output, TextWriter error, TextReader? input, CancellationToken stop, ILoggerFactory? logging)
    {
        var verb = args.Length > 1 ? args[1] : "";
        if (verb is not ("logins" or "grants" or "password" or "reset"))
        {
            await error.WriteLineAsync($"dbdatakit: state takes logins, grants, password or reset. {Usage}");
            return 2;
        }
        var path = HostSettingsFile.MachineDefaultPath;
        string? named = null, admin = null;
        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] == "--settings" && i + 1 < args.Length) path = args[++i];
            else if (args[i] == "--admin" && i + 1 < args.Length && verb is "logins" or "reset") admin = args[++i];
            else if (!args[i].StartsWith('-') && named is null) named = args[i];
            else
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of state {verb}. {Usage}");
                return 2;
            }
        }
        if (verb is "password" or "reset" && named is null)
        {
            await error.WriteLineAsync($"dbdatakit: state {verb} names the service whose login's password it {(verb == "reset" ? "makes again" : "stores")}, like `dbdatakit state {verb} runner`. {Usage}");
            return 2;
        }
        if (!OperatingSystem.IsLinux())
        {
            await error.WriteLineAsync("dbdatakit: the host service runs on Linux.");
            return 2;
        }
        HostSettings settings;
        try
        {
            settings = HostSettingsFile.Load(path);
        }
        catch (HostSettingsException e)
        {
            await error.WriteLineAsync(e.Message);
            return 1;
        }
        if (settings.State is not { } state)
        {
            await error.WriteLineAsync($"dbdatakit: {HostSettingsFile.Describe(path)} names no state database (`state`), so each service's own settings file names its database and login.");
            return 1;
        }
        var services = settings.Services.Where(s => named is null || s.Name == named).ToList();
        if (services.Count == 0)
        {
            await error.WriteLineAsync($"dbdatakit: {HostSettingsFile.Describe(path)} does not run a service named '{named}'; it runs {string.Join(", ", settings.Services.Select(s => s.Name))}.");
            return 1;
        }
        if (state.Image is not null)
        {
            if (verb == "reset" && admin is null) return await ResetAsync(settings, path, services[0], null, output, error, stop, logging);
            await error.WriteLineAsync(verb == "reset"
                ? $"dbdatakit: {HostSettingsFile.Describe(path)} has the host start the state database (`state.image`), whose logins the host changes itself; state reset takes no --admin there."
                : $"dbdatakit: {HostSettingsFile.Describe(path)} has the host start the state database (`state.image`), and the host makes each service's login and stores its password itself.");
            return 1;
        }

        if (verb == "grants")
        {
            await output.WriteLineAsync($"-- run as an administrator of the server in {HostSettingsFile.Describe(path)}; the database {HostStateServer.DatabaseOf(state.Connection)} must be there");
            foreach (var each in services)
                foreach (var line in HostStateServer.Grants(state, each.Name, each.Group))
                    await output.WriteLineAsync(line);
            return 0;
        }
        if (verb is "logins" or "reset")
        {
            if (admin is null)
            {
                await error.WriteLineAsync(verb == "reset"
                    ? $"dbdatakit: {HostSettingsFile.Describe(path)} names an external state server: name an administrator's login there with --admin <login>, whose password the host asks for or reads when piped, and the host sets the {named}'s new password itself. Or set it on the server yourself and give it to the {named}'s store with `dbdatakit state password {named}`."
                    : $"dbdatakit: state logins makes the logins through an administrator's login of the state server: name it with --admin <login>, whose password the host asks for or reads when piped. {Usage}");
                return 2;
            }
            if (await ReadAdminAsync(admin, input, error, stop) is not { } login) return 2;
            var server = StateLogins.OnServer(state, login);
            if (verb == "reset") return await ResetAsync(settings, path, services[0], server, output, error, stop, logging);
            return await LoginsAsync(settings, path, services, server, output, error, stop, logging);
        }

        // a person at a terminal types the password without echo, twice, since a mistyped one would keep the service from signing in
        string? password;
        if (input is null && DbDataKit.Cli.HiddenInput.HasTerminal)
        {
            password = DbDataKit.Cli.HiddenInput.Read($"Password of the {named}'s state login: ");
            if (!string.IsNullOrEmpty(password) && DbDataKit.Cli.HiddenInput.Read("Confirm password: ") != password)
            {
                await error.WriteLineAsync("dbdatakit: the passwords do not match; nothing done.");
                return 2;
            }
        }
        else password = await (input ?? Console.In).ReadLineAsync(stop);
        if (string.IsNullOrEmpty(password))
        {
            await error.WriteLineAsync("dbdatakit: the password is typed at the terminal or is the first line of standard input, and none came.");
            return 2;
        }
        var service = services[0];
        var stored = await WithOwnEndpointsAsync(settings, path, stop, logging, host => host.StoreStatePasswordAsync(service, password, stop));
        if (stored is not null)
        {
            await error.WriteLineAsync($"dbdatakit: the {service.Name}'s state password was not stored: {stored}");
            return 1;
        }
        await output.WriteLineAsync($"Stored the password of the {service.Name}'s login {HostStateServer.LoginOf(service)} in the {service.Name}'s own store, as {HostStateServer.PasswordSecret}.");
        return 0;
    }

    /// <summary><c>state logins</c>: each service's login on the external server, one line each; the exit code is 1 when one of them failed.</summary>
    private static async Task<int> LoginsAsync(HostSettings settings, string path, IReadOnlyList<HostedService> services, IStateLogins server, TextWriter output, TextWriter error, CancellationToken stop, ILoggerFactory? logging)
    {
        var failed = 0;
        var problem = await WithOwnEndpointsAsync(settings, path, stop, logging, async host =>
        {
            foreach (var service in services)
            {
                var login = HostStateServer.LoginOf(service);
                var (step, why) = await host.MakeStateLoginAsync(service, server, stop);
                if (step == StateLoginStep.Failed)
                {
                    failed++;
                    await error.WriteLineAsync($"dbdatakit: the {service.Name}'s login {login} was not made: {why}");
                }
                else
                {
                    await output.WriteLineAsync(step == StateLoginStep.Kept
                        ? $"{service.Name,-10} {login}: kept; the {service.Name}'s store holds its password."
                        : $"{service.Name,-10} {login}: made on the server, with a new password stored in the {service.Name}'s own store as {HostStateServer.PasswordSecret}.");
                }
            }
            return null;
        });
        if (problem is not null)
        {
            await error.WriteLineAsync($"dbdatakit: the logins were not made: {problem}");
            return 1;
        }
        return failed == 0 ? 0 : 1;
    }

    /// <summary>
    /// The password of the administrator's login <paramref name="admin"/>: typed without echo at a terminal, or the first line of piped standard
    /// input. It is kept only in memory, for this command. Null, with the reason written, when none came.
    /// </summary>
    private static async Task<HostAdminLogin?> ReadAdminAsync(string admin, TextReader? input, TextWriter error, CancellationToken stop)
    {
        var password = input is null && !Console.IsInputRedirected
            ? DbDataKit.Cli.HiddenInput.Read($"Password of {admin}: ")
            : await (input ?? Console.In).ReadLineAsync(stop);
        if (!string.IsNullOrEmpty(password)) return new HostAdminLogin(admin, password);
        await error.WriteLineAsync($"dbdatakit: the password of {admin} is typed at the terminal or is the first line of standard input, and none came.");
        return null;
    }

    /// <summary><c>state reset &lt;service&gt;</c>, in the state container the host starts or, with <paramref name="server"/>, on an external server.</summary>
    private static async Task<int> ResetAsync(HostSettings settings, string path, HostedService service, IStateLogins? server, TextWriter output, TextWriter error, CancellationToken stop, ILoggerFactory? logging)
    {
        var problem = await WithOwnEndpointsAsync(settings, path, stop, logging, host => host.ResetStateLoginAsync(service, stop, server));
        if (problem is not null)
        {
            await error.WriteLineAsync($"dbdatakit: the {service.Name}'s state login was not reset: {problem}");
            return 1;
        }
        await output.WriteLineAsync($"The {service.Name}'s login {HostStateServer.LoginOf(service)} has a new password, stored in the {service.Name}'s own store as {HostStateServer.PasswordSecret}, and the {service.Name} starts again with it.");
        return 0;
    }

    /// <summary>
    /// The host's report of the machine and of the services <paramref name="only"/> names, from the settings file as it is now, so a change an upgrade
    /// wrote is in it. A file that cannot be read is answered as the reason.
    /// </summary>
    private static System.Text.Json.Nodes.JsonObject ConfigReport(string path, IReadOnlyCollection<string>? only, DateTimeOffset? masterKeyRotated)
    {
        try
        {
            return HostConfigReport.For(HostSettingsFile.Load(path), path, only, masterKeyRotated);
        }
        catch (Exception e) when (e is HostSettingsException or IOException or UnauthorizedAccessException)
        {
            return new System.Text.Json.Nodes.JsonObject { ["unavailable"] = $"The host could not read its settings file {HostSettingsFile.Describe(path)}: {e.Message}" };
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> with a <see cref="ServiceHost"/> that serves endpoints from this command's own relay, the service's key derived
    /// from the host's master key, as the host service does for the service's own container: the short-lived container a password is stored from
    /// needs one. Returns why the work did not succeed, or null.
    /// </summary>
    private static async Task<string?> WithOwnEndpointsAsync(HostSettings settings, string path, CancellationToken stop, ILoggerFactory? logging, Func<ServiceHost, Task<string?>> work)
    {
        using var docker = new DockerApi(settings.Platform);
        if (!await docker.PingAsync(stop))
            return $"no container platform answers on {settings.Platform}: start Docker (or rootful Podman's socket), or name its socket as `platform` in {HostSettingsFile.Describe(path)}.";
        using var ownLogging = logging is null ? OwnLogging(LogLevel.Warning) : null;
        var loggers = logging ?? ownLogging!;
        var master = HostMasterKey.For(settings, path);
        var api = new HostApi(master.ServiceKey, loggers.CreateLogger<HostApi>()) { State = settings.State, Stopping = stop, OtherKey = master.OtherServiceKey };
        await using var endpoints = new HostEndpoints(RelayFor(settings), api, new DockerContainerProcesses(settings.Platform), loggers.CreateLogger<HostEndpoints>());
        if (endpoints.Check() is { } noRelay) return noRelay;
        var host = new ServiceHost(settings, new DockerServiceContainers(docker), loggers.CreateLogger<ServiceHost>()) { Endpoints = endpoints };
        try
        {
            return await work(host);
        }
        catch (Exception e) when (e is InvalidOperationException or ContainerPlatformUnavailableException)
        {
            return e.Message;
        }
    }

    /// <summary>
    /// <c>front show</c>: what the host's front on Windows needs of this host, as one line of JSON (<see cref="HostFrontPlan"/>): each service, the
    /// ports it publishes, and the key the front signs its header for it with, and the second key while a rotation of the master key is unfinished.
    /// The host on Windows asks for it through the VM keeper's channel, which only the machine's administrators reach.
    /// Design: docs/host-service.md#on-windows-in-the-vm-keepers-vm
    /// </summary>
    private static async Task<int> FrontShowAsync(HostSettings settings, string path, TextWriter output, TextWriter error)
    {
        var master = HostMasterKey.For(settings, path);
        try
        {
            master.Ensure();
            await output.WriteLineAsync(HostFrontPlan.Of(settings, master.ServiceKey, master.OtherServiceKey).ToJson());
            return 0;
        }
        catch (Exception e) when (e is HostSettingsException or DbDataKit.Secrets.Store.KeyPermissionException or IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            await error.WriteLineAsync($"The host's master key in {settings.Describe(settings.KeyFolder)} cannot be used: {e.Message}");
            return 1;
        }
    }

    /// <summary>
    /// A command that is not the host's own: the console of this machine answers it. The words are passed on as they were typed, without the host's
    /// <c>--settings &lt;file&gt;</c>, with what was piped into this command on the console's standard input. At a terminal, a <c>secret</c> command that asks for a value
    /// is asked here, without echo, and the answer is piped in, since the console's container has no terminal; any other command gets nothing on its
    /// standard input. The answer's text is printed, cleaned, and its exit code returned.
    /// </summary>
    private static async Task<int> ConsoleAsync(string[] args, TextWriter output, TextWriter error, TextReader? input, CancellationToken stop)
    {
        var path = HostSettingsFile.MachineDefaultPath;
        var words = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--settings" && i + 1 < args.Length) path = args[++i];
            else words.Add(args[i]);
        }
        if (words.Count == 0)
        {
            await error.WriteLineAsync($"dbdatakit: name a command. {Usage}");
            return 2;
        }
        if (!OperatingSystem.IsLinux())
        {
            await error.WriteLineAsync("dbdatakit: the host service runs on Linux.");
            return 2;
        }
        HostSettings settings;
        try
        {
            settings = HostSettingsFile.Load(path);
        }
        catch (HostSettingsException e)
        {
            await error.WriteLineAsync($"dbdatakit: '{words[0]}' is not a command of the host service, and the host asks the console for it with the settings in {HostSettingsFile.Describe(path)}: {e.Message}");
            return 1;
        }
        byte[]? piped = null;
        if (input is not null)
        {
            var buffer = new char[ConsoleCommands.MaxInputBytes + 1];
            var read = 0;
            int got;
            while (read < buffer.Length && (got = await input.ReadAsync(buffer.AsMemory(read), stop)) > 0) read += got;
            piped = System.Text.Encoding.UTF8.GetBytes(buffer, 0, read);
            if (piped.Length > ConsoleCommands.MaxInputBytes)
            {
                await error.WriteLineAsync($"dbdatakit: the host passes at most {ConsoleCommands.MaxInputBytes} bytes of standard input to the console.");
                return 2;
            }
        }
        else if (SecretWords(words) is { } secret && DbDataKit.Secrets.Cli.SecretCli.PromptFor(secret) is { } prompt && DbDataKit.Cli.HiddenInput.HasTerminal)
        {
            // the service's container has no terminal to ask on, so the host asks the person here, without echo, and pipes the answer in
            var typed = DbDataKit.Secrets.Cli.SecretCli.Ask(new DbDataKit.Secrets.Cli.SystemConsole(), prompt);
            if (typed is null) return 1;
            piped = System.Text.Encoding.UTF8.GetBytes(typed + "\n");
        }
        using var docker = new DockerApi(settings.Platform);
        if (!await docker.PingAsync(stop))
        {
            await error.WriteLineAsync($"No container platform answers on {settings.Platform}: start Docker (or rootful Podman's socket), or name its socket as `platform` in {HostSettingsFile.Describe(path)}.");
            return 1;
        }
        try
        {
            var answer = await ConsoleCommands.AskAsync(settings, new DockerServiceContainers(docker), words, stop, piped);
            await output.WriteAsync(answer.Output);
            await error.WriteAsync(answer.Errors);
            return answer.ExitCode;
        }
        catch (ConsoleCommandException e)
        {
            await error.WriteLineAsync($"dbdatakit: {e.Message}");
            return 1;
        }
    }

    // the words after `secret` when the command is a service's secret command (`secret set ...`, `runner secret set ...`); null for any other
    private static List<string>? SecretWords(IReadOnlyList<string> words)
    {
        var skip = words.Count > 0 && DbDataKit.Hosting.Startup.SuiteServices.All.Any(s => s.ShortName == words[0]) ? 1 : 0;
        return words.Count > skip && words[skip] == "secret" ? [.. words.Skip(skip + 1)] : null;
    }

    /// <summary>
    /// The upgrade commands: <c>upgrade --images</c> upgrades the services to a release's images with a way back, <c>upgrade rollback</c> goes back,
    /// <c>upgrade finish</c> drops the way back. Each runs with the host service stopped and leaves the services stopped for its next start.
    /// </summary>
    // a release's files checked as the install and an upgrade check them: the attestation, then each file the release's SHA256SUMS lists
    private static async Task<int> ReleaseAsync(string[] args, TextWriter output, TextWriter error, ReleaseTrust trust)
    {
        string? given = null, settingsPath = null;
        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] == "--settings" && i + 1 < args.Length) settingsPath = args[++i];
            else if (given is null && !args[i].StartsWith("--", StringComparison.Ordinal)) given = args[i];
            else
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of release check. {Usage}");
                return 2;
            }
        }
        if (args.Length < 2 || args[1] != "check" || given is null)
        {
            await error.WriteLineAsync($"dbdatakit: release takes check and the release's folder. {Usage}");
            return 2;
        }
        var folder = Path.GetFullPath(given);
        try
        {
            // the machine's further trusted commits, from the settings file named or the default one when it is there
            var settingsFile = settingsPath ?? HostSettingsFile.MachineDefaultPath;
            if (settingsPath is not null || File.Exists(settingsFile)) trust = trust.For(HostSettingsFile.Load(settingsFile));
            var bundle = Path.Combine(folder, ReleaseTrust.BundleFile);
            var attested = ReleaseAttestation.Verify(bundle, trust);
            await output.WriteLineAsync($"{bundle}: attested by {attested.Identity} at the commit {attested.Commit} ({trust.Signer.CommitUrl(attested.Commit)})" +
                (attested.ByListedCommit ? ", a commit trusted_release_commits lists." : "."));
            var sums = Path.Combine(folder, HostRelease.SumsFile);
            var listed = File.Exists(sums)
                ? File.ReadAllLines(sums).Select(l => l.Split(' ', 2, StringSplitOptions.TrimEntries)).Where(p => p.Length == 2).Select(p => p[1].TrimStart('*')).ToList()
                : [];
            var problems = 0;
            foreach (var file in listed.Prepend(HostRelease.SumsFile).Where(f => File.Exists(Path.Combine(folder, f))))
            {
                await using var stream = File.OpenRead(Path.Combine(folder, file));
                var hash = Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(stream));
                var named = attested.Names(hash);
                if (!named) problems++;
                await output.WriteLineAsync($"{file,-40} {(named ? "attested" : $"NOT ATTESTED: its SHA-256 {hash} is not one the attestation names")}");
            }
            // the images, once the files are the release's: images.json is read as an upgrade reads it
            if (problems == 0 && File.Exists(Path.Combine(folder, "images.json")))
            {
                var release = HostRelease.Read(Path.Combine(folder, "images.json"), trust);
                foreach (var (name, image) in release.Images.Append(KeyValuePair.Create("runtime", release.Runtime)).Append(KeyValuePair.Create("state", release.State)).Append(KeyValuePair.Create("egress", release.Egress)).Append(KeyValuePair.Create("host", release.Host ?? "")).Where(p => p.Value.Length > 0))
                {
                    var why = HostRelease.Unattested(image, release.Attested);
                    if (why is not null) problems++;
                    await output.WriteLineAsync($"{name,-40} {image} {(why is null ? "attested" : "NOT ATTESTED")}");
                }
            }
            if (problems > 0)
            {
                await error.WriteLineAsync($"dbdatakit: {problems} of the release's files or images in {folder} are not the ones {attested.Identity} made.");
                return 1;
            }
            return 0;
        }
        catch (HostSettingsException e)
        {
            await error.WriteLineAsync($"dbdatakit: {e.Message}");
            return 1;
        }
    }

    private static async Task<int> UpgradeAsync(string[] args, TextWriter output, TextWriter error, TextReader? input, CancellationToken stop, ILoggerFactory? logging, ReleaseTrust trust)
    {
        var verb = args.Length > 1 && args[1] is "rollback" or "finish" ? args[1] : "";
        var path = HostSettingsFile.MachineDefaultPath;
        string? images = null, admin = null;
        for (var i = verb.Length == 0 ? 1 : 2; i < args.Length; i++)
        {
            if (args[i] == "--settings" && i + 1 < args.Length) path = args[++i];
            else if (args[i] == "--images" && i + 1 < args.Length && verb.Length == 0) images = args[++i];
            else if (args[i] == "--admin" && i + 1 < args.Length) admin = args[++i];
            else
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of upgrade{(verb.Length == 0 ? "" : " " + verb)}. {Usage}");
                return 2;
            }
        }
        if (verb.Length == 0 && images is null)
        {
            await error.WriteLineAsync($"dbdatakit: upgrade needs --images, the release's images.json with its SHA256SUMS beside it; or rollback or finish. {Usage}");
            return 2;
        }
        if (!OperatingSystem.IsLinux())
        {
            await error.WriteLineAsync("dbdatakit: the host service runs on Linux.");
            return 2;
        }
        // in the host's container, the running host does the work itself, with a handover to the release's host image
        if (HostContainerSelf.Name is not null && File.Exists(HostContainerSelf.ControlSocket))
        {
            HostAdminLogin? given = null;
            if (admin is not null && (given = await ReadAdminAsync(admin, input, error, stop)) is null) return 2;
            var body = new System.Text.Json.Nodes.JsonObject();
            if (images is not null) body["images"] = Path.GetFullPath(images);
            if (given is not null) body["admin"] = new System.Text.Json.Nodes.JsonObject { ["login"] = given.Login, ["password"] = given.Password };
            return await AskHostAsync(new System.Text.Json.Nodes.JsonObject { [verb.Length == 0 ? "upgrade" : verb] = body }, output, error, stop);
        }
        HostSettings settings;
        ReleaseImages? release = null;
        try
        {
            settings = HostSettingsFile.Load(path);
            // the release is checked before anything else: a file whose hash the release does not list changes nothing
            if (images is not null)
            {
                release = HostRelease.Read(images, trust.For(settings));
                HostAttestedImages.Keep(images, release, settings);
            }
        }
        catch (Exception e) when (e is HostSettingsException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync(e.Message);
            return 1;
        }
        HostAdminLogin? login = null;
        if (admin is not null && (login = await ReadAdminAsync(admin, input, error, stop)) is null) return 2;
        using var docker = new DockerApi(settings.Platform);
        if (!await docker.PingAsync(stop))
        {
            await error.WriteLineAsync($"No container platform answers on {settings.Platform}: start Docker (or rootful Podman's socket), or name its socket as `platform` in {HostSettingsFile.Describe(path)}.");
            return 1;
        }
        using var ownLogging = logging is null ? OwnLogging(LogLevel.Information) : null;
        var upgrade = new HostUpgrade(settings, path, new DockerServiceContainers(docker), (logging ?? ownLogging!).CreateLogger<HostUpgrade>());
        try
        {
            if (verb == "rollback")
            {
                var back = await upgrade.RollbackAsync(login, stop);
                await output.WriteLineAsync($"Rolled back the upgrade to release {back.Release}: the state database {back.Database} and the host folders are as they were before it, and {HostSettingsFile.Describe(path)} names the images the services ran then. Start the host again: dbdatakit serve --settings {path}");
                return 0;
            }
            if (verb == "finish")
            {
                var kept = await upgrade.FinishAsync(login, stop);
                await output.WriteLineAsync($"Kept the upgrade to release {kept.Release}: the way back ({kept.Copy} and the copies of the host folders) is dropped.");
                return 0;
            }
            var result = await upgrade.UpgradeAsync(release!, login, stop);
            if (result.StateKept is { } stays) await output.WriteLineAsync(stays);
            if (!result.Upgraded)
            {
                await output.WriteLineAsync($"The services in {HostSettingsFile.Describe(path)} run the images of release {release!.Version} already; nothing changed.");
                return 0;
            }
            foreach (var (service, from, to) in result.Changes) await output.WriteLineAsync($"{service,-10} {from} -> {to}");
            await output.WriteLineAsync($"Upgraded {HostSettingsFile.Describe(path)} to the images of release {release!.Version} (commit {release.Commit}), with a way back. Start the host again: dbdatakit serve --settings {path}. " +
                "Each service's new image migrates the state at its first start. `dbdatakit upgrade rollback` goes back to the images, the state and the host folders of before; `dbdatakit upgrade finish` keeps the upgrade and drops the way back.");
            return 0;
        }
        catch (Exception e) when (e is HostUpgradeException or HostSettingsException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"dbdatakit: {e.Message}");
            return 1;
        }
    }

    /// <summary>
    /// Asks <c>serve</c> in this container, through its control socket, for the work <paramref name="request"/> names, and prints each step and how it
    /// ended: 0 when it went through, 1 when it was refused or failed.
    /// </summary>
    private static async Task<int> AskHostAsync(System.Text.Json.Nodes.JsonObject request, TextWriter output, TextWriter error, CancellationToken stop)
    {
        System.Text.Json.Nodes.JsonObject result;
        try
        {
            result = await HostControl.AskAsync(HostContainerSelf.ControlSocket, request, text => output.WriteLine(text), stop);
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or System.Text.Json.JsonException)
        {
            await error.WriteLineAsync($"dbdatakit: the host's control socket did not answer: {e.Message}");
            return 1;
        }
        var message = result["message"]?.GetValue<string>() ?? result["error"]?.GetValue<string>() ?? "the host gave no answer";
        if (result["ok"]?.GetValue<bool>() == true)
        {
            await output.WriteLineAsync(message);
            return 0;
        }
        await error.WriteLineAsync($"dbdatakit: {message}");
        return 1;
    }

    // the way back an upgrade left on this machine, or null; a record that cannot be read is reported by the upgrade commands, not by status
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static HostRollbackRecord? WayBack(HostSettings settings, string path, IServiceContainers platform)
    {
        try
        {
            return new HostUpgrade(settings, path, platform).Pending();
        }
        catch (Exception e) when (e is HostUpgradeException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The host's relay folder: <c>relay</c> beside the program, where its release puts the relay of each container's endpoint.</summary>
    public static string RelayFolder { get; set; } = Path.Combine(AppContext.BaseDirectory, "relay");

    /// <summary>
    /// The relay folder the services' containers mount for a command that starts them. The program of the host image runs in a container, in the
    /// host's own or in a one-off one of the machine's command, and the platform mounts only paths of the machine: there the relay is copied into
    /// the host's folders first, as <c>serve</c> does. A program on the machine gives its own folder.
    /// </summary>
    private static string RelayFor(HostSettings settings)
    {
        var inImage = HostContainerSelf.Name is not null
            || string.Equals(Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('/'), Path.GetDirectoryName(HostContainerSpec.ProgramPath), StringComparison.Ordinal);
        if (!inImage) return RelayFolder;
        var relay = HostContainerSelf.RelayFolderIn(settings.Folders);
        HostContainerSelf.CopyRelay(RelayFolder, relay);
        return relay;
    }

    private static async Task<int> KeyAsync(string command, string file, HostSettings settings, string path, TextReader? input, TextWriter output, TextWriter error, CancellationToken stop)
    {
        string? line;
        if (input is null && !Console.IsInputRedirected)
        {
            // a person at a terminal types the passphrase without echo, as `secret key-backup` asks it; a passphrase being chosen is asked twice
            line = DbDataKit.Cli.HiddenInput.Read("Passphrase: ");
            if (string.IsNullOrEmpty(line))
            {
                await error.WriteLineAsync("dbdatakit: no passphrase was typed; nothing done.");
                return 2;
            }
            if (command == "key export" && DbDataKit.Cli.HiddenInput.Read("Confirm passphrase: ") != line)
            {
                await error.WriteLineAsync("dbdatakit: the passphrases do not match; nothing done.");
                return 2;
            }
        }
        else
        {
            line = await (input ?? Console.In).ReadLineAsync(stop);
            if (string.IsNullOrEmpty(line))
            {
                await error.WriteLineAsync("dbdatakit: the passphrase is the first line of standard input, and none came.");
                return 2;
            }
        }
        using var passphrase = DbDataKit.Secrets.SecretValue.From(line);
        var master = HostMasterKey.For(settings, path);
        try
        {
            if (command == "key export")
            {
                master.Ensure();
                master.Export(file, passphrase);
                await output.WriteLineAsync($"The host's master key is in {file}, sealed under the passphrase. Keep the file out of git and the passphrase apart from it; `dbdatakit key import` reads it on the machine that takes this host's place.");
            }
            else
            {
                master.CheckProtection();
                var result = await master.ImportAsync(file, passphrase, stop);
                await output.WriteLineAsync($"The host derives the services' keys from the master key {result.ActiveKeyId} of {file} from its next start. Restart the host service.");
            }
            return 0;
        }
        catch (Exception e) when (e is DbDataKit.Secrets.Store.SecretStoreException or DbDataKit.Secrets.Store.KeyPermissionException or HostSettingsException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"dbdatakit: {e.Message}");
            return 1;
        }
    }

    /// <summary>
    /// <c>key rotate</c>: a new master key, each service's key ring written again under it in a container of the service's image, whose endpoint this
    /// command serves with the new key and the old one as the other; then the old master key is deleted. A service that could not be rewrapped keeps
    /// the old one's key and runs on; the command says which, and running it again goes on.
    /// </summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static async Task<int> RotateAsync(HostSettings settings, string path, TextWriter output, TextWriter error, CancellationToken stop, ILoggerFactory? logging)
    {
        var master = HostMasterKey.For(settings, path);
        using var docker = new DockerApi(settings.Platform);
        using var ownLogging = logging is null ? OwnLogging(LogLevel.Warning) : null;
        var loggers = logging ?? ownLogging!;
        // one rotation at a time: beside the key's folder, as the key ring keeps its own lock
        FileStream gate;
        try
        {
            master.Ensure();
            gate = new FileStream(master.Folder.TrimEnd('/') + ".rotate.lock", new FileStreamOptions
            {
                Mode = FileMode.OpenOrCreate,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                Options = FileOptions.DeleteOnClose,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
        }
        catch (HostSettingsException e)
        {
            await error.WriteLineAsync(e.Message);
            return 1;
        }
        catch (Exception e) when (e is DbDataKit.Secrets.Store.KeyPermissionException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await error.WriteLineAsync($"dbdatakit: the master key in {settings.Describe(settings.KeyFolder)} cannot be rotated now: {e.Message}");
            return 1;
        }
        await using var _ = gate;
        // the containers this command starts get the new master key's key and the old one's as the other
        var api = new HostApi(s => master.RewrapKeys(s).Key, loggers.CreateLogger<HostApi>()) { State = settings.State, Stopping = stop, OtherKey = s => master.RewrapKeys(s).Other };
        await using var endpoints = new HostEndpoints(RelayFor(settings), api, new DockerContainerProcesses(settings.Platform), loggers.CreateLogger<HostEndpoints>());
        if (endpoints.Check() is { } noRelay)
        {
            await error.WriteLineAsync(noRelay);
            return 1;
        }
        var containers = new DockerServiceContainers(docker);
        var host = new ServiceHost(settings, containers, loggers.CreateLogger<ServiceHost>()) { Endpoints = endpoints };
        // the signer's key ring is under the master key too: it is rewrapped in a container of the image its container runs
        var signerImage = HostSigner.RunsFor(settings) ? (await containers.FindAsync($"{settings.Prefix}-{HostSigner.Service}", stop))?.ImageId : null;
        var signer = signerImage is null ? null : new HostSigner(settings, containers, signerImage, endpoints, loggers.CreateLogger<HostSigner>());
        HostKeyRotationResult result;
        try
        {
            result = await new HostKeyRotation(master, settings.Services, host.HasContainerAsync, host.RewrapKeysAsync)
            {
                Others = HostKeyRotation.HostRings(settings, master, signer),
            }.RunAsync(stop);
        }
        catch (Exception e) when (e is InvalidOperationException or ContainerPlatformUnavailableException or InvalidDataException or IOException or DbDataKit.Secrets.Store.KeyPermissionException)
        {
            await error.WriteLineAsync($"dbdatakit: the rotation stopped, and every service still opens its key ring; run `dbdatakit key rotate` again to go on: {e.Message}");
            return 1;
        }
        await output.WriteLineAsync(result.Resumed
            ? $"Went on with the rotation of the master key from {result.From} to {result.To}."
            : $"Made the master key {result.To} to take the place of {result.From}.");
        foreach (var step in result.Steps)
            await output.WriteLineAsync($"{step.Service,-10} {(step.Rewrapped ? "key ring under the new key" : "not rewrapped: " + step.Note)}{(step.Rewrapped && step.Note is not null ? $" ({step.Note})" : "")}");
        if (result.Finished is null)
        {
            await error.WriteLineAsync($"dbdatakit: the rotation has not finished. The services not rewrapped keep the old master key's key and run on; fix what is named above and run `dbdatakit key rotate` again.");
            return 1;
        }
        await output.WriteLineAsync($"The rotation finished, and the master key {result.From} is deleted. An export made before it no longer opens the services' key rings: export the key again with `dbdatakit key export <file>`.");
        return 0;
    }

    // the line `status` prints about the sandboxed runs: the runtime the host runs them on, which is gVisor's where the platform has it registered.
    // Design: docs/host-service.md#gvisor
    internal static string RunsLine(string runtime, string platform) => runtime == SandboxLauncherSettings.GvisorRuntime
        ? $"{"runs",-10} sandboxed runs on gVisor (the runtime {SandboxLauncherSettings.GvisorRuntime})"
        : $"{"runs",-10} sandboxed runs on {runtime}, without gVisor: the container platform at {platform} has no runtime {SandboxLauncherSettings.GvisorRuntime} (docs/host-service.md, \"gVisor\")";

    // the line `status` prints about the copies of the signer's records, on the machine that runs the signer: the newest, or why there is none
    private static string SignerCopiesLine(HostSettings settings, string path)
    {
        var copies = new HostSignerCopies(settings, HostMasterKey.For(settings, path));
        if (copies.Problem() is { } problem) return $"{"copies",-10} warning: {problem}";
        if (copies.Copies() is not [.., var newest]) return $"{"copies",-10} none yet in {copies.Folder}: the host writes the first one at its next look once the signer has records";
        var day = HostSignerCopies.DayOf(newest)!.Value;
        var late = DateOnly.FromDateTime(DateTime.UtcNow).DayNumber - day.DayNumber > 1 ? "; warning: none since, and `dbdatakit journal` says why" : "";
        return $"{"copies",-10} of the signer's records in {copies.Folder}: {copies.Copies().Count}, the newest of {day:yyyy-MM-dd}{late}";
    }

    // the lines `status` prints about the vault node the policy places here: its cluster's health as the node sees it, and its snapshots
    private static async Task<IReadOnlyList<string>> VaultLinesAsync(HostSettings settings, string path, CancellationToken cancel)
    {
        if (settings.VaultImage is null) return [];
        var (node, why) = new HostVaultPlace(settings, settings.SuiteTrust()).Current();
        if (node is null) return [$"{"raft",-10} no node of a zone runs here: {why}"];
        var snapshots = new HostVaultSnapshots(settings.VaultBackupDirectory);
        var links = new DbDataKit.Monitoring.LinkBook();
        try
        {
            var secrets = new HostVaultSecrets(settings.KeyFolder, HostMasterKey.For(settings, path));
            await new HostVaultWatch(secrets, (placed, certificate) => HostVaultSetUp.NodeClient(settings.SuiteTrust(), placed, certificate, secrets.ClientIntermediates()),
                snapshots, links).LookNowAsync(node, cancel, snapshot: false);
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // recovery: status reports what it cannot read and goes on with its other lines
            return [$"{"raft",-10} the host's keys of the vault node cannot be read: {e.Message}"];
        }
        var raft = links.All().FirstOrDefault(l => l.Link == DbDataKit.Monitoring.LinkNames.Raft);
        var lines = new List<string>
        {
            raft is { FailingSince: null, LastSuccess: not null }
                ? $"{"raft",-10} the zone {node.Zone}'s cluster is healthy, as its node {node.ApiAddress} sees it"
                : $"{"raft",-10} warning: {raft?.Message ?? "the host did not reach its node"}",
        };
        if (snapshots.Problem(node.Zone) is { } problem) lines.Add($"{"snapshots",-10} warning: {problem}");
        else if (snapshots.Of(node.Zone) is [.., var newest])
            lines.Add($"{"snapshots",-10} of the zone {node.Zone}'s cluster in {snapshots.Folder}: {snapshots.Of(node.Zone).Count}, the newest of {HostVaultSnapshots.DayOf(node.Zone, newest):yyyy-MM-dd}");
        else lines.Add($"{"snapshots",-10} none yet in {snapshots.Folder}: the host takes the first one at its next look once the cluster is set up");
        return lines;
    }

    // the line `status` prints about the master key: when it was last rotated, or the rotation that has not finished
    private static string MasterKeyLine(HostSettings settings, string path)
    {
        try
        {
            var state = HostMasterKey.For(settings, path).ReadRotation();
            if (state.Running is { } running)
                return $"{"master key",-10} a rotation to {running.To} started on {running.Started:yyyy-MM-dd HH:mm} UTC has not finished: run `dbdatakit key rotate` to go on";
            return state.LastRotated is { } rotated ? $"{"master key",-10} last rotated on {rotated:yyyy-MM-dd HH:mm} UTC" : $"{"master key",-10} never rotated";
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or HostSettingsException)
        {
            return $"{"master key",-10} its record of rotations cannot be read: {e.Message}";
        }
    }

    // the release the services run, with its commit, and the further commits the machine trusts
    private static async Task WriteReleaseAsync(TextWriter output, ReleaseImages? release, ReleaseTrust trust)
    {
        await output.WriteLineAsync(release is null
            ? $"{"release",-10} none of the releases the host holds names every image the services run"
            : $"{"release",-10} {release.Version}, built from the commit {release.Commit} ({trust.Signer.CommitUrl(release.Commit)})" +
              (release.ByListedCommit ? ", trusted because trusted_release_commits lists it" : ""));
        if (trust.Commits.Count > 0)
            await output.WriteLineAsync($"{"trust",-10} {trust.Signer.Describe()}, and on any ref at {string.Join(", ", trust.Commits)} (trusted_release_commits in the settings)");
    }

    /// <summary>
    /// The lines <c>status</c> prints of the host's links, as the serving host last recorded them: when each last worked and its deadline, and what
    /// Monitoring says of it (a warning after an hour of failure, an error from a day before its deadline). None before the host joined a console.
    /// Design: docs/host-service.md#the-hosts-links
    /// </summary>
    public static IEnumerable<string> LinkLines(IReadOnlyList<DbDataKit.Monitoring.LinkHealth> links, DateTimeOffset now)
    {
        foreach (var link in links)
        {
            yield return $"{"link",-10} " + (link.Evaluate(now) is { } finding ? $"{finding.Severity.ToString().ToLowerInvariant()}: {finding.Message}"
                : $"{link.Link} ({link.Peer}): " + (link.LastSuccess is { } ok ? $"last worked at {ok:u}" : "never worked yet") + (link.Deadline is { } d ? $", deadline {d:u}" : ""));
        }
    }

    private static async Task WriteAsync(TextWriter output, IReadOnlyList<ServiceStatus> statuses)
    {
        foreach (var s in statuses)
        {
            var state = s.Problem is not null ? $"not started: {s.Problem}"
                : s.State is null ? "no container"
                : s.State.Value.ToString().ToLowerInvariant() + (s.Health is null ? "" : $", {s.Health}") + (s.Build is null ? "" : $", {s.Build}");
            await output.WriteLineAsync($"{s.Service,-10} {state}");
        }
    }
}
