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
        "Usage: dbdatakit vm create --folder <dir> --os fedora-coreos --os-version <version> --image <file> --release <zip> --release-file images.json --release-file SHA256SUMS --release-file release.sigstore.json [--trust-release-commit <commit>]...\n" +
        "                           [--host-settings <host.yaml>] [--load-images <archive>]... [--gvisor <gVisor's archive>] [--ignition <file>] [--name <name>] [--cpus <n>] [--memory-mib <n>]\n" +
        "                           [--data-gib <n>] [--publish [<address>:]<port>[:<guest port>]]... [--accel kvm|tcg] [-- join <the console's join command>]\n" +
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
            if (args[i] == "--" && action is "run" or "create")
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
        if (action == "create" && words.Length == 0 && args.Contains("--") || action == "create" && words.Length > 0 && words[0] != "join")
        {
            await error.WriteLineAsync($"dbdatakit: {JoinAfterDashes}\n{VmUsage}");
            return 2;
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
                    var made = VmCreateOf("vm create", single, many, trust) with { JoinPending = words.Length > 0 };
                    // a token asked for is asked before the VM is made, so the person types once and waits
                    var (piped, asked) = words.Length == 0 ? (null, true) : await InputForAsync(words, input: null, error, stop);
                    if (!asked) return 1;
                    var record = await keeper.CreateAsync(made, stop);
                    await output.WriteLineAsync($"Made the VM {record.Name} in {keeper.Folder}: {record.Os} {record.System.Version}, {record.Cpus} CPUs, {record.MemoryMib} MiB, a data disk of {record.DataGib} GiB, the host's release {record.Release}." +
                        (words.Length == 0 ? $" Start it with `dbdatakit vm start --folder {folder}`." : " Starting it to join the console."));
                    if (words.Length == 0) return 0;
                    var joined = await JoinInVmAsync(keeper, words, piped, output, error, stop);
                    if (joined != 0)
                        await error.WriteLineAsync($"dbdatakit: the machine did not join (above), and the VM is shut down with no service started. Start it with `dbdatakit vm start --folder {folder}`, then run `dbdatakit vm run --folder {folder} --wait 300 -- join ...` with a new command from the console.");
                    else
                        await output.WriteLineAsync("The VM runs, and its services join the console.");
                    return joined;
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

    private const string JoinAfterDashes = "after -- comes the join command the console printed, from `join` on: -- join --console <address> --token <token|-> --suite-root sha256:<hex> --machine <name>.";

    // has the host of a new VM join a console, with the command after `--` and what it reads on standard input
    private static async Task<int> JoinInVmAsync(VmKeeper keeper, IReadOnlyList<string> words, Stream? piped, TextWriter output, TextWriter error, CancellationToken stop)
    {
        await output.FlushAsync(stop);
        await error.FlushAsync(stop);
        await using var standardOutput = new WriterStream(output);
        await using var standardError = new WriterStream(error);
        try
        {
            return await keeper.JoinAsync(words, piped, standardOutput, standardError, ShutdownGrace, stop);
        }
        finally
        {
            if (piped is not null) await piped.DisposeAsync();
        }
    }

    // the options that make a VM, which `vm create` and, on Windows, `service install` take
    private static readonly string[] VmCreateSingles = ["--os", "--os-version", "--image", "--release", "--host-settings", "--gvisor", "--ignition", "--name", "--cpus", "--memory-mib", "--data-gib"];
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
            GvisorArchive = single.GetValueOrDefault("--gvisor"),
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
    /// Listens on the keeper's channel inside its VM until <paramref name="stop"/>: on vsock, or on TCP from the keeper's address <paramref name="from"/>
    /// alone, and runs each request's command with this program. The host in its own container runs it beside <c>serve</c>
    /// (<see cref="HostSettings.Channel"/>). While another host holds the channel's port, as the host it takes over from in a handover does until its
    /// container is removed, it tries again every second. Returns false, having said why on <paramref name="log"/>, when the channel's key cannot be
    /// read or the channel cannot listen for another reason.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static async Task<bool> ServeChannelAsync(IPAddress? from, TextWriter log, CancellationToken stop, bool waitForPort = false)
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
        var told = false;
        while (true)
        {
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
                break;
            }
            catch (VmKeeperException e) when (waitForPort && e.InnerException is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse } or null
                && !stop.IsCancellationRequested && e.Message.Contains("cannot listen", StringComparison.Ordinal))
            {
                // the host this one takes over from listens until its container is removed
                if (!told) await log.WriteLineAsync($"The keeper's channel waits for its port, which another host holds: {e.Message}");
                told = true;
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), stop);
                }
                catch (OperationCanceledException)
                {
                    return true;
                }
            }
            catch (VmKeeperException e)
            {
                await log.WriteLineAsync("dbdatakit: " + e.Message);
                return false;
            }
        }
        using (listener)
        using (stop.Register(listener.Dispose))
        {
            await log.WriteLineAsync($"The keeper's channel listens on {where}.");
            await GuestChannel.ListenAsync(accept, key, Environment.ProcessPath ?? HostContainerSpec.ProgramPath, log, stop);
        }
        return true;
    }

    /// <summary>
    /// <c>dbdatakit seed show [--json]</c>, inside a VM the keeper keeps: prints how the last seed the guest applied ended (<see cref="GuestSeed.Report"/>),
    /// and fails when it failed. A newer seed's release is applied by the host at its start (<see cref="ApplySeedAsync"/>), and its rollback is the
    /// host's own <c>dbdatakit upgrade rollback</c>.
    /// Design: docs/vm-keeper.md#upgrading-the-hosts-release
    /// </summary>
    private static async Task<int> SeedAsync(string[] args, TextWriter output, TextWriter error)
    {
        if (!OperatingSystem.IsLinux())
        {
            await error.WriteLineAsync("dbdatakit: the seed is applied inside the keeper's Linux VM only.");
            return 2;
        }
        if (args is not ["seed", "show", .. var shown] || shown is not ([] or ["--json"]))
        {
            await error.WriteLineAsync("dbdatakit: seed takes show [--json], which the keeper runs inside its VM.");
            return 2;
        }
        var seed = new GuestSeed();
        if (!seed.InVm)
        {
            await error.WriteLineAsync($"dbdatakit: this machine is not a VM the keeper keeps ({GuestLayout.SeedFolder} is not there), so it has no seed.");
            return 1;
        }
        var report = seed.Report();
        if (shown is ["--json"]) await output.WriteLineAsync(report.ToJson());
        else
        {
            await output.WriteAsync(report.Log);
            await output.WriteLineAsync($"{"seed",-10} {report.Outcome}, release {report.Release ?? "(none)"}" +
                (report.Previous is { } kept ? $", release {kept} kept for a rollback" : ""));
        }
        return report.Outcome == "failed" ? 1 : 0;
    }

    /// <summary>
    /// Applies the release a newer seed left in the keeper's VM (<see cref="GuestSeed.Pending"/>), once the host in its container is ready: an upgrade to
    /// the release's <c>images.json</c> in the host's folders, which moves the host to the release's host image by a handover, with the way back the
    /// upgrade keeps. Each step goes to the seed's log, and how it ended to the seed's outcome, which the keeper reads through the channel. A failed
    /// upgrade leaves the host and the services as they were. <paramref name="answered"/> lets this host's container go once the outcome is written.
    /// Design: docs/vm-keeper.md#upgrading-the-hosts-release
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static async Task WatchSeedAsync(Task ready, HostUpgrades upgrades, string settingsPath, Action answered, ILogger log, CancellationToken stop)
    {
        var seed = new GuestSeed();
        if (!seed.InVm) return;
        try
        {
            await ready.WaitAsync(stop);
            // the seed unit and the platform's restart of this container run at the same boot, in either order: the host looks for the mark until it stops
            while (seed.Pending is null) await Task.Delay(TimeSpan.FromSeconds(5), stop);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return;
        }
        await ApplySeedAsync(seed, seed.Pending!, upgrades, settingsPath, answered, log, stop);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    [DbDataKit.Failures.FailureEdge("the seed applied to the guest")]
    private static async Task ApplySeedAsync(GuestSeed seed, string version, HostUpgrades upgrades, string settingsPath, Action answered, ILogger log, CancellationToken stop)
    {
        seed.Take(version);
        seed.Say($"the host applies release {version} from the seed");
        log.LogInformation("The host applies release {Version}, which the keeper's seed left.", version);
        System.Text.Json.Nodes.JsonObject answer;
        try
        {
            // the seed adds the commits the keeper was told to trust to the settings while this host runs; the release is checked against them
            upgrades.Settings = upgrades.Settings with { TrustedReleaseCommits = HostSettingsFile.Load(settingsPath).TrustedReleaseCommits };
            answer = await upgrades.AskAsync(new System.Text.Json.Nodes.JsonObject
            {
                ["upgrade"] = new System.Text.Json.Nodes.JsonObject { ["images"] = GuestSeed.ImagesOf(version) },
            }, seed.Say, stop);
        }
        catch (Exception e) when (e is HostUpgradeException or HostSettingsException or IOException or UnauthorizedAccessException or InvalidOperationException
            or ContainerPlatformUnavailableException)
        {
            answer = new System.Text.Json.Nodes.JsonObject { ["ok"] = false, ["message"] = e.Message };
            DbDataKit.Failures.FailureLog.Fail(log, e, $"applying release {version} from the seed");
        }
        var message = answer["message"]?.GetValue<string>() ?? "";
        seed.Say(message);
        if (answer["ok"]?.GetValue<bool>() == true) seed.Upgraded(version);
        else
        {
            seed.Failed(version);
            log.LogError("The upgrade to release {Version} from the seed failed: {Problem}", version, message);
        }
        if (answer["handedOver"]?.GetValue<bool>() == true) answered();
    }

    [GeneratedRegex(@"^dbdatakit-v([0-9A-Za-z.+-]+)-linux-x64\.zip$")]
    private static partial Regex ReleaseZipName();
}
