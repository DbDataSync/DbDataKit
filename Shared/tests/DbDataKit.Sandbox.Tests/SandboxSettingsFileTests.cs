using DbDataKit.Config.Yaml;

namespace DbDataKit.Sandbox.Tests;

/// <summary>The launcher's settings file: every limit has a default and a key, and a key or value the launcher does not take fails naming it.</summary>
public sealed class SandboxSettingsFileTests
{
    private static SandboxProgramSettings Read(string yaml)
    {
        var diagnostics = new List<ConfigDiagnostic>();
        var node = StrictYamlReader.Read(yaml, "sandbox.yaml", diagnostics);
        Assert.Empty(diagnostics);
        return SandboxSettingsFile.Read(node, "sandbox.yaml", name => name == "dbdatakit-runner" ? 998 : null);
    }

    [Fact]
    public void A_file_with_only_its_runtimes_takes_every_default()
    {
        var settings = Read("runtimes:\n  dotnet: mcr.microsoft.com/dotnet/runtime:10.0@sha256:0123\n");

        Assert.Equal(SandboxSettingsFile.DefaultRoot, settings.Launcher.Root);
        Assert.Equal(SandboxSettingsFile.DefaultSocket, settings.Socket);
        Assert.Equal(DockerApi.DockerSocket, settings.Platform);
        Assert.Equal("runc", settings.Launcher.ContainerRuntime);
        Assert.Equal(65534, settings.Launcher.SandboxUid);
        Assert.Equal(1024 * 1024, settings.Launcher.MaxOutputBytes);
        Assert.Equal(1024 * 1024, settings.Launcher.MaxRequestBytes);
        Assert.Equal(512, settings.Launcher.MaxProcesses);
        Assert.Equal(256, settings.Launcher.GvisorProcessAllowance);
        Assert.Equal(3600, settings.Launcher.MaxTimeoutSeconds);   // one hour, the Runner's default time limit of a task
        Assert.Empty(settings.Launcher.ServedAccounts);
    }

    [Fact]
    public void Every_limit_and_the_served_accounts_are_read_from_the_file()
    {
        var settings = Read("""
            root: /srv/sandbox
            socket: /run/sb.sock
            platform: /run/podman/podman.sock
            runtime: runsc
            runtimes:
              dotnet: img@sha256:1
              shell: img2@sha256:2
            serve: [dbdatakit-runner, 1001]
            sandbox_uid: 60000
            limits:
              memory_mb: 4096
              cpus: 1.5
              processes: 1024
              gvisor_processes: 300
              timeout_seconds: 60
              variables: 8
              variable_bytes: 1000
              output_bytes: 2000
              request_bytes: 3000
              tmp_mb: 32
            """);

        var l = settings.Launcher;
        Assert.Equal(("/srv/sandbox", "/run/sb.sock", "/run/podman/podman.sock", "runsc"), (l.Root, settings.Socket, settings.Platform, l.ContainerRuntime));
        Assert.Equal(["dotnet", "shell"], l.Runtimes.Keys.Order());
        Assert.Equal([998L, 1001L], l.ServedAccounts.Order());
        Assert.Equal((60000, 4096, 1.5, 1024, 300, 60), (l.SandboxUid, l.MaxMemoryMb, l.MaxCpus, l.MaxProcesses, l.GvisorProcessAllowance, l.MaxTimeoutSeconds));
        Assert.Equal((8, 1000, 2000, 3000, 32), (l.MaxVariables, l.MaxVariableBytes, l.MaxOutputBytes, l.MaxRequestBytes, l.TmpMb));
    }

    [Theory]
    [InlineData("runtimes:\n  dotnet: i\nnetwork: bridge\n", "`network` (line 3) is not a setting of the launcher")]
    [InlineData("runtimes:\n  dotnet: i\nlimits:\n  privileged: 1\n", "`limits.privileged` (line 4) is not a setting of the launcher")]
    [InlineData("root: /x\n", "`runtimes` is missing")]
    [InlineData("runtimes:\n  dotnet: i\nlimits:\n  output_bytes: lots\n", "`limits.output_bytes` (line 4) must be a whole number above 0, not 'lots'")]
    [InlineData("runtimes:\n  dotnet: i\nserve: [nobody-here]\n", "names the account 'nobody-here', which this machine does not have")]
    [InlineData("runtimes:\n  dotnet: i\nsandbox_uid: 0\n", "`sandbox_uid` (line 3) must be a whole number above 0, not '0'")]
    [InlineData("runtimes:\n  dotnet: i\nserve: [65534]\n", "names the sandbox account 65534")]
    [InlineData("runtimes:\n  dotnet: i\nroot: relative\n", "`root` must be an absolute folder")]
    public void A_setting_the_launcher_does_not_take_fails_naming_it(string yaml, string message)
    {
        var e = Assert.Throws<SandboxSettingsException>(() => Read(yaml));
        Assert.Contains(message, e.Message, StringComparison.Ordinal);
        Assert.StartsWith("sandbox.yaml: ", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_windows_launcher_reads_its_pipe_its_session_and_the_served_accounts_as_sids()
    {
        var diagnostics = new List<ConfigDiagnostic>();
        var node = StrictYamlReader.Read("""
            runtimes:
              dotnet: registry.example/sandbox-dotnet@sha256:0123
            serve: ['NT SERVICE\DbDataRunner', S-1-5-21-1-2-3-1001]
            pipe: sandbox-test
            session:
              memory_mb: 8192
              cpus: 4
            """, "sandbox.yaml", diagnostics);
        Assert.Empty(diagnostics);

        var settings = SandboxSettingsFile.Read(node, "sandbox.yaml", _ => null, SandboxSettingsFile.WindowsSid);

        Assert.Equal(SandboxSettingsFile.DefaultWindowsRoot, settings.Launcher.Root);
        Assert.Equal("sandbox-test", settings.Pipe);
        Assert.Equal(new SandboxSessionSettings("dbdatakit-sandbox", Path.Combine(SandboxSettingsFile.DefaultWindowsRoot, "session"), 8192, 4), settings.Session);
        // the SID Windows gives NT SERVICE\DbDataRunner, known from the name alone
        Assert.Equal(new HashSet<string> { "S-1-5-80-3862533623-2772866762-410968076-2938674833-476081058", "S-1-5-21-1-2-3-1001" }, settings.Launcher.ServedSids.ToHashSet());
        Assert.Empty(settings.Launcher.ServedAccounts);
    }

    [Fact]
    public void A_windows_launcher_takes_its_session_s_defaults_and_refuses_an_account_it_cannot_find()
    {
        var diagnostics = new List<ConfigDiagnostic>();
        var plain = SandboxSettingsFile.Read(StrictYamlReader.Read("runtimes:\n  dotnet: x\n", "sandbox.yaml", diagnostics), "sandbox.yaml", _ => null, _ => null);
        Assert.Equal(SandboxSessionSettings.DefaultPipe, plain.Pipe);
        Assert.Equal(4096, plain.Session.MemoryMb);
        Assert.Equal(2, plain.Session.Cpus);
        // a Windows launcher carries a run's connections through its relay program, beside its own program unless the file names another folder
        Assert.Equal(SandboxSettingsFile.DefaultRelayProgram, plain.Launcher.RelayProgram);
        Assert.Equal(30, plain.Launcher.RelayStartSeconds);

        var e = Assert.Throws<SandboxSettingsException>(() => SandboxSettingsFile.Read(
            StrictYamlReader.Read("runtimes:\n  dotnet: x\nserve: [nobody]\n", "sandbox.yaml", diagnostics), "sandbox.yaml", _ => null, _ => null));
        Assert.Equal("sandbox.yaml: `serve` (line 3) names the account 'nobody', which this machine does not have.", e.Message);

        var session = Assert.Throws<SandboxSettingsException>(() => SandboxSettingsFile.Read(
            StrictYamlReader.Read("runtimes:\n  dotnet: x\nsession:\n  disk_gb: 10\n", "sandbox.yaml", diagnostics), "sandbox.yaml", _ => null, _ => null));
        Assert.StartsWith("sandbox.yaml: `session.disk_gb` (line 4) is not a setting of the launcher; it takes session.name, session.storage, session.memory_mb, session.cpus.", session.Message);
    }
}

/// <summary>The install's edit of the settings file.</summary>
public sealed class SandboxInstallTests
{
    private static readonly Dictionary<string, string> Runtimes = new() { ["dotnet"] = "mcr.microsoft.com/dotnet/runtime:10.0@sha256:ab" };

    [Fact]
    public void A_new_file_serves_the_account_with_the_releases_runtimes_and_every_default()
    {
        var text = SandboxInstall.Settings(null, "sandbox.yaml", "dbdatakit-runner", Runtimes, null);

        var diagnostics = new List<DbDataKit.Config.Yaml.ConfigDiagnostic>();
        var read = SandboxSettingsFile.Read(DbDataKit.Config.Yaml.StrictYamlReader.Read(text, "sandbox.yaml", diagnostics), "sandbox.yaml", n => n == "dbdatakit-runner" ? 998 : null);
        Assert.Empty(diagnostics);
        Assert.Equal([998L], read.Launcher.ServedAccounts);
        Assert.Equal("runc", read.Launcher.ContainerRuntime);
        Assert.Equal(Runtimes["dotnet"], read.Launcher.Runtimes["dotnet"]);
    }

    [Fact]
    public void A_second_service_joins_serve_a_new_release_replaces_its_runtimes_image_and_the_runtime_is_set_when_asked()
    {
        var first = SandboxInstall.Settings(null, "sandbox.yaml", "dbdatakit-runner", new Dictionary<string, string> { ["dotnet"] = "old@sha256:1" }, null);

        var second = SandboxInstall.Settings(first, "sandbox.yaml", "dbdatakit-workspace", Runtimes, "runsc");
        var again = SandboxInstall.Settings(second, "sandbox.yaml", "dbdatakit-workspace", Runtimes, null);

        Assert.Equal(second, again);
        Assert.Contains("serve: [dbdatakit-runner, dbdatakit-workspace]", second, StringComparison.Ordinal);
        Assert.Contains("mcr.microsoft.com/dotnet/runtime:10.0@sha256:ab", second, StringComparison.Ordinal);
        Assert.Contains("runtime: runsc", second, StringComparison.Ordinal);
        Assert.DoesNotContain("old@sha256:1", second, StringComparison.Ordinal);
    }
}

/// <summary>The <c>sandbox:</c> section of a service's <c>server.yaml</c>.</summary>
public sealed class SandboxServiceSettingsTests
{
    private static SandboxServiceSettings Read(string yaml)
    {
        var diagnostics = new List<DbDataKit.Config.Yaml.ConfigDiagnostic>();
        var root = (DbDataKit.Config.Yaml.YamlMapping?)DbDataKit.Config.Yaml.StrictYamlReader.Read(yaml, "server.yaml", diagnostics);
        return SandboxServiceSettings.Read(root?.Get("sandbox"), "server.yaml");
    }

    [Fact]
    public void No_section_or_no_missing_line_is_refuse_with_the_launchers_defaults()
    {
        Assert.Equal(SandboxServiceSettings.Default, Read("listen: https://127.0.0.1:7841\n"));
        Assert.Equal(SandboxMissing.Refuse, Read("sandbox:\n  root: /sandbox\n").Missing);
        Assert.Equal(SandboxServiceSettings.Default, SandboxServiceSettings.Load("/no/such/server.yaml"));
    }

    [Fact]
    public void A_service_in_a_container_names_where_the_launchers_socket_and_folder_are_mounted()
    {
        var settings = Read("sandbox:\n  missing: allow\n  socket: /sandbox/sandbox.sock\n  root: /sandbox\n");

        Assert.Equal(new SandboxServiceSettings(SandboxMissing.Allow, "/sandbox/sandbox.sock", "/sandbox"), settings);
        var client = Assert.IsType<SandboxClient>(settings.Client());
        Assert.Equal(("/sandbox/sandbox.sock", "/sandbox"), (client.SocketPath, client.Root));
    }

    [Theory]
    [InlineData("sandbox:\n  missing: yes\n", "'sandbox.missing: yes' is not a value of the setting")]
    [InlineData("sandbox:\n  network: none\n", "`sandbox.network` (line 2) is not a setting")]
    [InlineData("sandbox: allow\n", "`sandbox` (line 1) must be a mapping")]
    [InlineData("sandbox:\n  root: relative\n", "must be absolute paths")]
    public void A_value_the_section_does_not_take_fails_naming_the_file(string yaml, string message)
    {
        var e = Assert.Throws<SandboxSettingsException>(() => Read(yaml));
        Assert.StartsWith("server.yaml: ", e.Message, StringComparison.Ordinal);
        Assert.Contains(message, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_windows_launcher_reads_its_relay_and_a_linux_launcher_has_none()
    {
        var diagnostics = new List<ConfigDiagnostic>();
        var folder = OperatingSystem.IsWindows() ? @"D:\sandbox\relay" : "/opt/sandbox/relay";
        var yaml = $"runtimes:\n  dotnet: x\nrelay:\n  program: '{folder}'\n  start_seconds: 45\n";

        var windows = SandboxSettingsFile.Read(StrictYamlReader.Read(yaml, "sandbox.yaml", diagnostics), "sandbox.yaml", _ => null, _ => null);
        var linux = SandboxSettingsFile.Read(StrictYamlReader.Read("runtimes:\n  dotnet: x\n", "sandbox.yaml", diagnostics), "sandbox.yaml", _ => null);

        Assert.Empty(diagnostics);
        Assert.Equal((folder, 45), (windows.Launcher.RelayProgram, windows.Launcher.RelayStartSeconds));
        Assert.Null(linux.Launcher.RelayProgram);
        var e = Assert.Throws<SandboxSettingsException>(() => SandboxSettingsFile.Read(
            StrictYamlReader.Read("runtimes:\n  dotnet: x\nrelay:\n  port: 80\n", "sandbox.yaml", diagnostics), "sandbox.yaml", _ => null, _ => null));
        Assert.Equal("sandbox.yaml: `relay.port` (line 4) is not a setting of the launcher; it takes relay.program, relay.start_seconds.", e.Message);
    }
}
