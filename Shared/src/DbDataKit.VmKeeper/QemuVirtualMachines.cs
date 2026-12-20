using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.VmKeeper;

/// <summary>
/// KVM with QEMU on Linux. Each VM is a <c>qemu-system-x86_64</c> that daemonizes once the machine is set up, so it runs on when the keeper's command
/// ends; its folder holds its process id (<c>qemu.pid</c>), its QMP socket (<c>qmp.sock</c>), through which the keeper asks for a shutdown, and its
/// serial console (<c>console.log</c>). The disks are qcow2 files: the system disk an overlay on the vendor's image, the data disk the keeper's own, and
/// the seed disk raw and read only. The guest's network is QEMU's user network, with the VM's ports forwarded from this machine's loopback address.
/// The channel is a <c>vhost-vsock</c> device with the VM's context id.
/// Design: docs/vm-keeper.md#kvm-and-qemu-on-linux
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class QemuVirtualMachines : IVirtualMachines
{
    private readonly string accelerator;
    private readonly string qemu;
    private readonly string qemuImg;

    /// <summary>
    /// QEMU with <paramref name="accelerator"/>: <c>kvm</c>, which needs <c>/dev/kvm</c> and <c>/dev/vhost-vsock</c>, or <c>tcg</c>, QEMU's emulation, many
    /// times slower, for a machine without KVM while developing the keeper.
    /// </summary>
    public QemuVirtualMachines(string accelerator = "kvm", string qemu = "qemu-system-x86_64", string qemuImg = "qemu-img")
    {
        if (accelerator is not ("kvm" or "tcg")) throw new VmKeeperException($"'{accelerator}' is not an accelerator of the keeper's QEMU: kvm or tcg.");
        this.accelerator = accelerator;
        this.qemu = qemu;
        this.qemuImg = qemuImg;
    }

    public string Platform => "qemu-" + accelerator;

    public string ImagePlatform => OsImagePlatforms.Qemu;

    public string DiskExtension => "qcow2";

    // QEMU attaches the archive as a raw disk
    public string SeedDiskOf(string archive) => archive;

    public void MakeSeedDisk(string archive) { }

    public GuestPlatform Guest(VirtualMachine machine) => GuestPlatform.Virtio;

    public string? Address(VirtualMachine machine) => null;

    public string Console(VirtualMachine machine) => Path.Combine(machine.Folder, ConsoleFile);

    // the serial console's file in the VM's folder, appended to at each boot
    private const string ConsoleFile = "console.log";

    public Task CreateDiskAsync(string path, int sizeGib, CancellationToken ct) =>
        RunAsync(qemuImg, ["create", "-q", "-f", "qcow2", path, sizeGib.ToString(CultureInfo.InvariantCulture) + "G"], ct);

    public Task CreateOverlayAsync(string baseImage, string path, CancellationToken ct) =>
        RunAsync(qemuImg, ["create", "-q", "-f", "qcow2", "-F", "qcow2", "-b", Path.GetFullPath(baseImage), path], ct);

    public async Task StartAsync(VirtualMachine machine, CancellationToken ct)
    {
        if (await IsRunningAsync(machine, ct)) throw new VmKeeperException($"The VM {machine.Name} runs already.");
        if (accelerator == "kvm")
        {
            foreach (var device in new[] { "/dev/kvm", "/dev/vhost-vsock" })
                if (!CanOpen(device))
                    throw new VmKeeperException($"{device} cannot be opened by this account: the keeper's VMs need KVM ({device} readable and writable; load the module vhost_vsock for /dev/vhost-vsock).");
        }
        File.Delete(Path.Combine(machine.Folder, "qmp.sock"));
        await RunAsync(qemu, Arguments(machine), ct);
    }

    /// <summary>The QEMU command line of <paramref name="machine"/>.</summary>
    public IReadOnlyList<string> Arguments(VirtualMachine machine)
    {
        var args = new List<string>
        {
            "-name", machine.Name,
            "-machine", "q35,accel=" + accelerator,
            "-cpu", accelerator == "kvm" ? "host" : "max",
            "-smp", machine.Cpus.ToString(CultureInfo.InvariantCulture),
            "-m", machine.MemoryMib.ToString(CultureInfo.InvariantCulture),
            "-nodefaults", "-no-user-config", "-display", "none",
            "-daemonize", "-pidfile", Path.Combine(machine.Folder, "qemu.pid"),
            "-qmp", $"unix:{Value(Path.Combine(machine.Folder, "qmp.sock"))},server=on,wait=off",
            // Appended, so the boots before an upgrade or a rollback stay readable after it.
            "-chardev", $"file,id=serial0,path={Value(Console(machine))},append=on",
            "-serial", "chardev:serial0",
            "-drive", $"if=none,id=system,file={Value(machine.SystemDisk)},format=qcow2,discard=unmap",
            "-device", "virtio-blk-pci,drive=system,serial=dbdatakit-system,bootindex=1",
            "-drive", $"if=none,id=data,file={Value(machine.DataDisk)},format=qcow2,discard=unmap",
            "-device", $"virtio-blk-pci,drive=data,serial={GuestLayout.DataSerial}",
        };
        if (machine.SeedDisk is not null)
        {
            args.AddRange(["-drive", $"if=none,id=seed,file={Value(machine.SeedDisk)},format=raw,readonly=on"]);
            args.AddRange(["-device", $"virtio-blk-pci,drive=seed,serial={GuestLayout.SeedSerial}"]);
        }
        args.AddRange(["-fw_cfg", $"name={machine.IgnitionFirmwareItem},file={Value(machine.IgnitionFile)}"]);
        var forwards = string.Concat(machine.Ports.Select(p => $",hostfwd=tcp:{p.Address}:{p.HostPort}-:{p.GuestPort}"));
        args.AddRange(["-netdev", "user,id=net0" + forwards, "-device", "virtio-net-pci,netdev=net0"]);
        args.AddRange(["-device", $"vhost-vsock-pci,guest-cid={machine.ContextId.ToString(CultureInfo.InvariantCulture)}"]);
        args.AddRange(["-object", "rng-random,id=rng0,filename=/dev/urandom", "-device", "virtio-rng-pci,rng=rng0"]);
        return args;
    }

    /// <summary>A value inside a QEMU option list, where a comma separates options and a doubled comma is a comma.</summary>
    private static string Value(string text) => text.Replace(",", ",,", StringComparison.Ordinal);

    public async Task RequestShutdownAsync(VirtualMachine machine, CancellationToken ct)
    {
        try
        {
            await QmpAsync(machine, "system_powerdown", ct);
        }
        catch (Exception e) when (e is IOException or SocketException or VmKeeperException)
        {
            // a machine whose monitor does not answer is left to the keeper's wait, which shows whether it went
        }
    }

    // QEMU ends when its guest powers off; a guest that powered off with QEMU still there, or that panicked, is down
    public async Task<bool> GuestDownAsync(VirtualMachine machine, CancellationToken ct)
    {
        if (!await IsRunningAsync(machine, ct)) return true;
        try
        {
            var status = (await QmpAsync(machine, "query-status", ct))?["status"]?.GetValue<string>();
            return status is "shutdown" or "guest-panicked";
        }
        catch (Exception e) when (e is IOException or SocketException or VmKeeperException or InvalidOperationException or JsonException)
        {
            // a monitor that does not answer says nothing of the guest
            return false;
        }
    }

    public async Task TurnOffAsync(VirtualMachine machine, CancellationToken ct)
    {
        if (Pid(machine) is { } pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                process.Kill();
                await process.WaitForExitAsync(ct);
            }
            catch (ArgumentException)
            {
                // it ended between the last look and the kill
            }
        }
    }

    public Task<bool> IsRunningAsync(VirtualMachine machine, CancellationToken ct) => Task.FromResult(Pid(machine) is not null);

    public IGuestConnector Channel(VirtualMachine machine, uint port) => new VsockConnector(machine.ContextId, port);

    // the process of the pid file, when it still runs QEMU for this VM's folder (a pid the system gave to another process since is not it)
    private static int? Pid(VirtualMachine machine)
    {
        var file = Path.Combine(machine.Folder, "qemu.pid");
        if (!File.Exists(file) || !int.TryParse(File.ReadAllText(file).Trim(), out var pid)) return null;
        var cmdline = $"/proc/{pid}/cmdline";
        if (!File.Exists(cmdline)) return null;
        string text;
        try
        {
            text = File.ReadAllText(cmdline);
        }
        catch (IOException)
        {
            return null;
        }
        return text.Contains(Path.Combine(machine.Folder, "qemu.pid"), StringComparison.Ordinal) ? pid : null;
    }

    // one QMP command on the VM's monitor: the greeting, the capabilities handshake, then the command
    // runs one QMP command and returns its answer's "return"
    private static async Task<JsonNode?> QmpAsync(VirtualMachine machine, string command, CancellationToken ct)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(Path.Combine(machine.Folder, "qmp.sock")), ct);
        await using var stream = new NetworkStream(socket);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
        await reader.ReadLineAsync(ct);
        JsonNode? result = null;
        foreach (var execute in new[] { "qmp_capabilities", command })
        {
            await writer.WriteLineAsync(new JsonObject { ["execute"] = execute }.ToJsonString());
            while (true)
            {
                var line = await reader.ReadLineAsync(ct) ?? throw new VmKeeperException($"The QMP socket of {machine.Name} closed before it answered {execute}.");
                var answer = JsonNode.Parse(line);
                if (answer?["error"] is { } error) throw new VmKeeperException($"QEMU refused {execute} for {machine.Name}: {error.ToJsonString()}");
                if (answer?["return"] is { } returned)
                {
                    result = returned;
                    break;
                }
            }
        }
        return result;
    }

    private static bool CanOpen(string device)
    {
        try
        {
            using var stream = new FileStream(device, FileMode.Open, FileAccess.ReadWrite);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task RunAsync(string program, IReadOnlyList<string> args, CancellationToken ct)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        Process process;
        try
        {
            process = Process.Start(start) ?? throw new VmKeeperException($"{program} did not start.");
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new VmKeeperException($"{program} could not be started ({e.Message}): install QEMU (qemu-system-x86 and qemu-utils).", e);
        }
        using (process)
        {
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var error = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0)
                throw new VmKeeperException($"{program} {string.Join(' ', args)} failed (exit {process.ExitCode}): {(await error).Trim()} {(await output).Trim()}".Trim());
        }
    }
}
