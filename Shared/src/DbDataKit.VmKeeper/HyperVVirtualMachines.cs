using System.Globalization;
using System.Management;
using System.Runtime.Versioning;

namespace DbDataKit.VmKeeper;

/// <summary>
/// Hyper-V on Windows, through its WMI API (<c>root\virtualization\v2</c>). Each start defines the VM afresh from the keeper's folder, a generation 2
/// VM named <c>dbdatakit-&lt;name&gt;-&lt;id&gt;</c>: the system disk (a differencing VHDX on the vendor's image) at SCSI location 0, the data disk
/// (a dynamic VHDX) at 1 and the seed disk (a fixed VHD) at 2, one network adapter on the keeper's internal switch with a fixed MAC address, the serial
/// console on a named pipe, and the Ignition configuration in the VM's key-value pairs, where Ignition's Hyper-V platform reads it. A VM that runs when
/// Windows shuts down is started again when it boots. The guest reaches the outside through Windows NAT, and the published ports are NAT mappings to
/// its address. The channel is a Hyper-V socket to the VM's id and the service id of the channel's port.
/// Design: docs/vm-keeper.md#hyper-v-on-windows
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class HyperVVirtualMachines : IVirtualMachines
{
    private readonly IReadOnlyList<string>? dns;
    // a connection that failed (Hyper-V's service not up yet) is tried again at the next use, never kept as the answer
    private readonly Lazy<ManagementScope> virtualization = new(() => Connect(@"\\.\root\virtualization\v2"), LazyThreadSafetyMode.PublicationOnly);
    private readonly Lazy<ManagementScope> networking = new(() => Connect(@"\\.\root\StandardCimv2"), LazyThreadSafetyMode.PublicationOnly);

    /// <param name="dns">The DNS servers the guests use; the machine's own unless given.</param>
    public HyperVVirtualMachines(IReadOnlyList<string>? dns = null) => this.dns = dns;

    public string Platform => "hyperv";

    public string ImagePlatform => OsImagePlatforms.HyperV;

    public string DiskExtension => "vhdx";

    public string SeedDiskOf(string archive) => Path.ChangeExtension(archive, ".vhd");

    public void MakeSeedDisk(string archive) => FixedVhd.Make(archive, SeedDiskOf(archive));

    public GuestPlatform Guest(VirtualMachine machine) => HyperVLayout.GuestOf(machine, dns ?? MachineDns());

    public string? Address(VirtualMachine machine) => HyperVLayout.AddressOf(machine);

    public string Console(VirtualMachine machine) => HyperVLayout.ConsolePipe(machine);

    public Task CreateDiskAsync(string path, int sizeGib, CancellationToken ct) => Task.Run(() =>
    {
        var settings = NewInstance(virtualization.Value, "Msvm_VirtualHardDiskSettingData");
        settings["Type"] = (ushort)3;    // dynamic
        settings["Format"] = (ushort)3;  // VHDX
        settings["Path"] = path;
        settings["MaxInternalSize"] = (ulong)sizeGib << 30;
        Invoke(Service("Msvm_ImageManagementService"), "CreateVirtualHardDisk", p => p["VirtualDiskSettingData"] = Text(settings), $"making the disk {path}");
    }, ct);

    public Task CreateOverlayAsync(string baseImage, string path, CancellationToken ct) => Task.Run(() =>
    {
        var settings = NewInstance(virtualization.Value, "Msvm_VirtualHardDiskSettingData");
        settings["Type"] = (ushort)4;    // differencing
        settings["Format"] = (ushort)3;  // VHDX
        settings["Path"] = path;
        settings["ParentPath"] = Path.GetFullPath(baseImage);
        Invoke(Service("Msvm_ImageManagementService"), "CreateVirtualHardDisk", p => p["VirtualDiskSettingData"] = Text(settings), $"making the system disk {path} on {baseImage}");
    }, ct);

    public Task StartAsync(VirtualMachine machine, CancellationToken ct) => Task.Run(() =>
    {
        var name = HyperVLayout.ElementName(machine);
        var address = HyperVLayout.AddressOf(machine);
        HostSystem();
        CheckAddressFree(name, address);
        EnsureNetwork();
        var vm = Find(name);
        if (vm is not null && State(vm) != Off) throw new VmKeeperException($"The VM {machine.Name} runs already (Hyper-V's VM {name}).");
        try
        {
            vm ??= Define(machine, name, address);
            Configure(vm, machine, name);
            SetIgnition(vm, File.ReadAllText(machine.IgnitionFile));
            Publish(machine, address);
            RequestState(vm, Running, $"starting {name}");
        }
        catch (VmKeeperException) when (StartedByHyperV(name))
        {
            // Windows starts a VM that ran when it shut down a few seconds into its own start, and the keeper's service starts with Windows too:
            // Hyper-V refuses the keeper's settings (32775) once the VM is starting, and the VM is the one that was asked for
        }
    }, ct);

    // whether Hyper-V's own automatic start has the VM starting or running, given a few seconds to begin
    private bool StartedByHyperV(string name)
    {
        for (var i = 0; i < 20; i++)
        {
            if (Find(name) is { } vm && State(vm) != Off) return true;
            Thread.Sleep(500);
        }
        return false;
    }

    public Task RequestShutdownAsync(VirtualMachine machine, CancellationToken ct) => Task.Run(() =>
    {
        var name = HyperVLayout.ElementName(machine);
        if (Find(name) is not { } vm || State(vm) == Off) return;
        if (vm.GetRelated("Msvm_ShutdownComponent").Cast<ManagementObject>().FirstOrDefault() is not { } shutdown) return;
        try
        {
            // the shutdown's job ends only when the guest is off, so the keeper does not wait on it: the keeper's grace bounds the wait
            Invoke(shutdown, "InitiateShutdown", p =>
            {
                p["Force"] = false;
                p["Reason"] = "The VM keeper stops the VM.";
            }, $"asking {name} to shut down", waitForJob: false);
        }
        catch (VmKeeperException)
        {
            // a guest whose shutdown service does not answer yet is left to the keeper's wait, which shows whether it went
        }
    }, ct);

    // the guest's heartbeat stops when its integration services end, late in its shutdown; Hyper-V's states between running and off do not say
    // whether the guest is still writing
    public Task<bool> GuestDownAsync(VirtualMachine machine, CancellationToken ct) => Task.Run(() =>
    {
        if (Find(HyperVLayout.ElementName(machine)) is not { } vm || State(vm) == Off) return true;
        var heartbeat = vm.GetRelated("Msvm_HeartbeatComponent").Cast<ManagementObject>().FirstOrDefault();
        if (heartbeat?["OperationalStatus"] is not ushort[] { Length: > 0 } status) return false;
        return status[0] is HeartbeatNoContact or HeartbeatLostCommunication;
    }, ct);

    public Task TurnOffAsync(VirtualMachine machine, CancellationToken ct) => Task.Run(() =>
    {
        var name = HyperVLayout.ElementName(machine);
        if (Find(name) is { } vm && State(vm) != Off) RequestState(vm, Off, $"turning {name} off");
    }, ct);

    public Task<bool> IsRunningAsync(VirtualMachine machine, CancellationToken ct) =>
        Task.Run(() => Find(HyperVLayout.ElementName(machine)) is { } vm && State(vm) != Off, ct);

    public IGuestConnector Channel(VirtualMachine machine, uint port) => new TcpGuestConnector(HyperVLayout.AddressOf(machine), port);

    // the SCSI locations of the disks: the system disk at 0, the data disk at 1, the seed disk at 2
    private const int SeedLocation = 2;
    private const string ScsiController = "Microsoft:Hyper-V:Synthetic SCSI Controller";
    private const string DiskDrive = "Microsoft:Hyper-V:Synthetic Disk Drive";
    private const string VirtualHardDisk = "Microsoft:Hyper-V:Virtual Hard Disk";
    private const ushort Running = 2;
    private const ushort Off = 3;
    // the heartbeat's OperationalStatus once the guest's integration services stopped answering
    private const ushort HeartbeatNoContact = 12;
    private const ushort HeartbeatLostCommunication = 13;

    // The VM is defined once and kept: its virtual TPM's state, which holds what the guest sealed to it, lives with the definition.
    private ManagementObject Define(VirtualMachine machine, string name, string address)
    {
        var scope = virtualization.Value;
        var management = Service("Msvm_VirtualSystemManagementService");
        var system = NewInstance(scope, "Msvm_VirtualSystemSettingData");
        system["ElementName"] = name;
        system["VirtualSystemSubType"] = "Microsoft:Hyper-V:SubType:2";
        system["ConfigurationDataRoot"] = machine.Folder;
        system["SnapshotDataRoot"] = machine.Folder;
        system["SwapFileDataRoot"] = machine.Folder;
        system["Notes"] = new[] { HyperVLayout.AddressNote + address };
        // Secure Boot checks Fedora CoreOS's boot loader (shim), which Microsoft's UEFI certificate authority signs; Hyper-V's default template
        // trusts only Windows' own authority, so the VM takes the template of the third-party one. Design: docs/vm-keeper.md#secure-boot
        system["SecureBootEnabled"] = true;
        system["SecureBootTemplateId"] = HyperVLayout.SecureBootTemplate;
        system["AutomaticStartupAction"] = (ushort)3;    // started again at the machine's boot when it ran at its shutdown
        system["AutomaticShutdownAction"] = (ushort)4;   // shut down with the machine
        var defined = Invoke(management, "DefineSystem", p => p["SystemSettings"] = Text(system), $"defining the VM {name}");
        var vm = Get(scope, (string)defined["ResultingSystem"]);
        try
        {
            var settings = SettingsOf(vm);
            Add(management, settings, Default(ScsiController), $"adding the SCSI controller of {name}");
            var adapter = Default("Microsoft:Hyper-V:Synthetic Ethernet Port");
            adapter["ElementName"] = "dbdatakit";
            adapter["StaticMacAddress"] = true;
            adapter["Address"] = HyperVLayout.Mac(machine);
            adapter["VirtualSystemIdentifiers"] = new[] { Guid.NewGuid().ToString("B") };
            var adapterPath = Add(management, settings, adapter, $"adding the network adapter of {name}");
            var connection = Default("Microsoft:Hyper-V:Ethernet Connection");
            connection["Parent"] = adapterPath;
            connection["HostResource"] = new[] { Switch()!.Path.Path };
            Add(management, settings, connection, $"connecting {name} to the switch {HyperVLayout.SwitchName}");
            return vm;
        }
        catch (Exception defining)
        {
            // a VM half defined would be found and started at the next start: it is removed, and the error that stopped it is the one reported
            try
            {
                Invoke(management, "DestroySystem", p => p["AffectedSystem"] = vm.Path.Path, $"removing the half-defined VM {name}");
            }
            catch (VmKeeperException removing)
            {
                throw new AggregateException($"Defining the VM {name} failed, and so did removing what was defined of it.", defining, removing);
            }
            throw;
        }
    }

    // A virtual TPM, whose state Hyper-V encrypts with a key protector of this machine's local guardian (its certificates are in the machine's
    // certificate store, under DPAPI for the machine): the Linux host seals its master key to it with `master_key: tpm`, so a copy of the VM's
    // disks opens on no other machine.
    private void EnableTpm(ManagementObject settings, string name)
    {
        var service = Service("Msvm_SecurityService");
        var security = SecurityOf(settings);
        if ((bool)security["TpmEnabled"]) return;
        var protector = LocalKeyProtector();
        Invoke(service, "SetKeyProtector", p =>
        {
            p["SecuritySettingData"] = Text(security);
            p["KeyProtector"] = protector;
        }, $"giving {name} the key protector of this machine's local guardian");
        security = SecurityOf(settings);
        security["TpmEnabled"] = true;
        Invoke(service, "ModifySecuritySettings", p => p["SecuritySettingData"] = Text(security), $"turning on the virtual TPM of {name}");
    }

    // the security settings are tied to the VM's settings by an association of their own
    private static ManagementObject SecurityOf(ManagementObject settings) =>
        settings.GetRelated("Msvm_SecuritySettingData").Cast<ManagementObject>().Single();

    // Each start sets what may differ from the definition: the size, the console's pipe, the disks at their SCSI locations (the system disk
    // changes at each upgrade and rollback, the seed disk's file at each upgrade of the host's release), and the virtual TPM when it is off.
    private void Configure(ManagementObject vm, VirtualMachine machine, string name)
    {
        var scope = virtualization.Value;
        var management = Service("Msvm_VirtualSystemManagementService");
        var settings = SettingsOf(vm);
        var memory = Related(settings, "Msvm_MemorySettingData").Single();
        memory["DynamicMemoryEnabled"] = false;
        memory["VirtualQuantity"] = (ulong)machine.MemoryMib;
        memory["Reservation"] = (ulong)machine.MemoryMib;
        memory["Limit"] = (ulong)machine.MemoryMib;
        var processor = Related(settings, "Msvm_ProcessorSettingData").Single();
        processor["VirtualQuantity"] = (ulong)machine.Cpus;
        var serial = Related(settings, "Msvm_SerialPortSettingData").First(s => (string)s["ElementName"] == "COM 1");
        serial["Connection"] = new[] { HyperVLayout.ConsolePipe(machine) };
        Invoke(management, "ModifyResourceSettings", p => p["ResourceSettings"] = new[] { Text(memory), Text(processor), Text(serial) }, $"setting the memory, processors and console of {name}");
        EnableTpm(settings, name);

        var wanted = new Dictionary<int, string> { [0] = machine.SystemDisk, [1] = machine.DataDisk };
        if (machine.SeedDisk is not null) wanted[SeedLocation] = machine.SeedDisk;
        var resources = Related(settings, "Msvm_ResourceAllocationSettingData").ToList();
        var controller = resources.Single(r => (string)r["ResourceSubType"] == ScsiController);
        var drives = resources.Where(r => (string)r["ResourceSubType"] == DiskDrive)
            .ToDictionary(d => (string)d["InstanceID"], d => (Location: int.Parse((string)d["AddressOnParent"], CultureInfo.InvariantCulture), Path: d.Path.Path));
        var attached = new Dictionary<int, ManagementObject>();
        foreach (var disk in Related(settings, "Msvm_StorageAllocationSettingData").Where(d => (string)d["ResourceSubType"] == VirtualHardDisk))
        {
            var drive = drives[(string)Get(scope, (string)disk["Parent"])["InstanceID"]];
            // the seed disk is attached afresh at each start: the keeper writes a new file at the same path for an upgrade or a rollback, and
            // Hyper-V gives the VM's own account access to a disk's file only when it attaches it
            if (!wanted.TryGetValue(drive.Location, out var path) || drive.Location == SeedLocation)
            {
                Invoke(management, "RemoveResourceSettings", p => p["ResourceSettings"] = new[] { disk.Path.Path }, $"taking the disk at SCSI location {drive.Location} out of {name}");
                continue;
            }
            attached[drive.Location] = disk;
            if (!string.Equals(((string[])disk["HostResource"]).Single(), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            {
                disk["HostResource"] = new[] { Path.GetFullPath(path) };
                Invoke(management, "ModifyResourceSettings", p => p["ResourceSettings"] = new[] { Text(disk) }, $"attaching {path} to {name}");
            }
        }
        foreach (var (location, path) in wanted.Where(w => !attached.ContainsKey(w.Key)).OrderBy(w => w.Key))
        {
            var drivePath = drives.Values.Where(d => d.Location == location).Select(d => d.Path).FirstOrDefault();
            if (drivePath is null)
            {
                var drive = Default(DiskDrive);
                drive["Parent"] = controller.Path.Path;
                drive["AddressOnParent"] = location.ToString(CultureInfo.InvariantCulture);
                drivePath = Add(management, settings, drive, $"adding the drive at SCSI location {location} of {name}");
            }
            var disk = Default(VirtualHardDisk);
            disk["Parent"] = drivePath;
            disk["HostResource"] = new[] { Path.GetFullPath(path) };
            Add(management, settings, disk, $"attaching {path} to {name}");
        }
        BootFromSystemDisk(vm, name);
    }

    // The firmware boots the system disk first: a device Hyper-V adds goes to the end of the boot order, after the network adapter, whose network
    // boot would only time out on the keeper's switch.
    private void BootFromSystemDisk(ManagementObject vm, string name)
    {
        var system = SettingsOf(vm);
        var order = (string[]?)system["BootSourceOrder"] ?? [];
        var sources = order.Select(path => (Path: path, Source: Get(virtualization.Value, path))).ToList();
        var first = sources.Where(s => Convert.ToUInt16(s.Source["BootSourceType"], CultureInfo.InvariantCulture) == 1
                && ((string?)s.Source["FirmwareDevicePath"] ?? "").EndsWith("Scsi(0,0)", StringComparison.OrdinalIgnoreCase))
            .Select(s => s.Path).ToList();
        if (first.Count != 1)
            throw new VmKeeperException($"The firmware of {name} lists {first.Count} boot entries for the system disk at SCSI location 0, not one: " +
                string.Join("; ", sources.Select(s => $"{s.Source["BootSourceDescription"]} ({s.Source["FirmwareDevicePath"]})")));
        if (order.Length > 0 && order[0] == first[0]) return;
        system["BootSourceOrder"] = first.Concat(order.Where(p => p != first[0])).ToArray();
        Invoke(Service("Msvm_VirtualSystemManagementService"), "ModifySystemSettings", p => p["SystemSettings"] = Text(system), $"booting {name} from its system disk first");
    }

    // The guest's local guardian key protector, made by Windows' own Host Guardian client: the guardian UntrustedGuardian is the one Hyper-V
    // Manager makes for a virtual TPM on a machine outside a guarded fabric, and is made here when the machine has none yet.
    private static byte[] LocalKeyProtector()
    {
        const string script =
            "$ErrorActionPreference = 'Stop'; " +
            "$g = Get-HgsGuardian -Name UntrustedGuardian -ErrorAction SilentlyContinue; " +
            "if (-not $g) { $g = New-HgsGuardian -Name UntrustedGuardian -GenerateCertificates }; " +
            "[Convert]::ToBase64String((New-HgsKeyProtector -Owner $g -AllowUntrustedRoot).RawData)";
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var word in new[] { "-NoProfile", "-NonInteractive", "-Command", script }) start.ArgumentList.Add(word);
        using var process = System.Diagnostics.Process.Start(start) ?? throw new VmKeeperException("Windows PowerShell did not start, so the VM's virtual TPM has no key protector.");
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        if (process.ExitCode != 0 || output.Length == 0)
            throw new VmKeeperException($"Windows' Host Guardian client made no key protector for the VM's virtual TPM (New-HgsKeyProtector, exit code {process.ExitCode}): {errors.Result.Trim()}");
        return Convert.FromBase64String(output.Split('\n')[^1].Trim());
    }

    // The pairs of an earlier start are removed first: Hyper-V refuses to add a pair whose key is there already, and a shorter configuration
    // leaves fewer parts.
    private void SetIgnition(ManagementObject vm, string ignition)
    {
        var management = Service("Msvm_VirtualSystemManagementService");
        var name = (string)vm["ElementName"];
        string Item(string key, string data)
        {
            var item = NewInstance(virtualization.Value, "Msvm_KvpExchangeDataItem");
            item["Name"] = key;
            item["Data"] = data;
            item["Source"] = (ushort)0;
            return Text(item);
        }
        var earlier = Related(SettingsOf(vm), "Msvm_KvpExchangeComponentSettingData").SelectMany(k => (string[]?)k["HostExchangeItems"] ?? [])
            .Select(text => System.Xml.Linq.XElement.Parse(text).Elements("PROPERTY").FirstOrDefault(e => (string?)e.Attribute("NAME") == "Name")?.Element("VALUE")?.Value)
            .Where(key => key is not null && key.StartsWith(HyperVLayout.IgnitionKey + ".", StringComparison.Ordinal))
            .Select(key => Item(key!, "")).ToArray();
        if (earlier.Length > 0)
            Invoke(management, "RemoveKvpItems", p =>
            {
                p["TargetSystem"] = vm.Path.Path;
                p["DataItems"] = earlier;
            }, $"removing the Ignition configuration of {name}'s earlier start");
        var items = HyperVLayout.IgnitionPairs(ignition).Select(pair => Item(pair.Key, pair.Value)).ToArray();
        Invoke(management, "AddKvpItems", p =>
        {
            p["TargetSystem"] = vm.Path.Path;
            p["DataItems"] = items;
        }, $"giving {name} its Ignition configuration");
    }

    private void CheckAddressFree(string name, string address)
    {
        foreach (var settings in Query(virtualization.Value, "SELECT * FROM Msvm_VirtualSystemSettingData WHERE VirtualSystemType = 'Microsoft:Hyper-V:System:Realized'"))
        {
            if ((string?)settings["ElementName"] == name) continue;
            if (settings["Notes"] is string[] notes && notes.Contains(HyperVLayout.AddressNote + address))
                throw new VmKeeperException($"The VM {settings["ElementName"]} has the address {address} on the switch {HyperVLayout.SwitchName} already: the keeper takes each VM's address from its folder, so keep this VM in another folder.");
        }
    }

    private ManagementObject? Switch() =>
        Query(virtualization.Value, $"SELECT * FROM Msvm_VirtualEthernetSwitch WHERE ElementName = '{HyperVLayout.SwitchName}'").SingleOrDefault();

    // The internal switch, the host's address on it and the NAT behind it, made once per machine; a NAT of another name stops the start, since Windows
    // keeps one NAT for the whole machine.
    // Hyper-V's management service has no host system to answer with for some seconds after Windows starts, and the keeper's service starts with it
    private ManagementObject HostSystem() => WaitFor.Value(
        () => Query(virtualization.Value, "SELECT * FROM Msvm_ComputerSystem WHERE Caption = 'Hosting Computer System'").SingleOrDefault(),
        "Hyper-V's management service (Hyper-V Virtual Machine Management)", TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(2));

    private void EnsureNetwork()
    {
        if (Switch() is null)
        {
            var host = HostSystem();
            var switchSettings = NewInstance(virtualization.Value, "Msvm_VirtualEthernetSwitchSettingData");
            switchSettings["ElementName"] = HyperVLayout.SwitchName;
            var internalPort = Default("Microsoft:Hyper-V:Ethernet Connection");
            internalPort["ElementName"] = HyperVLayout.SwitchName;
            internalPort["HostResource"] = new[] { host.Path.Path };
            Invoke(Service("Msvm_VirtualEthernetSwitchManagementService"), "DefineSystem", p =>
            {
                p["SystemSettings"] = Text(switchSettings);
                p["ResourceSettings"] = new[] { Text(internalPort) };
            }, $"making the internal switch {HyperVLayout.SwitchName}");
        }
        var alias = $"vEthernet ({HyperVLayout.SwitchName})";
        ManagementObject? adapter = null;
        for (var i = 0; i < 60 && adapter is null; i++)
        {
            adapter = Query(networking.Value, $"SELECT * FROM MSFT_NetAdapter WHERE Name = '{alias}'").SingleOrDefault();
            if (adapter is null) Thread.Sleep(500);
        }
        if (adapter is null) throw new VmKeeperException($"The switch {HyperVLayout.SwitchName} has no adapter {alias} on this machine.");
        var index = Convert.ToUInt32(adapter["InterfaceIndex"], CultureInfo.InvariantCulture);
        if (!Query(networking.Value, $"SELECT * FROM MSFT_NetIPAddress WHERE InterfaceIndex = {index} AND IPAddress = '{HyperVLayout.HostAddress}'").Any())
        {
            using var addresses = new ManagementClass(networking.Value, new ManagementPath("MSFT_NetIPAddress"), null);
            Invoke(addresses, "Create", p =>
            {
                p["InterfaceIndex"] = index;
                p["IPAddress"] = HyperVLayout.HostAddress;
                p["PrefixLength"] = (byte)24;
            }, $"giving {alias} the address {HyperVLayout.HostAddress}");
        }
        var nats = Query(networking.Value, "SELECT * FROM MSFT_NetNat").ToList();
        if (nats.FirstOrDefault(n => (string)n["Name"] == HyperVLayout.SwitchName) is { } ours)
        {
            if ((string)ours["InternalIPInterfaceAddressPrefix"] != HyperVLayout.NetworkPrefix + ".0/24")
                throw new VmKeeperException($"The NAT {HyperVLayout.SwitchName} covers {ours["InternalIPInterfaceAddressPrefix"]}, not {HyperVLayout.NetworkPrefix}.0/24: remove it (Remove-NetNat {HyperVLayout.SwitchName}) and start the VM again.");
            return;
        }
        if (nats.Count > 0)
            throw new VmKeeperException($"Windows keeps one NAT per machine, and this machine has {string.Join(", ", nats.Select(n => $"{n["Name"]} ({n["InternalIPInterfaceAddressPrefix"]})"))}: the keeper's VMs need theirs, {HyperVLayout.SwitchName} on {HyperVLayout.NetworkPrefix}.0/24.");
        using var natClass = new ManagementClass(networking.Value, new ManagementPath("MSFT_NetNat"), null);
        using var nat = natClass.CreateInstance();
        nat["Name"] = HyperVLayout.SwitchName;
        nat["InternalIPInterfaceAddressPrefix"] = HyperVLayout.NetworkPrefix + ".0/24";
        Put(nat, $"making the NAT {HyperVLayout.SwitchName} for {HyperVLayout.NetworkPrefix}.0/24");
    }

    // Each published port is a NAT mapping from the machine's addresses to the VM's; a mapping of another VM on the same port stops the start.
    private void Publish(VirtualMachine machine, string address)
    {
        var mappings = Query(networking.Value, $"SELECT * FROM MSFT_NetNatStaticMapping WHERE NatName = '{HyperVLayout.SwitchName}'").ToList();
        foreach (var mine in mappings.Where(m => (string)m["InternalIPAddress"] == address)) Delete(mine, $"removing the earlier mapping of port {mine["ExternalPort"]}");
        foreach (var port in machine.Ports)
        {
            if (port.Address is "127.0.0.1" or "localhost" or "::1")
                throw new VmKeeperException($"Hyper-V's NAT does not forward the loopback address {port.Address}:{port.HostPort}: publish 0.0.0.0:{port.HostPort}:{port.GuestPort} or an address of this machine, and from this machine reach the VM at {address}:{port.GuestPort}.");
            if (mappings.FirstOrDefault(m => (string)m["InternalIPAddress"] != address && Convert.ToInt32(m["ExternalPort"], CultureInfo.InvariantCulture) == port.HostPort) is { } taken)
                throw new VmKeeperException($"The port {port.HostPort} is published to {taken["InternalIPAddress"]} already, another of the keeper's VMs.");
            using var mappingClass = new ManagementClass(networking.Value, new ManagementPath("MSFT_NetNatStaticMapping"), null);
            using var mapping = mappingClass.CreateInstance();
            mapping["NatName"] = HyperVLayout.SwitchName;
            mapping["Protocol"] = (byte)6;   // TCP
            mapping["ExternalIPAddress"] = port.Address;
            mapping["ExternalPort"] = (ushort)port.HostPort;
            mapping["InternalIPAddress"] = address;
            mapping["InternalPort"] = (ushort)port.GuestPort;
            Put(mapping, $"publishing {port.Address}:{port.HostPort} to {address}:{port.GuestPort}");
        }
    }

    private static IReadOnlyList<string> MachineDns()
    {
        var scope = Connect(@"\\.\root\cimv2");
        var servers = Query(scope, "SELECT DNSServerSearchOrder FROM Win32_NetworkAdapterConfiguration WHERE IPEnabled = True")
            .SelectMany(a => a["DNSServerSearchOrder"] as string[] ?? [])
            .Where(d => !d.StartsWith(HyperVLayout.NetworkPrefix + ".", StringComparison.Ordinal) && !d.Contains(':', StringComparison.Ordinal))
            .Distinct()
            .ToList();
        return servers.Count > 0 ? servers : throw new VmKeeperException("This machine has no DNS server the keeper's VMs could use: give the VM one in its Ignition configuration.");
    }

    private ManagementObject? Find(string name)
    {
        var found = Query(virtualization.Value, $"SELECT * FROM Msvm_ComputerSystem WHERE ElementName = '{name}'").ToList();
        return found.Count switch
        {
            0 => null,
            1 => found[0],
            _ => throw new VmKeeperException($"Hyper-V has {found.Count} VMs named {name}; the keeper names one VM per folder so: remove the others."),
        };
    }

    private static ushort State(ManagementObject vm)
    {
        vm.Get();
        return Convert.ToUInt16(vm["EnabledState"], CultureInfo.InvariantCulture);
    }

    private void RequestState(ManagementObject vm, ushort state, string what) => Invoke(vm, "RequestStateChange", p => p["RequestedState"] = state, what);

    private static ManagementObject SettingsOf(ManagementObject vm) =>
        vm.GetRelated("Msvm_VirtualSystemSettingData", "Msvm_SettingsDefineState", null, null, null, null, false, null).Cast<ManagementObject>().Single();

    private static IEnumerable<ManagementObject> Related(ManagementObject settings, string type) =>
        settings.GetRelated(type, "Msvm_VirtualSystemSettingDataComponent", null, null, null, null, false, null).Cast<ManagementObject>();

    private string Add(ManagementObject management, ManagementObject settings, ManagementObject resource, string what)
    {
        var result = Invoke(management, "AddResourceSettings", p =>
        {
            p["AffectedConfiguration"] = settings.Path.Path;
            p["ResourceSettings"] = new[] { Text(resource) };
        }, what);
        return ((string[])result["ResultingResourceSettings"]).Single();
    }

    // the default settings of a kind of resource: the primordial pool's capabilities, and the settings they define as the default (ValueRole 0)
    private ManagementObject Default(string subtype)
    {
        var scope = virtualization.Value;
        var pool = Query(scope, $"SELECT * FROM Msvm_ResourcePool WHERE ResourceSubType = '{subtype}' AND Primordial = True").First();
        var capabilities = pool.GetRelated("Msvm_AllocationCapabilities", "Msvm_ElementCapabilities", null, null, null, null, false, null).Cast<ManagementObject>().First();
        foreach (var defines in capabilities.GetRelationships("Msvm_SettingsDefineCapabilities").Cast<ManagementObject>())
            if (Convert.ToUInt16(defines["ValueRole"], CultureInfo.InvariantCulture) == 0)
                return Get(scope, (string)defines["PartComponent"]);
        throw new VmKeeperException($"Hyper-V has no default settings for {subtype}.");
    }

    private ManagementObject Service(string type) => Query(virtualization.Value, $"SELECT * FROM {type}").Single();

    private ManagementBaseObject Invoke(ManagementObject target, string method, Action<ManagementBaseObject> fill, string what, bool waitForJob = true)
    {
        ManagementBaseObject result;
        try
        {
            var parameters = target.GetMethodParameters(method);
            fill(parameters);
            result = target.InvokeMethod(method, parameters, null);
        }
        catch (ManagementException e)
        {
            throw new VmKeeperException($"Hyper-V refused {what} ({method}): {e.Message}", e);
        }
        var code = Convert.ToUInt32(result["ReturnValue"], CultureInfo.InvariantCulture);
        if (code == 4096)
        {
            if (waitForJob) WaitForJob((string)result["Job"], method, what);
        }
        else if (code != 0) throw new VmKeeperException($"Hyper-V refused {what} ({method} returned {code}).");
        return result;
    }

    // Hyper-V's jobs for a VM's state, disks and settings end within seconds; one still running after this limit is stuck, and the command fails
    // naming it instead of waiting with no end
    private static readonly TimeSpan JobLimit = TimeSpan.FromMinutes(3);

    private void WaitForJob(string path, string method, string what)
    {
        var job = Get(virtualization.Value, path);
        var deadline = DateTime.UtcNow + JobLimit;
        while (true)
        {
            job.Get();
            var state = Convert.ToUInt16(job["JobState"], CultureInfo.InvariantCulture);
            if (state == 7) return;  // completed
            if (state is 2 or 3 or 4)
            {
                if (DateTime.UtcNow > deadline)
                    throw new VmKeeperException($"Hyper-V did not finish {what} ({method}) within {JobLimit.TotalMinutes} minutes; its job is {path} at {job["PercentComplete"]}%.");
                Thread.Sleep(200);
                continue;
            }
            throw new VmKeeperException($"Hyper-V failed {what} ({method}): {job["ErrorDescription"]} (error {job["ErrorCode"]}).");
        }
    }

    private static void Put(ManagementObject instance, string what)
    {
        try
        {
            instance.Put();
        }
        catch (ManagementException e)
        {
            throw new VmKeeperException($"Windows refused {what}: {e.Message}", e);
        }
    }

    private static void Delete(ManagementObject instance, string what)
    {
        try
        {
            instance.Delete();
        }
        catch (ManagementException e)
        {
            throw new VmKeeperException($"Windows refused {what}: {e.Message}", e);
        }
    }

    private static ManagementScope Connect(string path)
    {
        var scope = new ManagementScope(path);
        try
        {
            scope.Connect();
        }
        catch (ManagementException e)
        {
            throw new VmKeeperException($"The WMI namespace {path} cannot be opened ({e.Message}): the keeper's VMs need the Hyper-V role, and the keeper needs an administrator.", e);
        }
        catch (UnauthorizedAccessException e)
        {
            throw new VmKeeperException($"The WMI namespace {path} refused this account: run the keeper as an administrator.", e);
        }
        return scope;
    }

    private static IEnumerable<ManagementObject> Query(ManagementScope scope, string query)
    {
        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(query));
        return searcher.Get().Cast<ManagementObject>().ToList();
    }

    private static ManagementObject Get(ManagementScope scope, string path)
    {
        var instance = new ManagementObject(scope, new ManagementPath(path), null);
        instance.Get();
        return instance;
    }

    private static ManagementObject NewInstance(ManagementScope scope, string type)
    {
        using var definition = new ManagementClass(scope, new ManagementPath(type), null);
        return definition.CreateInstance();
    }

    private static string Text(ManagementBaseObject instance) => instance.GetText(TextFormat.WmiDtd20);
}
