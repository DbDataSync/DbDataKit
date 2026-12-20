using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using DbDataKit.VmKeeper;

namespace DbDataHost;

public static partial class HostProgram
{
    private const string VmUsage =
        "Usage: dbdatakit vm create --folder <dir> --os fedora-coreos --os-version <version> --image <file> --release <zip> [--release-file <file>]...\n" +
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
    private static async Task<int> VmAsync(string[] args, TextWriter output, TextWriter error, CancellationToken stop)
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
                    var record = await keeper.CreateAsync(VmCreateOf("vm create", single, many), stop);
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
    private static readonly string[] VmCreateRepeated = ["--release-file", "--load-images", "--publish"];

    private static int Number(IReadOnlyDictionary<string, string> single, string option, int fallback) => single.TryGetValue(option, out var text)
        ? int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : throw new VmKeeperException($"{option} is a whole number above 0, not '{text}'.")
        : fallback;

    /// <summary>The VM <paramref name="command"/> makes from its options; a missing one is refused naming it.</summary>
    private static VmCreate VmCreateOf(string command, IReadOnlyDictionary<string, string> single, IReadOnlyDictionary<string, List<string>> many)
    {
        List<string> Many(string option) => many.TryGetValue(option, out var list) ? list : [];
        foreach (var needed in new[] { "--os", "--os-version", "--image", "--release" })
            if (!single.ContainsKey(needed)) throw new VmKeeperException($"{command} needs {needed}.");
        var zip = single["--release"];
        var version = ReleaseZipName().Match(Path.GetFileName(zip)) is { Success: true } match
            ? match.Groups[1].Value
            : throw new VmKeeperException($"{zip} is not named as the host's release zip is (dbdatakit-v<version>-linux-x64.zip).");
        return new VmCreate(single.GetValueOrDefault("--name", "dbdatakit"), single["--os"], single["--os-version"], single["--image"],
            new DbDataKit.VmKeeper.HostRelease(version, zip, Many("--release-file")), single.GetValueOrDefault("--host-settings"), Many("--load-images"),
            single.GetValueOrDefault("--ignition"))
        {
            Cpus = Number(single, "--cpus", 2),
            MemoryMib = Number(single, "--memory-mib", 4096),
            DataGib = Number(single, "--data-gib", 40),
            Ports = Many("--publish").Select(PortForward.Parse).ToList(),
        };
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
        byte[] key;
        try
        {
            key = GuestChannel.ReadKey(GuestLayout.ChannelKeyFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or VmKeeperException)
        {
            await error.WriteLineAsync($"dbdatakit: the channel's key {GuestLayout.ChannelKeyFile} cannot be read: {e.Message}");
            return 1;
        }
        IDisposable listener;
        Func<CancellationToken, Task<Stream>> accept;
        string where;
        try
        {
            if (from is not null)
            {
                var tcp = new TcpChannelListener(from, GuestLayout.ChannelPort, error);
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
            await error.WriteLineAsync("dbdatakit: " + e.Message);
            return 1;
        }
        using (listener)
        using (stop.Register(listener.Dispose))
        {
            await error.WriteLineAsync($"The keeper's channel listens on {where}.");
            await GuestChannel.ListenAsync(accept, key, Environment.ProcessPath ?? GuestLayout.Program, error, stop);
        }
        return 0;
    }

    [GeneratedRegex(@"^dbdatakit-v([0-9A-Za-z.+-]+)-linux-x64\.zip$")]
    private static partial Regex ReleaseZipName();
}
