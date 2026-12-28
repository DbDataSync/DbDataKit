using System.Diagnostics;
using System.Text.Json.Nodes;
using DbDataKit.Config.Yaml;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The host in its own image: the container the host makes for itself from its settings, the machine's command, the record of the host's container,
/// the journal read from the container's log, the keeper's channel in the settings, and a handover to a host of another image and its way back.
/// </summary>
public sealed class HostContainerTests
{
    // the mounts of a host's container as /proc/self/mountinfo lists them: its own layer, its pseudo file systems and the machine's folders
    private const string HostContainerMounts = """
        1201 1100 0:62 / / rw,relatime master:1 - overlay overlay rw,lowerdir=/var/lib/docker/overlay2/l/A
        1202 1201 0:65 / /proc rw,nosuid,nodev,noexec,relatime - proc proc rw
        1203 1201 0:66 / /dev rw,nosuid - tmpfs tmpfs rw,size=65536k,mode=755
        1210 1201 8:1 /var/lib/docker/containers/abc/hosts /etc/hosts rw,relatime - ext4 /dev/sda1 rw
        1211 1201 8:1 /etc/dbdatakit /etc/dbdatakit rw,relatime - ext4 /dev/sda1 rw
        1212 1201 0:24 /docker.sock /run/docker.sock rw,nosuid,nodev - tmpfs tmpfs rw,mode=755
        1213 1201 8:17 /backup\040copies /backup\040copies rw,relatime - ext4 /dev/sdb1 rw
        """;

    [Fact]
    public void A_file_named_on_the_machine_s_command_must_be_in_a_folder_the_host_s_container_mounts_from_the_machine()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host runs in a container only on Linux");
        Assert.Null(HostContainerSelf.NotOnTheMachine("/etc/dbdatakit/suite-root.sealed", HostContainerMounts));
        Assert.Null(HostContainerSelf.NotOnTheMachine("/backup copies/signer/root.sealed", HostContainerMounts));
        // in the container's own layer or a file system of the container: written there, it never reaches the machine
        var usb = HostContainerSelf.NotOnTheMachine("/media/usb/suite-root.sealed", HostContainerMounts);
        Assert.NotNull(usb);
        Assert.Contains("/media/usb/suite-root.sealed is not a file of the machine here", usb);
        Assert.NotNull(HostContainerSelf.NotOnTheMachine("/dev/shm/root.sealed", HostContainerMounts));
        Assert.NotNull(HostContainerSelf.NotOnTheMachine("/etc/dbdatakit-other/file", HostContainerMounts));
        // outside a container (no host container and no one-off container named in the environment) every path is the machine's
        Assert.Null(HostContainerSelf.NotOnTheMachine("/media/usb/suite-root.sealed"));
    }

    private const string Digest = "sha256:0a0e20d12b84b081fb737fddb92d8d205edce9ac2dc62796d2aab30f03804498";

    private static HostSettings Read(string text) =>
        HostSettingsFile.Read(StrictYamlReader.Read(text, "host.yaml", new List<ConfigDiagnostic>()), "host.yaml");

    private static string Refusal(string text) => Assert.Throws<HostSettingsException>(() => Read(text)).Message;

    [Fact]
    public void The_host_s_container_has_the_platform_s_socket_and_its_folders_at_their_own_paths_and_runs_on_the_machine_s_network()
    {
        // the host runs in a container only on Linux, where the paths of host.yaml are Linux paths
        if (OperatingSystem.IsWindows()) return;
        var settings = Read($"schema: host/1\nservices:\n  console:\n    image: {Digest}\n");
        var spec = HostContainerSpec.For(settings, "/etc/dbdatakit/host.yaml", HostContainerSpec.FirstName(settings.Prefix), "dbdatakit-host@" + Digest);
        var body = spec.Body(HostContainerSpec.DockerRestartPolicy);

        Assert.Equal("dbdatakit", spec.Name);
        Assert.Equal(["/var/run/docker.sock:/var/run/docker.sock", "/etc/dbdatakit:/etc/dbdatakit"], spec.Binds);
        Assert.Equal(["serve", "--settings", "/etc/dbdatakit/host.yaml"], spec.Command);
        Assert.Equal("unless-stopped", body["HostConfig"]!["RestartPolicy"]!["Name"]!.GetValue<string>());
        Assert.Equal("host", body["HostConfig"]!["NetworkMode"]!.GetValue<string>());
        Assert.Equal(["label=disable"], spec.SecurityOptions);
        Assert.Empty(spec.Devices);
        Assert.Equal("DBDATAKIT_HOST_CONTAINER=dbdatakit", body["Env"]![0]!.GetValue<string>());
        Assert.Equal(["CMD", "/opt/dbdatakit/dbdatakit", "container", "health"], body["Healthcheck"]!["Test"]!.AsArray().Select(w => w!.GetValue<string>()));
        // the label of the host's own container is not the label of the containers it manages, which it would remove as unknown
        Assert.Equal("dbdatakit", spec.Labels[HostContainerSpec.SelfLabel]);
        Assert.False(spec.Labels.ContainsKey(ServiceContainerSpec.HostLabel));
        Assert.Equal(["--network", "host", "--security-opt", "label=disable", "--volume", "/var/run/docker.sock:/var/run/docker.sock", "--volume", "/etc/dbdatakit:/etc/dbdatakit"],
            spec.RunOptions);
    }

    [Fact]
    public void Podman_brings_back_only_containers_with_the_policy_always_so_the_host_has_it_there()
    {
        var spec = HostContainerSpec.For(Read($"schema: host/1\nplatform: /run/podman/podman.sock\nservices:\n  console:\n    image: {Digest}\n"), "/etc/dbdatakit/host.yaml", "dbdatakit", "img");
        Assert.Equal("always", spec.Body(HostContainerSpec.PodmanRestartPolicy)["HostConfig"]!["RestartPolicy"]!["Name"]!.GetValue<string>());
        Assert.Equal("/run/podman/podman.sock:/run/podman/podman.sock", spec.Binds[0]);
    }

    [Fact]
    public void A_sealed_master_key_brings_the_TPM_and_the_keeper_s_channel_brings_its_key_folder_and_vsock()
    {
        var settings = Read($"schema: host/1\nmaster_key: tpm\nchannel:\n  listen: vsock\nservices:\n  console:\n    image: {Digest}\n");
        var spec = HostContainerSpec.For(settings, "/etc/dbdatakit/host.yaml", "dbdatakit", "img");

        Assert.Equal(["/dev/tpmrm0"], spec.Devices);
        Assert.Contains("/etc/dbdatakit-vm:/etc/dbdatakit-vm:ro", spec.Binds);
        Assert.Equal(["label=disable", "seccomp=unconfined"], spec.SecurityOptions);

        // on TCP (Hyper-V), the default seccomp profile stays
        var tcp = HostContainerSpec.For(Read($"schema: host/1\nchannel:\n  listen: tcp\n  from: 10.78.70.1\nservices:\n  console:\n    image: {Digest}\n"), "/etc/dbdatakit/host.yaml", "dbdatakit", "img");
        Assert.Equal(["label=disable"], tcp.SecurityOptions);
    }

    [Fact]
    public void Settings_outside_the_host_s_folders_are_mounted_too()
    {
        // the host runs in a container only on Linux, where the paths of host.yaml are Linux paths
        if (OperatingSystem.IsWindows()) return;
        var spec = HostContainerSpec.For(Read($"schema: host/1\nservices:\n  console:\n    image: {Digest}\n"), "/srv/conf/host.yaml", "dbdatakit", "img");
        Assert.Contains("/srv/conf:/srv/conf", spec.Binds);

        // the folder of the signer's copies too, unless it is inside one already mounted
        var copies = HostContainerSpec.For(Read($"schema: host/1\nservices:\n  console:\n    image: {Digest}\nsigner:\n  backup_directory: /backup/signer\n"), "/srv/conf/host.yaml", "dbdatakit", "img");
        Assert.Contains("/backup/signer:/backup/signer", copies.Binds);
        var inside = HostContainerSpec.For(Read($"schema: host/1\nservices:\n  console:\n    image: {Digest}\nsigner:\n  backup_directory: /etc/dbdatakit/copies\n"), "/srv/conf/host.yaml", "dbdatakit", "img");
        Assert.DoesNotContain(inside.Binds, b => b.StartsWith("/etc/dbdatakit/copies", StringComparison.Ordinal));
    }

    [Fact]
    public void The_host_s_two_names_alternate_from_one_handover_to_the_next()
    {
        Assert.Equal("dbdatakit-next", HostContainerSpec.OtherName("dbdatakit", "dbdatakit"));
        Assert.Equal("dbdatakit", HostContainerSpec.OtherName("dbdatakit", "dbdatakit-next"));
        Assert.Equal("lab-next", HostContainerSpec.OtherName("lab", "lab"));
    }

    [Fact]
    public void The_keeper_s_channel_listens_on_vsock_or_on_TCP_from_one_address()
    {
        Assert.Null(Read($"schema: host/1\nservices:\n  console:\n    image: {Digest}\n").Channel);
        Assert.True(Read($"schema: host/1\nchannel:\n  listen: vsock\nservices:\n  console:\n    image: {Digest}\n").Channel!.OnVsock);
        Assert.Equal("10.78.70.1", Read($"schema: host/1\nchannel:\n  listen: tcp\n  from: 10.78.70.1\nservices:\n  console:\n    image: {Digest}\n").Channel!.From!.ToString());

        Assert.Contains("channel", Refusal($"schema: host/1\nchannel:\n  listen: tcp\nservices:\n  console:\n    image: {Digest}\n"));
        Assert.Contains("channel", Refusal($"schema: host/1\nchannel:\n  listen: serial\nservices:\n  console:\n    image: {Digest}\n"));
        Assert.Contains("channel", Refusal($"schema: host/1\nchannel:\n  listen: vsock\n  from: 10.78.70.1\nservices:\n  console:\n    image: {Digest}\n"));
    }

    [Fact]
    public void The_record_of_the_host_s_container_is_read_back_as_written_and_is_the_root_s_alone()
    {
        var folders = Directory.CreateTempSubdirectory("dbdatakit-host-record-").FullName;
        try
        {
            Assert.Null(HostContainerRecord.Read(folders));
            var record = new HostContainerRecord("dbdatakit-next", Digest, ["--network", "host", "--volume", "/etc/dbdatakit:/etc/dbdatakit"]);
            record.Write(folders);
            var read = HostContainerRecord.Read(folders)!;
            Assert.Equal(record.Name, read.Name);
            Assert.Equal(record.Image, read.Image);
            Assert.Equal(record.RunOptions, read.RunOptions);
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(HostContainerRecord.FolderIn(folders)));
        }
        finally
        {
            Directory.Delete(folders, recursive: true);
        }
    }

    [Fact]
    public void The_machine_s_command_runs_in_the_running_host_and_otherwise_in_a_one_off_container_of_the_recorded_image()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("dbdatakit-wrapper-").FullName;
        try
        {
            var folders = Path.Combine(root, "folders");
            new HostContainerRecord("dbdatakit", "sha256:feed", ["--network", "host", "--volume", "/etc/dbdatakit:/etc/dbdatakit"]).Write(folders);
            // a docker that answers inspect with the state the test gives, and prints every other call
            var bin = Path.Combine(root, "bin");
            Directory.CreateDirectory(bin);
            File.WriteAllText(Path.Combine(bin, "docker"), """
                #!/bin/sh
                if [ "$1 $2" = "container inspect" ]; then echo "$FAKE_STATE"; exit 0; fi
                echo "docker $*"
                """);
            File.SetUnixFileMode(Path.Combine(bin, "docker"), (UnixFileMode)0b111_101_101);
            var wrapper = Path.Combine(root, "dbdatakit");
            File.WriteAllText(wrapper, HostContainerSpec.Wrapper(folders));
            File.SetUnixFileMode(wrapper, (UnixFileMode)0b111_101_101);

            Assert.Equal("docker exec --interactive dbdatakit /opt/dbdatakit/dbdatakit status --json", Run(wrapper, bin, "true", "status", "--json"));
            Assert.Equal($"docker run --rm --interactive --env {HostContainerSpec.ImageVariable}=sha256:feed --network host --volume /etc/dbdatakit:/etc/dbdatakit sha256:feed status --json",
                Run(wrapper, bin, "false", "status", "--json"));

            // before the host's first start there is no record: the install's image and options, written into the script, run the command
            var first = Path.Combine(root, "first");
            File.WriteAllText(first, HostContainerSpec.Wrapper(Path.Combine(root, "nothing"),
                new HostContainerRecord("dbdatakit", "ghcr.io/example/dbdatakit-host@sha256:beef", ["--network", "host", "--volume", "/etc/it's:/etc/it's"])));
            File.SetUnixFileMode(first, (UnixFileMode)0b111_101_101);
            Assert.Equal($"docker run --rm --interactive --env {HostContainerSpec.ImageVariable}=ghcr.io/example/dbdatakit-host@sha256:beef --network host --volume /etc/it's:/etc/it's ghcr.io/example/dbdatakit-host@sha256:beef container install --wait 0",
                Run(first, bin, "false", "container", "install", "--wait", "0"));

            // Docker's command kept with Docker stopped, and the host on rootful Podman: the command runs through Podman
            var both = Path.Combine(root, "both");
            Directory.CreateDirectory(both);
            File.WriteAllText(Path.Combine(both, "docker"), """
                #!/bin/sh
                echo "Cannot connect to the Docker daemon at unix:///var/run/docker.sock. Is the docker daemon running?" >&2
                exit 1
                """);
            File.WriteAllText(Path.Combine(both, "podman"), """
                #!/bin/sh
                if [ "$1 $2" = "container inspect" ]; then echo "$FAKE_STATE"; exit 0; fi
                echo "podman $*"
                """);
            File.SetUnixFileMode(Path.Combine(both, "docker"), (UnixFileMode)0b111_101_101);
            File.SetUnixFileMode(Path.Combine(both, "podman"), (UnixFileMode)0b111_101_101);
            Assert.Equal("podman exec --interactive dbdatakit /opt/dbdatakit/dbdatakit status", Run(wrapper, both, "true", "status"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // Starts a script the test has just written. A process another test starts at the same time holds a copy of this process's open descriptors from
    // its fork until its exec, the script's write descriptor among them, and executing the script in that window fails with ETXTBSY ("Text file
    // busy", errno 26); the window ends at that process's exec, so the start is tried again for up to five seconds.
    private static Process StartWritten(ProcessStartInfo start)
    {
        for (var tries = 1; ; tries++)
        {
            try
            {
                return Process.Start(start)!;
            }
            catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 26 && tries < 100)
            {
                Thread.Sleep(50);
            }
        }
    }

    private static string Run(string wrapper, string bin, string state, params string[] args)
    {
        var start = new ProcessStartInfo(wrapper) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment["PATH"] = bin + ":/usr/bin:/bin";
        start.Environment["FAKE_STATE"] = state;
        using var process = StartWritten(start);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        var errors = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, errors);
        return output.Trim();
    }

    [Fact]
    public void Each_line_of_the_host_s_log_is_an_entry_of_the_journal_with_its_level_and_a_cursor_after_which_reading_goes_on()
    {
        var time = DateTimeOffset.Parse("2026-12-21T10:00:00.123456789Z", System.Globalization.CultureInfo.InvariantCulture);
        const string stamp = "2026-12-21T10:00:00.123456789Z";
        var warning = new ContainerLogLine(time, stamp, false,
            """{"EventId":0,"LogLevel":"Warning","Category":"DbDataKit.Host.ServiceHost","Message":"The runner's container dbdatakit-runner stopped (exit code 137); the host starts it again.","State":{}}""");
        var entry = HostContainerJournal.Read("abc", warning);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal("DbDataKit.Host.ServiceHost[0] The runner's container dbdatakit-runner stopped (exit code 137); the host starts it again.", entry.Message);
        Assert.Equal("abc@" + stamp, entry.Cursor);

        // the line is the systemd journal's, which the host on Windows reads, with the text as it is
        var line = HostContainerJournal.Line(entry);
        Assert.Contains("The runner's container", line);
        Assert.Equal(entry, HostJournal.Parse(line));

        // a line the program wrote as plain text keeps its stream's level
        Assert.Equal(LogLevel.Information, HostContainerJournal.Read("abc", new ContainerLogLine(time, stamp, false, "The host service stopped.")).Level);
        Assert.Equal(LogLevel.Error, HostContainerJournal.Read("abc", new ContainerLogLine(time, stamp, true, "Unhandled exception.")).Level);

        var cursor = HostContainerJournal.ParseCursor(entry.Cursor!)!.Value;
        Assert.Equal("abc", cursor.Container);
        Assert.False(HostContainerJournal.After(warning, cursor));
        Assert.True(HostContainerJournal.After(warning with { Time = time.AddTicks(1), Timestamp = "2026-12-21T10:00:00.1234569Z" }, cursor));
        Assert.Null(HostContainerJournal.ParseCursor("s=1;i=2"));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_handover_starts_the_next_host_under_the_other_name_and_ends_when_it_is_ready()
    {
        if (OperatingSystem.IsWindows()) return;
        using var machine = new Machine();
        machine.Platform.NextHealth = "healthy";
        var said = new List<string>();
        using var held = new HostLockHold(machine.Folders);
        held.Take();

        var result = await machine.Handover().RunAsync("dbdatakit", "dbdatakit-host:2", TimeSpan.FromSeconds(5), held, said.Add, TestContext.Current.CancellationToken);

        Assert.True(result.HandedOver, result.Message);
        Assert.Equal("dbdatakit-next", result.Next);
        // the services stopped, the console last, before the next host started; the lock was the next host's to take
        Assert.Equal(["dbdatakit-runner", "dbdatakit-console"], machine.Platform.Stopped);
        Assert.False(held.Held);
        var next = Assert.Single(machine.Platform.Hosts);
        Assert.Equal("dbdatakit-next", next.Name);
        Assert.Equal("dbdatakit-host:2", next.Image);
        Assert.Contains(said, s => s.Contains("keeps the way back", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(HostHandover.WayBackIn(machine.Folders), "host.yaml")));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_handover_to_a_host_that_is_not_ready_in_time_is_refused_and_the_way_back_is_put_in_place()
    {
        if (OperatingSystem.IsWindows()) return;
        using var machine = new Machine();
        machine.Platform.NextHealth = "starting";
        // the next host changes the settings and a service's folder before it fails
        machine.Platform.OnStart = () =>
        {
            File.AppendAllText(machine.SettingsPath, "# written by the next host\n");
            File.WriteAllText(Path.Combine(machine.Folders, "runner", "state.txt"), "changed");
        };
        using var held = new HostLockHold(machine.Folders);
        held.Take();
        var before = File.ReadAllText(machine.SettingsPath);

        var result = await machine.Handover().RunAsync("dbdatakit", "dbdatakit-host:broken", TimeSpan.FromSeconds(2), held, _ => { }, TestContext.Current.CancellationToken);

        Assert.False(result.HandedOver);
        Assert.Contains("refused", result.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(machine.SettingsPath));
        Assert.Equal("kept", File.ReadAllText(Path.Combine(machine.Folders, "runner", "state.txt")));
        Assert.True(held.Held);
        Assert.Empty(machine.Platform.Hosts);
        Assert.Contains(machine.Platform.Removed, id => id.StartsWith("host", StringComparison.Ordinal));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_handovers_work_runs_with_the_services_stopped_before_the_next_host_starts()
    {
        if (OperatingSystem.IsWindows()) return;
        using var machine = new Machine();
        machine.Platform.NextHealth = "healthy";
        using var held = new HostLockHold(machine.Folders);
        held.Take();
        var stoppedAtPrepare = -1;
        var hostsAtPrepare = -1;
        var work = new HandoverWork((say, _) =>
        {
            stoppedAtPrepare = machine.Platform.Stopped.Count;
            hostsAtPrepare = machine.Platform.Hosts.Count;
            say("the upgrade keeps its way back");
            return Task.CompletedTask;
        }, (_, _) => throw new InvalidOperationException("the work is undone only when the next host is refused"));
        var said = new List<string>();

        var result = await machine.Handover().RunAsync("dbdatakit", "dbdatakit-host:2", TimeSpan.FromSeconds(5), held, said.Add, TestContext.Current.CancellationToken, work);

        Assert.True(result.HandedOver, result.Message);
        Assert.Equal((2, 0), (stoppedAtPrepare, hostsAtPrepare));
        Assert.Contains("the upgrade keeps its way back", said);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_refused_next_host_has_the_handovers_work_undone_and_a_failed_work_starts_no_next_host()
    {
        if (OperatingSystem.IsWindows()) return;
        using var machine = new Machine();
        machine.Platform.NextHealth = "starting";
        using var held = new HostLockHold(machine.Folders);
        held.Take();
        var undone = false;
        var work = new HandoverWork((_, _) => Task.CompletedTask, (_, _) =>
        {
            undone = true;
            return Task.CompletedTask;
        });

        var result = await machine.Handover().RunAsync("dbdatakit", "dbdatakit-host:broken", TimeSpan.FromSeconds(2), held, _ => { }, TestContext.Current.CancellationToken, work);
        Assert.False(result.HandedOver);
        Assert.True(undone);
        Assert.True(held.Held);

        using var again = new Machine();
        using var lockOfAgain = new HostLockHold(again.Folders);
        lockOfAgain.Take();
        var failing = new HandoverWork((_, _) => throw new HostUpgradeException("the release's images did not pull"), null);
        var refusal = await Assert.ThrowsAsync<HostUpgradeException>(() =>
            again.Handover().RunAsync("dbdatakit", "dbdatakit-host:2", TimeSpan.FromSeconds(2), lockOfAgain, _ => { }, TestContext.Current.CancellationToken, failing));
        Assert.Contains("the release's images did not pull", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(again.Platform.Hosts);
        Assert.True(lockOfAgain.Held);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_container_of_the_other_name_that_is_no_host_of_this_machine_stops_the_handover_before_anything_stops()
    {
        if (OperatingSystem.IsWindows()) return;
        using var machine = new Machine();
        machine.Platform.Add(new ServiceContainer("x1", "dbdatakit-next", new Dictionary<string, string>(), ServiceContainerState.Running, null, 0));
        using var held = new HostLockHold(machine.Folders);
        held.Take();

        var refusal = await Assert.ThrowsAsync<HostUpgradeException>(() => machine.Handover().RunAsync("dbdatakit", "img", TimeSpan.FromSeconds(1), held, _ => { }, TestContext.Current.CancellationToken));
        Assert.Contains("dbdatakit-next", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(machine.Platform.Stopped);
        Assert.True(held.Held);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_handover_waits_for_a_command_that_holds_a_service_s_lock_before_it_stops_anything()
    {
        if (OperatingSystem.IsWindows()) return;
        using var machine = new Machine();
        machine.Platform.NextHealth = "healthy";
        using var held = new HostLockHold(machine.Folders);
        held.Take();
        // a command (key rotate, a state command) works on the Runner and holds its lock for a moment
        var command = ServiceLock.TryTake(machine.Folders, "runner")!;
        var said = new List<string>();
        var stoppedWhileHeld = -1;
        // the command ends once the handover says it waits for the lock
        void Say(string line)
        {
            said.Add(line);
            if (!line.Contains("waits for the runner's lock", StringComparison.Ordinal)) return;
            stoppedWhileHeld = machine.Platform.Stopped.Count;
            command.Dispose();
        }

        var result = await machine.Handover().RunAsync("dbdatakit", "dbdatakit-host:2", TimeSpan.FromSeconds(5), held, Say, TestContext.Current.CancellationToken);

        Assert.True(result.HandedOver, result.Message);
        Assert.Equal(0, stoppedWhileHeld);
        Assert.Contains(said, s => s.Contains("waits for the runner's lock", StringComparison.Ordinal));
        // the locks are the next host's once the handover started it
        using var free = ServiceLock.TryTake(machine.Folders, "runner");
        Assert.NotNull(free);
    }

    // a machine with a console and a Runner running, its settings file and the services' folders
    private sealed class Machine : IDisposable
    {
        private readonly string root = Directory.CreateTempSubdirectory("dbdatakit-handover-").FullName;

        public Machine()
        {
            Folders = Path.Combine(root, "folders");
            SettingsPath = Path.Combine(Folders, "host.yaml");
            foreach (var service in new[] { "console", "runner" }) Directory.CreateDirectory(Path.Combine(Folders, service));
            File.WriteAllText(Path.Combine(Folders, "runner", "state.txt"), "kept");
            File.WriteAllText(SettingsPath, $"schema: host/1\nfolders: {Folders}\nservices:\n  console:\n    image: {Digest}\n  runner:\n    image: {Digest}\n");
            Settings = HostSettingsFile.Load(SettingsPath);
            foreach (var service in Settings.Services)
                Platform.Add(new ServiceContainer(service.Name, $"dbdatakit-{service.Name}", new Dictionary<string, string> { [ServiceContainerSpec.HostLabel] = "dbdatakit" }, ServiceContainerState.Running, "healthy", 0));
        }

        public string Folders { get; }

        public string SettingsPath { get; }

        public HostSettings Settings { get; }

        public FakeHosts Platform { get; } = new();

        public HostHandover Handover() => new(Settings, SettingsPath, Platform, Platform) { Poll = TimeSpan.FromMilliseconds(50) };

        public void Dispose() => Directory.Delete(root, recursive: true);
    }

    private sealed class FakeHosts : IServiceContainers, IHostContainers
    {
        private readonly Dictionary<string, ServiceContainer> containers = [];
        private int next;

        public string? NextHealth { get; set; }

        public Action? OnStart { get; set; }

        public List<string> Stopped { get; } = [];

        public List<string> Removed { get; } = [];

        public List<HostContainerSpec> Hosts { get; } = [];

        public string Name => "fake";

        public void Add(ServiceContainer container) => containers[container.Id] = container;

        public Task<string> CreateAsync(HostContainerSpec spec, CancellationToken cancel)
        {
            var id = $"host{++next}";
            Hosts.Add(spec);
            containers[id] = new ServiceContainer(id, spec.Name, spec.Labels, ServiceContainerState.Created, null, 0);
            return Task.FromResult(id);
        }

        public Task<IReadOnlyList<ServiceContainer>> HostsAsync(string prefix, CancellationToken cancel) =>
            Task.FromResult<IReadOnlyList<ServiceContainer>>([.. containers.Values.Where(c => c.Labels.GetValueOrDefault(HostContainerSpec.SelfLabel) == prefix)]);

        public Task<string> DescribeAsync(CancellationToken cancel) => Task.FromResult("fake");

        public Task<ServiceImage?> ImageAsync(string image, CancellationToken cancel) => Task.FromResult<ServiceImage?>(new ServiceImage(image, "0:0"));

        public Task PullAsync(string image, CancellationToken cancel) => Task.CompletedTask;

        public Task<IReadOnlyList<ServiceContainer>> ListAsync(string host, CancellationToken cancel) =>
            Task.FromResult<IReadOnlyList<ServiceContainer>>([.. containers.Values.Where(c => c.Host == host)]);

        public Task<ServiceContainer?> FindAsync(string name, CancellationToken cancel) =>
            Task.FromResult(containers.Values.FirstOrDefault(c => c.Name == name || c.Id == name));

        public Task<string> CreateAsync(ServiceContainerSpec spec, CancellationToken cancel) => throw new NotSupportedException();

        public Task<string> CreateAsync(StateContainerSpec spec, CancellationToken cancel) => throw new NotSupportedException();

        public Task StartAsync(string id, CancellationToken cancel)
        {
            if (id.StartsWith("host", StringComparison.Ordinal)) OnStart?.Invoke();
            containers[id] = containers[id] with { State = ServiceContainerState.Running, Health = id.StartsWith("host", StringComparison.Ordinal) ? NextHealth : "healthy" };
            return Task.CompletedTask;
        }

        public Task StopAsync(string id, int seconds, CancellationToken cancel)
        {
            Stopped.Add(containers[id].Name);
            containers[id] = containers[id] with { State = ServiceContainerState.Exited };
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string id, CancellationToken cancel)
        {
            containers.Remove(id);
            Removed.Add(id);
            if (id.StartsWith("host", StringComparison.Ordinal)) Hosts.Clear();
            return Task.CompletedTask;
        }

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, CancellationToken cancel) => throw new NotSupportedException();

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, ReadOnlyMemory<byte> input, CancellationToken cancel) =>
            throw new NotSupportedException();
    }
}
