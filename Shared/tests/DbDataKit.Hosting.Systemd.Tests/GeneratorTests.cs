using System.Runtime.CompilerServices;

namespace DbDataKit.Hosting.Systemd.Tests;

public class GeneratorTests
{
    private static string SourceDir([CallerFilePath] string? path = null) => Path.GetDirectoryName(path)!;

    /// <summary>Compare to Golden/name. Set UPDATE_GOLDEN=1 to rewrite the expected file from the source tree.</summary>
    private static void Golden(string name, string actual)
    {
        if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1")
        {
            File.WriteAllText(Path.Combine(SourceDir(), "Golden", name), actual);
        }

        var expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", name)).Replace("\r\n", "\n");
        Assert.Equal(expected, actual);
    }

    private static SystemdUnitOptions Dynamic() => new()
    {
        Name = "dbdatakit-gateway",
        Description = "DbDataGateway",
        ExecStart = "/opt/dbdatakit-gateway/current/DbDataGateway.Server --urls https://0.0.0.0:8443",
        WorkingDirectory = "/opt/dbdatakit-gateway/current",
        StateDirectories = ["dbdatakit-gateway"],
        ConfigurationDirectories = ["dbdatakit-gateway"],
        LogsDirectories = ["dbdatakit-gateway"],
        LoadCredentials = new Dictionary<string, string> { ["pfx-password"] = "/etc/dbdatakit-gateway/secrets/pfx-password", ["api-key"] = "/etc/dbdatakit-gateway/secrets/api-key" },
        Environment = new Dictionary<string, string> { ["DOTNET_ENVIRONMENT"] = "Production" },
        WatchdogSec = TimeSpan.FromSeconds(30),
    };

    [Fact]
    public void Unit_dynamic_user_golden() => Golden("unit-dynamic.service", SystemdUnitGenerator.Generate(Dynamic()));

    [Fact]
    public void Unit_dedicated_user_golden() =>
        Golden("unit-dedicated.service", SystemdUnitGenerator.Generate(new SystemdUnitOptions
        {
            Name = "dbdatasync",
            Description = "DbDataSync",
            ExecStart = "/opt/dbdatasync/current/dbdatasync serve",
            DynamicUser = false,
            User = "dbdatasync",
            Type = "simple",
            ReadWritePaths = ["/var/lib/dbdatasync", "/srv/sync-data"],
            Capabilities = ["CAP_NET_BIND_SERVICE"],
        }));

    [Fact]
    public void The_modes_of_the_state_and_logs_directories_follow_them_and_must_be_octal()
    {
        var text = SystemdUnitGenerator.Generate(new SystemdUnitOptions
        {
            Name = "x", ExecStart = "/opt/x", DynamicUser = false, User = "x", Group = "dbdatakit",
            StateDirectories = ["dbdatakit/x"], StateDirectoryMode = "0700", LogsDirectories = ["dbdatakit/x"], LogsDirectoryMode = "0700",
        });
        Assert.Contains("StateDirectory=dbdatakit/x\nStateDirectoryMode=0700\n", text);
        Assert.Contains("LogsDirectory=dbdatakit/x\nLogsDirectoryMode=0700\n", text);
        Assert.Contains("User=x\nGroup=dbdatakit\n", text);
        Assert.DoesNotContain("DirectoryMode", SystemdUnitGenerator.Generate(new SystemdUnitOptions { Name = "x", ExecStart = "/opt/x", StateDirectoryMode = "0700", LogsDirectoryMode = "0700" }));
        Assert.Throws<ArgumentException>(() => SystemdUnitGenerator.Generate(new SystemdUnitOptions { Name = "x", ExecStart = "/opt/x", StateDirectories = ["x"], StateDirectoryMode = "0789" }));
    }

    [Fact]
    public void The_start_timeout_is_written_only_when_set_and_must_be_positive()
    {
        Assert.DoesNotContain("TimeoutStartSec", SystemdUnitGenerator.Generate(Dynamic()));
        var text = SystemdUnitGenerator.Generate(new SystemdUnitOptions { Name = "x", ExecStart = "/opt/x/x", TimeoutStartSec = TimeSpan.FromMinutes(15) });
        Assert.Contains("TimeoutStartSec=900\nTimeoutStopSec=45\n", text);
        Assert.Throws<ArgumentException>(() => SystemdUnitGenerator.Generate(new SystemdUnitOptions { Name = "x", ExecStart = "/opt/x/x", TimeoutStartSec = TimeSpan.Zero }));
    }

    [Fact]
    public void Hardening_can_be_narrowed_to_a_subset()
    {
        var text = SystemdUnitGenerator.Generate(new SystemdUnitOptions
        {
            Name = "x", ExecStart = "/opt/x", DynamicUser = false, User = "x", ReadWritePaths = ["/srv/x"],
            Hardening = SystemdHardening.NoNewPrivileges | SystemdHardening.ProtectSystem,
        });

        Assert.Contains("NoNewPrivileges=yes\n", text);
        Assert.Contains("ProtectSystem=strict\n", text);
        Assert.Contains("ReadWritePaths=/srv/x\n", text);
        foreach (var absent in new[] { "ProtectHome", "PrivateTmp", "PrivateDevices", "UMask", "CapabilityBoundingSet", "AmbientCapabilities", "ProtectKernel", "RestrictNamespaces" })
            Assert.DoesNotContain(absent, text);
    }

    [Fact]
    public void No_hardening_still_lists_read_write_paths_and_omits_the_section_without_them()
    {
        var withPaths = SystemdUnitGenerator.Generate(new SystemdUnitOptions { Name = "x", ExecStart = "/opt/x", DynamicUser = false, User = "x", ReadWritePaths = ["/srv/x"], Hardening = SystemdHardening.None });
        var without = SystemdUnitGenerator.Generate(new SystemdUnitOptions { Name = "x", ExecStart = "/opt/x", DynamicUser = false, User = "x", Hardening = SystemdHardening.None });

        Assert.Contains("# Hardening\nReadWritePaths=/srv/x\n", withPaths);
        Assert.DoesNotContain("# Hardening", without);
    }

    [Fact]
    public void A_quoted_absolute_executable_is_accepted_and_a_quoted_relative_one_is_not()
    {
        Assert.Contains("ExecStart=\"/opt/my app/x\" serve\n", SystemdUnitGenerator.Generate(new SystemdUnitOptions { Name = "x", ExecStart = "\"/opt/my app/x\" serve" }));
        Assert.Throws<ArgumentException>(() => SystemdUnitGenerator.Generate(new SystemdUnitOptions { Name = "x", ExecStart = "\"opt/x\" serve" }));
    }

    [Fact]
    public void Unit_always_carries_the_hardening_baseline()
    {
        var text = SystemdUnitGenerator.Generate(Dynamic());
        foreach (var line in new[] { "NoNewPrivileges=yes", "ProtectSystem=strict", "ProtectHome=yes", "PrivateTmp=yes", "Restart=on-failure", "DynamicUser=yes", "WatchdogSec=30", "LoadCredential=api-key:/etc/dbdatakit-gateway/secrets/api-key" })
        {
            Assert.Contains(line + "\n", text);
        }

        Assert.DoesNotContain("User=root", text);
        Assert.DoesNotContain("\r", text);
    }

    [Fact]
    public void A_device_the_service_opens_is_bound_into_its_private_dev_and_allowed_and_only_a_node_under_dev_is_taken()
    {
        var unit = SystemdUnitGenerator.Generate(new SystemdUnitOptions { Name = "a", ExecStart = "/bin/a", Devices = ["/dev/tpmrm0"] });
        Assert.Contains("PrivateDevices=yes\n", unit);
        Assert.Contains("BindPaths=-/dev/tpmrm0\nDeviceAllow=/dev/tpmrm0 rw\n", unit);
        Assert.Throws<ArgumentException>(() => SystemdUnitGenerator.Generate(new SystemdUnitOptions { Name = "a", ExecStart = "/bin/a", Devices = ["/etc/shadow"] }));
        Assert.Throws<ArgumentException>(() => SystemdUnitGenerator.Generate(new SystemdUnitOptions { Name = "a", ExecStart = "/bin/a", Devices = ["/dev/../etc/shadow"] }));
    }

    [Fact]
    public void Unit_refuses_injection_and_relative_paths()
    {
        Assert.Throws<ArgumentException>(() => SystemdUnitGenerator.Generate(Dynamic().WithDescription("x\nExecStartPre=/bin/evil")));
        Assert.Throws<ArgumentException>(() => SystemdUnitGenerator.Generate(new SystemdUnitOptions { Name = "a", ExecStart = "relative/bin" }));
        Assert.Throws<ArgumentException>(() => SystemdUnitGenerator.Generate(new SystemdUnitOptions { Name = "a", ExecStart = "/bin/a", DynamicUser = false }));
        Assert.Throws<ArgumentException>(() => SystemdUnitGenerator.Generate(new SystemdUnitOptions { Name = "a", ExecStart = "/bin/a", ReadWritePaths = ["data"] }));
        Assert.Throws<ArgumentException>(() => SystemdUnitGenerator.Generate(new SystemdUnitOptions { Name = "a", ExecStart = "/bin/a", StateDirectories = ["../etc"] }));
    }

    [Fact]
    public void Dockerfile_runtime_golden() =>
        Golden("runtime.Dockerfile", DockerfileGenerator.Generate(new DockerfileOptions { EntryAssembly = "DbDataGateway.Server.dll" }));

    [Fact]
    public void Dockerfile_dev_pinned_chiseled_golden() =>
        Golden("dev.Dockerfile", DockerfileGenerator.Generate(new DockerfileOptions
        {
            EntryAssembly = "dbdatakit-runner.dll",
            Flavor = ImageFlavor.Dev,
            BaseImage = "mcr.microsoft.com/dotnet/sdk:10.0@sha256:" + new string('a', 64),
            Port = 5080,
            HasShell = false,
        }));

    [Fact]
    public void Dockerfile_is_never_root_and_has_healthcheck()
    {
        var text = DockerfileGenerator.Generate(new DockerfileOptions { EntryAssembly = "A.dll" });
        Assert.Contains("USER 1654:1654", text);
        Assert.Contains("HEALTHCHECK", text);
        Assert.DoesNotContain("sdk", text);
        Assert.Throws<ArgumentException>(() => DockerfileGenerator.Generate(new DockerfileOptions { EntryAssembly = "A.dll", Uid = 0 }));
        Assert.Throws<ArgumentException>(() => DockerfileGenerator.Generate(new DockerfileOptions { EntryAssembly = "A.dll", BaseImage = "evil image" }));
        Assert.Throws<ArgumentException>(() => DockerfileGenerator.Generate(new DockerfileOptions { EntryAssembly = "A\".dll" }));
    }
}

internal static class OptionsExtensions
{
    public static SystemdUnitOptions WithDescription(this SystemdUnitOptions o, string description) => new()
    {
        Name = o.Name,
        ExecStart = o.ExecStart,
        Description = description,
    };
}
