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
        return SandboxSettingsFile.Read(node, "sandbox.yaml", name => name == "dbdatarunner" ? 998 : null);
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
            serve: [dbdatarunner, 1001]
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
}

/// <summary>The install's edit of the settings file.</summary>
public sealed class SandboxInstallTests
{
    private static readonly Dictionary<string, string> Runtimes = new() { ["dotnet"] = "mcr.microsoft.com/dotnet/runtime:10.0@sha256:ab" };

    [Fact]
    public void A_new_file_serves_the_account_with_the_releases_runtimes_and_every_default()
    {
        var text = SandboxInstall.Settings(null, "sandbox.yaml", "dbdatarunner", Runtimes, null);

        var diagnostics = new List<DbDataKit.Config.Yaml.ConfigDiagnostic>();
        var read = SandboxSettingsFile.Read(DbDataKit.Config.Yaml.StrictYamlReader.Read(text, "sandbox.yaml", diagnostics), "sandbox.yaml", n => n == "dbdatarunner" ? 998 : null);
        Assert.Empty(diagnostics);
        Assert.Equal([998L], read.Launcher.ServedAccounts);
        Assert.Equal("runc", read.Launcher.ContainerRuntime);
        Assert.Equal(Runtimes["dotnet"], read.Launcher.Runtimes["dotnet"]);
    }

    [Fact]
    public void A_second_service_joins_serve_a_new_release_replaces_its_runtimes_image_and_the_runtime_is_set_when_asked()
    {
        var first = SandboxInstall.Settings(null, "sandbox.yaml", "dbdatarunner", new Dictionary<string, string> { ["dotnet"] = "old@sha256:1" }, null);

        var second = SandboxInstall.Settings(first, "sandbox.yaml", "dbdataworkspace", Runtimes, "runsc");
        var again = SandboxInstall.Settings(second, "sandbox.yaml", "dbdataworkspace", Runtimes, null);

        Assert.Equal(second, again);
        Assert.Contains("serve: [dbdatarunner, dbdataworkspace]", second, StringComparison.Ordinal);
        Assert.Contains("mcr.microsoft.com/dotnet/runtime:10.0@sha256:ab", second, StringComparison.Ordinal);
        Assert.Contains("runtime: runsc", second, StringComparison.Ordinal);
        Assert.DoesNotContain("old@sha256:1", second, StringComparison.Ordinal);
    }
}
