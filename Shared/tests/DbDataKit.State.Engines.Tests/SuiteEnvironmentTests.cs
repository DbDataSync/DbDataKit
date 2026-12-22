using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.State.Tests;

/// <summary>Plan 33 section 6c: the one reader of the data folder and state variables, its order, and the refusal of the names of earlier releases (D14).</summary>
public sealed class SuiteEnvironmentTests
{
    private static Func<string, string?> Env(params (string Name, string Value)[] set) =>
        name => set.Where(s => s.Name == name).Select(s => s.Value).FirstOrDefault();

    public static TheoryData<string> AllServices => [.. SuiteEnvironment.Services];

    [Fact]
    public void The_services_are_the_seven_with_a_folder()
    {
        Assert.Equal(["server", "gateway", "runner", "sync", "build", "store", "workspace"], SuiteEnvironment.Services);
        Assert.Equal("DBDATAKIT_DATA_SERVER", SuiteEnvironment.FolderVariable("server"));
        Assert.Equal("DBDATAKIT_DATA_WORKSPACE", SuiteEnvironment.FolderVariable("Workspace"));
        Assert.Equal("DBDATAKIT_STATE_GATEWAY_ENGINE", SuiteEnvironment.StateEngineVariableOf("gateway"));
        Assert.Equal("DBDATAKIT_STATE_RUNNER_CONNECTION", SuiteEnvironment.StateConnectionVariableOf("runner"));
        Assert.Throws<ArgumentException>(() => SuiteEnvironment.FolderVariable("console"));
        Assert.Throws<ArgumentException>(() => SuiteEnvironment.FolderVariable("identity"));
    }

    [Theory]
    [MemberData(nameof(AllServices))]
    public void A_folder_is_the_services_variable_then_the_root_then_the_products_own_default(string service)
    {
        var root = Path.Combine(Path.GetTempPath(), "suite-root");
        var own = Path.Combine(Path.GetTempPath(), "suite-own");

        Assert.Equal("fallback", SuiteEnvironment.ResolveDataFolder(service, Env(), "fallback"));
        Assert.Equal("fallback", SuiteEnvironment.ResolveDataFolder(service, Env((SuiteEnvironment.DataRootVariable, "  ")), "fallback"));

        Assert.Equal(Path.Combine(root, service), SuiteEnvironment.ResolveDataFolder(service, Env((SuiteEnvironment.DataRootVariable, root)), "fallback"));

        var both = Env((SuiteEnvironment.DataRootVariable, root), (SuiteEnvironment.FolderVariable(service), own));
        Assert.Equal(own, SuiteEnvironment.ResolveDataFolder(service, both, "fallback"));

        // another service's variable does not move this one
        var other = SuiteEnvironment.Services.First(s => s != service);
        Assert.Equal("fallback", SuiteEnvironment.ResolveDataFolder(service, Env((SuiteEnvironment.FolderVariable(other), own)), "fallback"));
    }

    [Theory]
    [MemberData(nameof(AllServices))]
    public void The_volume_is_the_services_volume_variable_else_the_data_folder(string service)
    {
        var data = Path.Combine(Path.GetTempPath(), "suite-data", service);
        var volume = Path.Combine(Path.GetTempPath(), "suite-volume", service);
        Assert.Equal($"DBDATAKIT_VOLUME_{service.ToUpperInvariant()}", SuiteEnvironment.VolumeVariable(service));

        Assert.Equal(data, SuiteEnvironment.VolumeFolder(service, data, Env()));
        Assert.Equal(data, SuiteEnvironment.VolumeFolder(service, data, Env((SuiteEnvironment.VolumeVariable(service), " "))));
        Assert.Equal(volume, SuiteEnvironment.VolumeFolder(service, data, Env((SuiteEnvironment.VolumeVariable(service), volume))));

        // another service's volume does not move this one
        var other = SuiteEnvironment.Services.First(s => s != service);
        Assert.Equal(data, SuiteEnvironment.VolumeFolder(service, data, Env((SuiteEnvironment.VolumeVariable(other), volume))));
    }

    [Theory]
    [MemberData(nameof(AllServices))]
    public void A_registered_service_uses_the_machine_folder_unless_the_environment_names_one(string service)
    {
        var machine = SuiteEnvironment.MachineFolder(service);
        Assert.Equal(machine, SuiteEnvironment.ResolveServiceFolder(service, Env()));
        Assert.EndsWith(Path.Combine("DbDataKit", service).Replace('\\', Path.DirectorySeparatorChar), machine.Replace('\\', Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
        if (OperatingSystem.IsLinux()) Assert.Equal($"/var/lib/dbdatakit/{service}", machine);
        Assert.Equal(Path.Combine("x", service), SuiteEnvironment.ResolveServiceFolder(service, Env((SuiteEnvironment.DataRootVariable, "x"))));
    }

    [Theory]
    [MemberData(nameof(AllServices))]
    public void State_is_the_flag_then_the_services_variables_then_the_installs_then_nothing(string service)
    {
        Assert.Null(SuiteEnvironment.ResolveState(service, Env()));

        var install = Env((SuiteEnvironment.StateEngineVariable, EngineNames.Postgres), (SuiteEnvironment.StateConnectionVariable, "Host=install"));
        var fromInstall = SuiteEnvironment.ResolveState(service, install)!;
        Assert.Equal((EngineNames.Postgres, "Host=install"), (fromInstall.Engine, fromInstall.ConnectionString));

        var both = Env(
            (SuiteEnvironment.StateEngineVariable, EngineNames.Postgres), (SuiteEnvironment.StateConnectionVariable, "Host=install"),
            (SuiteEnvironment.StateEngineVariableOf(service), EngineNames.SqlServer), (SuiteEnvironment.StateConnectionVariableOf(service), "Server=own"));
        var own = SuiteEnvironment.ResolveState(service, both)!;
        Assert.Equal((EngineNames.SqlServer, "Server=own"), (own.Engine, own.ConnectionString));

        // each setting on its own: the service names the engine, the install the connection
        var mixed = SuiteEnvironment.ResolveState(service, Env((SuiteEnvironment.StateEngineVariableOf(service), EngineNames.SqlServer), (SuiteEnvironment.StateConnectionVariable, "Server=install")))!;
        Assert.Equal((EngineNames.SqlServer, "Server=install"), (mixed.Engine, mixed.ConnectionString));

        var flagged = SuiteEnvironment.ResolveState(service, both, EngineNames.Sqlite, "Host=flag")!;
        Assert.Equal((EngineNames.Sqlite, "Host=flag"), (flagged.Engine, flagged.ConnectionString));

        // another service's variables do not apply
        var other = SuiteEnvironment.Services.First(s => s != service);
        Assert.Null(SuiteEnvironment.ResolveState(service, Env((SuiteEnvironment.StateEngineVariableOf(other), EngineNames.Postgres))));
    }

    [Fact]
    public void The_resolver_inputs_name_the_variable_that_gave_each_setting()
    {
        var environment = Env((SuiteEnvironment.StateEngineVariable, EngineNames.Postgres), (SuiteEnvironment.StateConnectionVariableOf("store"), "Host=own"));
        var resolved = StateSettingsResolver.Resolve(SuiteEnvironment.StateInputs("store", null, null, "--state-engine", null, "--state-connection", environment));

        Assert.Equal("environment variable DBDATAKIT_STATE_ENGINE", resolved.Sources.Engine.ToString());
        Assert.Equal("environment variable DBDATAKIT_STATE_STORE_CONNECTION", resolved.Sources.Connection.ToString());
        Assert.Equal((EngineNames.Postgres, "Host=own"), (resolved.Settings.Engine, resolved.Settings.ConnectionString));
    }
}
