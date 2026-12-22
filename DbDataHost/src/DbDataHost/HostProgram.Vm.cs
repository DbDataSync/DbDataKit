using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using DbDataKit.Host;
using DbDataKit.Sandbox;
using DbDataKit.VmKeeper;
using Microsoft.Extensions.Logging;

namespace DbDataHost;

public static partial class HostProgram
{
    private const string VmUsage =
        "Usage: dbdatakit vm create --folder <dir> --os fedora-coreos --os-version <version> --image <file> --release <zip> --release-file SHA256SUMS --release-file release.sigstore.json [--release-file <file>]... [--trust-release-commit <commit>]...\n" +
        "                           [--host-settings <host.yaml>] [--load-images <archive>]... [--ignition <file>] [--name <name>] [--cpus <n>] [--memory-mib <n>]\n" +
        "                           [--data-gib <n>] [--publish [<address>:]<port>[:<guest port>]]... [--accel kvm|tcg]\n" +
        "       dbdatakit vm start|status --folder <dir> [--accel kvm|tcg]\n" +
        "       dbdatakit vm stop --folder <dir> [--force] [--accel kvm|tcg]\n" +
        "       dbdatakit vm upgrade --folder <dir> --os-version <version> --image <file> [--accel kvm|tcg]\n" +
        "       dbdatakit vm rollback --folder <dir> [--accel kvm|tcg]\n" +
        "       dbdatakit vm run --folder <dir> [--wait <seconds>] [--accel kvm|tcg] -- <dbdatakit command>...";

    private static readonly TimeSpan ShutdownGrace = TimeSpan.FromMinutes(2);

    /// <summary>
    /// <c>dbdatakit vm ...</c>: keeps the suite's Linux host in a VM of its own (<see cref="VmKeeper"/>), on KVM and QEMU on Linux and on Hyper-V on
    /// Windows, and passes commands to it.
    /// Design: docs/vm-keeper.md#its-commands
    /// </summary>
    private static async Task<int> VmAsync(string[] args, TextWriter output, TextWriter error, CancellationToken stop, ReleaseTrust trust)
    {
        if (args.Length < 2 || args[1] is not ("create" or "start" or "stop" or "status" or "upgrade" or "rollback" or "run"))
        {
            await error.WriteLineAsync($"dbdatakit: vm takes create, start, stop, status, upgrade, rollback or run.\n{VmUsage}");
            return 2;
        }
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
        {
            await error.WriteLineAsync("dbdatakit: the keeper runs its VMs on Linux with KVM and QEMU, and on Windows with Hyper-V.");
            return 2;
        }
        var action = args[1];
        var single = new Dictionary<string, string>(StringComparer.Ordinal);
        var many = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        string[] words = [];
        string[] singles = ["--folder", .. VmCreateSingles, "--accel", "--wait"];
        string[] repeated = VmCreateRepeated;
        var force = false;
        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] == "--" && action == "run")
            {
                words = args[(i + 1)..];
                break;
            }
            if (args[i] == "--force" && action == "stop" && !force)
            {
                force = true;
                continue;
            }
            if (i + 1 < args.Length && singles.Contains(args[i]) && !single.ContainsKey(args[i])) single[args[i]] = args[++i];
            else if (i + 1 < args.Length && repeated.Contains(args[i])) (many.TryGetValue(args[i], out var list) ? list : many[args[i]] = []).Add(args[++i]);
            else
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of vm {action}, or it is given twice or without its value.\n{VmUsage}");
                return 2;
            }
        }
        if (!single.TryGetValue("--folder", out var folder))
        {
            await error.WriteLineAsync($"dbdatakit: vm {action} needs --folder, the VM's folder.\n{VmUsage}");
            return 2;
        }
        try
        {
            IVirtualMachines platform;
            if (OperatingSystem.IsWindows())
            {
                if (single.ContainsKey("--accel")) throw new VmKeeperException("--accel chooses QEMU's accelerator on Linux; on Windows the keeper's VMs run on Hyper-V.");
                platform = new HyperVVirtualMachines();
            }
            else if (OperatingSystem.IsLinux()) platform = new QemuVirtualMachines(single.GetValueOrDefault("--accel", "kvm"));
            else throw new VmKeeperException("The keeper runs its VMs on Linux and Windows only.");
            var keeper = new VmKeeper(folder, platform);
            switch (action)
            {
                case "create":
                {
                    var record = await keeper.CreateAsync(VmCreateOf("vm create", single, many, trust), stop);
                    await output.WriteLineAsync($"Made the VM {record.Name} in {keeper.Folder}: {record.Os} {record.System.Version}, {record.Cpus} CPUs, {record.MemoryMib} MiB, a data disk of {record.DataGib} GiB, the host's release {record.Release}. Start it with `dbdatakit vm start --folder {folder}`.");
                    return 0;
                }
                case "start":
                    await keeper.StartAsync(stop);
                    await output.WriteLineAsync($"Started the VM {keeper.Read().Name}.");
                    return 0;
                case "stop":
                {
                    var stopped = await keeper.StopAsync(ShutdownGrace, force, stop);
                    var name = keeper.Read().Name;
                    await output.WriteLineAsync(stopped switch
                    {
                        VmStopped.ShutDown => $"The VM {name} is shut down.",
                        VmStopped.TurnedOffAfterShutdown => $"The VM {name} shut down, and was turned off since it was not off {ShutdownGrace.TotalMinutes} minutes later.",
                        _ => $"The VM {name} did not shut down within {ShutdownGrace.TotalMinutes} minutes and was turned off, as --force asks.",
                    });
                    return 0;
                }
                case "status":
                {
                    var (record, running) = await keeper.StatusAsync(stop);
                    await output.WriteLineAsync($"{"vm",-10} {record.Name}, {(running ? "running" : "stopped")}");
                    if (platform.Address(keeper.Machine(record)) is { } address) await output.WriteLineAsync($"{"address",-10} {address}, on the keeper's network of this machine");
                    await output.WriteLineAsync($"{"console",-10} {platform.Console(keeper.Machine(record))}");
                    await output.WriteLineAsync($"{"system",-10} {record.Os} {record.System.Version}");
                    if (record.Previous is { } previous) await output.WriteLineAsync($"{"way back",-10} {record.Os} {previous.Version} (`dbdatakit vm rollback` boots it again)");
                    await output.WriteLineAsync($"{"release",-10} {record.Release} of the host service, from the seed disk");
                    return 0;
                }
                case "upgrade":
                {
                    foreach (var needed in new[] { "--os-version", "--image" })
                        if (!single.ContainsKey(needed)) throw new VmKeeperException($"vm upgrade needs {needed}.");
                    var before = keeper.Read().System.Version;
                    var record = await keeper.UpgradeAsync(single["--os-version"], single["--image"], ShutdownGrace, stop);
                    await output.WriteLineAsync($"Upgraded the VM {record.Name} from {record.Os} {before} to {record.System.Version} and started it; the data disk is the same. `dbdatakit vm rollback` goes back to {before}.");
                    return 0;
                }
                case "rollback":
                {
                    var before = keeper.Read().System.Version;
                    var record = await keeper.RollbackAsync(ShutdownGrace, stop);
                    await output.WriteLineAsync($"Rolled the VM {record.Name} back from {record.Os} {before} to {record.System.Version} and started it; the data disk is the same.");
                    return 0;
                }
                default:
                {
                    if (words.Length == 0) throw new VmKeeperException("vm run needs the command to pass after --.");
                    var wait = TimeSpan.FromSeconds(single.ContainsKey("--wait") ? Number(single, "--wait", 1) : 0);
                    await output.FlushAsync(stop);
                    await using var standardOutput = Console.OpenStandardOutput();
                    await using var standardError = Console.OpenStandardError();
                    var input = Console.IsInputRedirected ? Console.OpenStandardInput() : null;
                    return await keeper.RunAsync(words, input, standardOutput, standardError, wait, stop);
                }
            }
        }
        catch (VmKeeperException e)
        {
            await error.WriteLineAsync(e.Message);
            return 1;
        }
    }

    // the options that make a VM, which `vm create` and, on Windows, `service install` take
    private static readonly string[] VmCreateSingles = ["--os", "--os-version", "--image", "--release", "--host-settings", "--ignition", "--name", "--cpus", "--memory-mib", "--data-gib"];
    private static readonly string[] VmCreateRepeated = ["--release-file", "--load-images", "--publish", "--trust-release-commit"];

    private static int Number(IReadOnlyDictionary<string, string> single, string option, int fallback) => single.TryGetValue(option, out var text)
        ? int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : throw new VmKeeperException($"{option} is a whole number above 0, not '{text}'.")
        : fallback;

    /// <summary>
    /// The VM <paramref name="command"/> makes from its options; a missing one is refused naming it, and a release whose files do not check against
    /// <paramref name="trust"/> (with the commits the VM's host settings trust) is refused before anything is made.
    /// </summary>
    private static VmCreate VmCreateOf(string command, IReadOnlyDictionary<string, string> single, IReadOnlyDictionary<string, List<string>> many, ReleaseTrust trust)
    {
        List<string> Many(string option) => many.TryGetValue(option, out var list) ? list : [];
        foreach (var needed in new[] { "--os", "--os-version", "--image", "--release" })
            if (!single.ContainsKey(needed)) throw new VmKeeperException($"{command} needs {needed}.");
        var zip = single["--release"];
        var version = ReleaseZipName().Match(Path.GetFileName(zip)) is { Success: true } match
            ? match.Groups[1].Value
            : throw new VmKeeperException($"{zip} is not named as the host's release zip is (dbdatakit-v<version>-linux-x64.zip).");
        var commits = TrustedCommits(Many("--trust-release-commit"));
        var release = new DbDataKit.VmKeeper.HostRelease(version, zip, Many("--release-file"), commits);
        CheckRelease(release, (single.TryGetValue("--host-settings", out var hostSettings) ? Trusted(trust, hostSettings) : trust).WithCommits(commits));
        return new VmCreate(single.GetValueOrDefault("--name", "dbdatakit"), single["--os"], single["--os-version"], single["--image"],
            release, single.GetValueOrDefault("--host-settings"), Many("--load-images"),
            single.GetValueOrDefault("--ignition"))
        {
            Cpus = Number(single, "--cpus", 2),
            MemoryMib = Number(single, "--memory-mib", 4096),
            DataGib = Number(single, "--data-gib", 40),
            Ports = Many("--publish").Select(PortForward.Parse).ToList(),
        };
    }

    /// <summary>
    /// Checks the host's release zip and its files as <c>install.sh</c> checks them, before the keeper puts them on a seed disk: the attestation
    /// names each, and the release's <c>SHA256SUMS</c> lists each with its hash.
    /// Design: docs/vm-keeper.md#the-seed-disk
    /// </summary>
    private static void CheckRelease(DbDataKit.VmKeeper.HostRelease release, ReleaseTrust trust)
    {
        try
        {
            DbDataKit.Host.HostRelease.CheckFiles(release.Zip, release.Files, trust);
        }
        catch (HostSettingsException e)
        {
            throw new VmKeeperException(e.Message, e);
        }
    }

    /// <summary>
    /// The commits of <c>--trust-release-commit</c>, in lower case: full commit ids. The keeper's own check of the release accepts a release signed at
    /// each, and the seed has the host in the VM list them in its <c>trusted_release_commits</c>.
    /// Design: docs/host-service.md#trusting-a-branchs-release-on-a-test-machine
    /// </summary>
    internal static List<string> TrustedCommits(IEnumerable<string> given)
    {
        var commits = new List<string>();
        foreach (var commit in given)
        {
            if (!ReleaseAttestation.IsCommit(commit)) throw new VmKeeperException($"--trust-release-commit is a full commit id (40 hex digits), not '{commit}'.");
            if (!commits.Contains(commit.ToLowerInvariant())) commits.Add(commit.ToLowerInvariant());
        }
        return commits;
    }

    // the trust with the further commits the host settings at path trust (trusted_release_commits)
    private static ReleaseTrust Trusted(ReleaseTrust trust, string path)
    {
        try
        {
            return trust.For(HostSettingsFile.Load(path));
        }
        catch (HostSettingsException e)
        {
            throw new VmKeeperException(e.Message, e);
        }
    }

    /// <summary>
    /// <c>dbdatakit channel listen [--tcp-from &lt;address&gt;]</c>, inside a VM the keeper keeps: listens at the channel's port, on vsock, or on TCP
    /// taking connections from the keeper's address alone, and serves each command the keeper sends by running this program with the command's words
    /// (<c>dbdatakit-channel.service</c> runs it). It stops when the service stops.
    /// Design: docs/vm-keeper.md#the-channel
    /// </summary>
    private static async Task<int> ChannelAsync(string[] args, TextWriter error, CancellationToken stop)
    {
        IPAddress? from = null;
        if (args is ["channel", "listen", TcpChannelListener.FromOption, var address])
        {
            if (!IPAddress.TryParse(address, out from) || from.AddressFamily != AddressFamily.InterNetwork)
            {
                await error.WriteLineAsync($"dbdatakit: {TcpChannelListener.FromOption} takes the keeper's IPv4 address, not '{address}'.");
                return 2;
            }
        }
        else if (args is not ["channel", "listen"])
        {
            await error.WriteLineAsync($"dbdatakit: channel takes listen [{TcpChannelListener.FromOption} <address>], which the unit dbdatakit-channel.service runs inside a VM the keeper keeps.");
            return 2;
        }
        if (!OperatingSystem.IsLinux())
        {
            await error.WriteLineAsync("dbdatakit: the channel listens inside the keeper's Linux VM only.");
            return 2;
        }
        return await ServeChannelAsync(from, error, stop) ? 0 : 1;
    }

    /// <summary>
    /// Listens on the keeper's channel inside its VM until <paramref name="stop"/>: on vsock, or on TCP from the keeper's address <paramref name="from"/>
    /// alone, and runs each request's command with this program. Returns false, having said why on <paramref name="log"/>, when the channel's key or
    /// its socket cannot be had. The unit <c>dbdatakit-channel.service</c> runs it as <c>channel listen</c>, and the host in its own container runs it
    /// beside <c>serve</c> (<see cref="HostSettings.Channel"/>).
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static async Task<bool> ServeChannelAsync(IPAddress? from, TextWriter log, CancellationToken stop)
    {
        byte[] key;
        try
        {
            key = GuestChannel.ReadKey(GuestLayout.ChannelKeyFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or VmKeeperException)
        {
            await log.WriteLineAsync($"dbdatakit: the channel's key {GuestLayout.ChannelKeyFile} cannot be read: {e.Message}");
            return false;
        }
        IDisposable listener;
        Func<CancellationToken, Task<Stream>> accept;
        string where;
        try
        {
            if (from is not null)
            {
                var tcp = new TcpChannelListener(from, GuestLayout.ChannelPort, log);
                (listener, accept, where) = (tcp, tcp.AcceptAsync, $"TCP port {GuestLayout.ChannelPort}, from {from} alone");
            }
            else
            {
                var vsock = new VsockListener(GuestLayout.ChannelPort);
                (listener, accept, where) = (vsock, vsock.AcceptAsync, $"vsock port {GuestLayout.ChannelPort}");
            }
        }
        catch (VmKeeperException e)
        {
            await log.WriteLineAsync("dbdatakit: " + e.Message);
            return false;
        }
        using (listener)
        using (stop.Register(listener.Dispose))
        {
            await log.WriteLineAsync($"The keeper's channel listens on {where}.");
            await GuestChannel.ListenAsync(accept, key, Environment.ProcessPath ?? GuestLayout.Program, log, stop);
        }
        return true;
    }

    /// <summary>
    /// <c>dbdatakit seed show [--json]</c> and <c>dbdatakit seed rollback [--admin &lt;login&gt;] [--settings &lt;file&gt;]</c>, inside a VM the keeper keeps.
    /// <c>show</c> prints how the last seed the guest applied ended (<see cref="GuestSeed.Report"/>), and fails when it failed. <c>rollback</c>, run
    /// while the seed holds the host service back, rolls the services back with the host's way back when there is one, and leaves the mark at which
    /// the next boot puts the program of before back (<see cref="GuestSeed.Plan(string)"/>).
    /// Design: docs/vm-keeper.md#upgrading-the-hosts-release
    /// </summary>
    private static async Task<int> SeedAsync(string[] args, TextWriter output, TextWriter error, TextReader? input, CancellationToken stop, ILoggerFactory? logging)
    {
        const string usage = "dbdatakit seed show [--json] | seed rollback [--admin <login>] [--settings <file>], which the keeper runs inside its VM";
        if (!OperatingSystem.IsLinux())
        {
            await error.WriteLineAsync("dbdatakit: the seed is applied inside the keeper's Linux VM only.");
            return 2;
        }
        var seed = new GuestSeed();
        if (args is ["seed", "show", .. var shown] && shown is [] or ["--json"])
        {
            if (!File.Exists(GuestLayout.SeedScript))
            {
                await error.WriteLineAsync($"dbdatakit: this machine is not a VM the keeper keeps ({GuestLayout.SeedScript} is not there), so it has no seed.");
                return 1;
            }
            var report = seed.Report();
            if (shown is ["--json"]) await output.WriteLineAsync(report.ToJson());
            else
            {
                await output.WriteAsync(report.Log);
                await output.WriteLineAsync($"{"seed",-10} {report.Outcome}, release {report.Release ?? "(none)"} installed" +
                    (report.Previous is { } kept ? $", the program of release {kept} kept for a rollback" : ""));
            }
            return report.Ok ? 0 : 1;
        }
        if (args is not ["seed", "rollback", ..])
        {
            await error.WriteLineAsync($"dbdatakit: seed takes show or rollback: {usage}.");
            return 2;
        }
        var path = HostSettingsFile.MachineDefaultPath;
        string? admin = null;
        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] == "--settings" && i + 1 < args.Length) path = args[++i];
            else if (args[i] == "--admin" && i + 1 < args.Length) admin = args[++i];
            else
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of seed rollback: {usage}.");
                return 2;
            }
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
        var plan = seed.Plan(Path.Combine(settings.RollbackFolder, HostSettings.WayBackRecordName));
        if (plan.Refusal is { } refused)
        {
            await error.WriteLineAsync($"dbdatakit: {refused}");
            return 1;
        }
        if (plan.RollBackServices)
        {
            HostAdminLogin? login = null;
            if (admin is not null && (login = await ReadAdminAsync(admin, input, error, stop)) is null) return 2;
            using var docker = new DockerApi(settings.Platform);
            if (!await docker.PingAsync(stop))
            {
                await error.WriteLineAsync($"No container platform answers on {settings.Platform}: the services cannot be rolled back.");
                return 1;
            }
            using var ownLogging = logging is null ? OwnLogging(LogLevel.Information) : null;
            var upgrade = new HostUpgrade(settings, path, new DockerServiceContainers(docker), (logging ?? ownLogging!).CreateLogger<HostUpgrade>());
            try
            {
                var back = await upgrade.RollbackAsync(login, stop);
                await output.WriteLineAsync($"Rolled back the upgrade to release {back.Release}: the state database {back.Database} and the host folders are as they were before it, and {path} names the images the services ran then.");
            }
            catch (Exception e) when (e is HostUpgradeException or HostSettingsException or IOException or UnauthorizedAccessException)
            {
                await error.WriteLineAsync($"dbdatakit: {e.Message}");
                return 1;
            }
        }
        if (plan.DropCopy)
        {
            await output.WriteLineAsync($"The seed's copy of the program of release {seed.PreviousRelease} is dropped: a later upgrade replaced the way back of the seed's upgrade, so the program stays as it is.");
            seed.DropCopy();
        }
        if (plan.RestoreProgram)
        {
            seed.MarkRestore();
            await output.WriteLineAsync($"The seed puts the program of release {seed.PreviousRelease} back at the VM's next boot, before the host service starts.");
        }
        return 0;
    }

    [GeneratedRegex(@"^dbdatakit-v([0-9A-Za-z.+-]+)-linux-x64\.zip$")]
    private static partial Regex ReleaseZipName();
}
