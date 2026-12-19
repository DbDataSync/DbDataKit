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

    [Fact]
    public void Nothing_is_refused_when_no_old_name_is_set()
    {
        Assert.Null(SuiteEnvironment.OldNameProblem(Env()));
        SuiteEnvironment.RefuseOldNames(Env((SuiteEnvironment.DataRootVariable, "x"), (SuiteEnvironment.StateEngineVariable, EngineNames.Postgres)));
    }

    public static TheoryData<string, string> EveryOldName => new(SuiteEnvironment.OldNames.Select(o => (o.Old, o.New)));

    [Theory]
    [MemberData(nameof(EveryOldName))]
    public void Each_old_name_that_is_set_stops_the_service_naming_the_new_one_and_saying_there_is_no_alias(string old, string replacement)
    {
        var environment = Env((old, "anything"));

        var problem = SuiteEnvironment.OldNameProblem(environment);

        Assert.NotNull(problem);
        Assert.Contains(old, problem);
        Assert.Contains(replacement, problem);
        Assert.Contains("no alias", problem);
        var thrown = Assert.Throws<SuiteEnvironmentException>(() => SuiteEnvironment.RefuseOldNames(environment));
        Assert.Equal(problem, thrown.Message);
        // an empty value is a set variable too
        Assert.NotNull(SuiteEnvironment.OldNameProblem(Env((old, ""))));
    }

    public static TheoryData<string> EveryMovedName => new(SuiteEnvironment.MovedNames.Select(o => o.Old));

    [Theory]
    [MemberData(nameof(EveryMovedName))]
    public void A_variable_whose_setting_moved_into_the_configuration_stops_the_service_saying_where_the_setting_is_kept(string old)
    {
        var environment = Env((old, "prod,dev"));

        var problem = SuiteEnvironment.OldNameProblem(environment);

        Assert.NotNull(problem);
        Assert.Contains(old, problem);
        Assert.Contains(old.EndsWith("_GROUP", StringComparison.Ordinal) ? "server.yaml" : "runner.yaml", problem);
        Assert.Contains("no variable replaces it", problem);
        Assert.Equal(problem, Assert.Throws<SuiteEnvironmentException>(() => SuiteEnvironment.RefuseOldNames(environment)).Message);
    }

    [Fact]
    public void The_list_is_the_one_in_plan_33_and_no_old_name_is_also_a_new_one()
    {
        string[] expectedOld =
        [
            "DBDATAKIT_CONSOLE_DIR", "DBDATARUNNER_SERVER_DIR", "DBDATASTORE_SERVER_DIR", "DBDATAWORKSPACE_SERVER_DIR", "DBDATABUILD_SERVER_DIR",
            "DbDataSync__App__RepoRoot", "DBGATEWAY_Gateway__DataDirectory", "DBGATEWAY_Gateway__State__Engine", "DBGATEWAY_Gateway__State__Connection",
            "DBDATAKIT_CONSOLE_STATE_ENGINE", "DBDATAKIT_CONSOLE_STATE_CONNECTION",
            "DBDATARUNNER_STATE_ENGINE", "DBDATARUNNER_STATE_CONNECTION", "DBDATASTORE_STATE_ENGINE", "DBDATASTORE_STATE_CONNECTION",
            "DBDATAWORKSPACE_STATE_ENGINE", "DBDATAWORKSPACE_STATE_CONNECTION", "DBDATABUILD_STATE_ENGINE", "DBDATABUILD_STATE_CONNECTION",
            // SC31a
            "DBDATAKIT_CONSOLE_URL", "DBDATAKIT_CONSOLE_ANNOUNCE_URL", "DBDATAKIT_CONSOLE_ANNOUNCE_LISTEN",
            "DBDATA_SECRETS_KEY_FILE", "DBDATA_SIGNING_KEY", "DBGATEWAY_WORKER_SECRET",
            "DBDATA_UPGRADE_CHANNEL", "DBDATA_UPGRADE_MIRROR", "DBDATA_UPGRADE_REPO",
            "DBDATARUNNER_MAX_ARTIFACT_BYTES", "DBDATARUNNER_ACTIVATION_MAX_WAIT_SECONDS", "DBDATARUNNER_TASK_ENVIRONMENT", "DBDATARUNNER_CLIENT_DIR",
            "DBDATAGATEWAY_CLIENT_DIR", "DBDATASYNC_API_URL", "DBDATASYNC_RUNNER_TOKEN", "DBDATASYNC_STATE_ENDPOINT",
            "DBDATABUILD_ACTOR", "DBDATABUILD_CHECK_RESULTS", "DBDATABUILD_DUCKDB_CLOCK_OVERRIDES", "DBDATABUILD_POLYGLOT_PATH", "DBDATABUILD_STATEMENT_LOG_DIR",
        ];
        Assert.Equal(expectedOld.Order(), SuiteEnvironment.OldNames.Select(o => o.Old).Order());
        var news = SuiteEnvironment.OldNames.Select(o => o.New).ToHashSet();
        Assert.DoesNotContain(SuiteEnvironment.OldNames, o => news.Contains(o.Old));
        // a new name is never refused
        foreach (var name in news) Assert.Null(SuiteEnvironment.OldNameProblem(Env((name, "x"))));
    }

    [Theory]
    [InlineData("DBDATAKIT_DATA_IDENTITY")]
    [InlineData("DBDATAKIT_STATE_IDENTITY_ENGINE")]
    [InlineData("DBDATAKIT_STATE_IDENTITY_CONNECTION")]
    [InlineData("DBDATAKIT_IDENTITY_DIR")]
    [InlineData("DBDATAKIT_IDENTITY_STATE_CONNECTION")]
    public void A_variable_of_the_identity_home_that_ran_on_its_own_stops_the_service_naming_it_and_the_gateways_home(string name)
    {
        var problem = SuiteEnvironment.OldNameProblem(Env((name, "x")));
        Assert.NotNull(problem);
        Assert.Contains(name, problem);
        Assert.Contains("identity module of its Gateway", problem);
        Assert.Equal(problem, Assert.Throws<SuiteEnvironmentException>(() => SuiteEnvironment.RefuseOldNames(Env((name, "x")))).Message);
    }

    [Fact]
    public void The_gateways_old_password_variable_is_refused_with_no_replacement_since_no_variable_holds_a_password()
    {
        var problem = SuiteEnvironment.OldNameProblem(Env(("DBGATEWAY_PASSWORD", "x")));
        Assert.NotNull(problem);
        Assert.Contains("DBGATEWAY_PASSWORD", problem);
        Assert.Contains("ask for it when they run", problem);
        Assert.DoesNotContain("DBDATAKIT_GATEWAY_PASSWORD", problem);
    }

    [Theory]
    [InlineData("DBDATA_SECRET_DBDATA_SYNC_CONNECTION_ORDERS", "DBDATAKIT_SECRET_DBDATA_SYNC_CONNECTION_ORDERS")]
    [InlineData("DBDATA_BUILD_WAREHOUSE_READ", "DBDATAKIT_BUILD_WAREHOUSE_READ")]
    [InlineData("DBGATEWAY_Gateway__Management__Port", "DBDATAKIT_Gateway__Management__Port")]
    [InlineData("DBPROXY_Proxy__Listen__Port", "DBDATAKIT_Gateway__Listen__Port")]
    [InlineData("DBPROXY_Other", "DBDATAKIT_Other")]
    [InlineData("dbgateway_Gateway__Listen__Port", "DBDATAKIT_Gateway__Listen__Port")]
    public void Each_old_prefix_that_is_set_stops_the_service_naming_the_new_name(string old, string replacement)
    {
        var environment = Env((old, "anything"));
        Func<IEnumerable<string>> names = () => [old, "PATH"];

        var problem = SuiteEnvironment.OldNameProblem(environment, names);

        Assert.NotNull(problem);
        Assert.Contains(old, problem);
        Assert.Contains(replacement, problem);
        Assert.Contains("no alias", problem);
        Assert.Equal(problem, Assert.Throws<SuiteEnvironmentException>(() => SuiteEnvironment.RefuseOldNames(environment, names)).Message);
        // an environment that cannot list its names is checked for the exact names only
        Assert.Null(SuiteEnvironment.OldNameProblem(environment));
    }

    [Fact]
    public void The_prefix_rules_are_the_four_of_plan_33_and_have_no_exception_for_the_variables_of_tests()
    {
        Assert.Equal(["DBDATA_SECRET_", "DBDATA_BUILD_", "DBGATEWAY_", "DBPROXY_"], SuiteEnvironment.OldPrefixes.Select(r => r.Prefix));
        foreach (var rule in SuiteEnvironment.OldPrefixes) Assert.StartsWith("DBDATAKIT_", rule.NewPrefix);

        // SC31b: the variables of tests are DBDATAKIT_TEST_*, so a leftover DBGATEWAY_TEST_ or DBPROXY_ one is refused like any other (a CI machine or a shell
        // that still sets an old test variable of another family, DBDATA_TEST_ or DBKIT_TEST_, has an unused variable, which nothing refuses)
        foreach (var test in new[] { "DBGATEWAY_TEST_SQLSERVER", "DBGATEWAY_E2E_ADDRESS", "DBGATEWAY_REQUIRE_POSTGRES", "DBGATEWAY_LIVE_USER", "DBGATEWAY_UPDATE_GOLDEN", "DBGATEWAY_ADMIN_TESTS", "DBPROXY_TEST_SQLSERVER_PASSWORD" })
        {
            var problem = SuiteEnvironment.OldNameProblem(Env((test, "x")), () => [test]);
            Assert.NotNull(problem);
            Assert.Contains(test, problem);
            Assert.Contains("DBDATAKIT_" + test[(test.IndexOf('_') + 1)..], problem);
        }
        Assert.Null(SuiteEnvironment.OldNameProblem(Env(("DBDATAKIT_TEST_SQLSERVER", "x"), ("DBDATAKIT_TEST_REQUIRE_POSTGRES", "x")), () => ["DBDATAKIT_TEST_SQLSERVER", "DBDATAKIT_TEST_REQUIRE_POSTGRES"]));
        Assert.Null(SuiteEnvironment.OldNameProblem(Env(("DBDATA_TEST_SQLSERVER", "x"), ("DBKIT_TEST_MSSQL", "x"), ("DBDATA_REQUIRE_POSTGRES", "x")), () => ["DBDATA_TEST_SQLSERVER", "DBKIT_TEST_MSSQL", "DBDATA_REQUIRE_POSTGRES"]));
        // the prefix alone is not a variable of the family, and a name that only contains it is not one
        Assert.Null(SuiteEnvironment.OldNameProblem(Env(("DBGATEWAY_", "x"), ("X_DBGATEWAY_Y", "x")), () => ["DBGATEWAY_", "X_DBGATEWAY_Y"]));
        // the new spellings are never refused
        Assert.Null(SuiteEnvironment.OldNameProblem(Env(("DBDATAKIT_Gateway__Listen__Port", "1"), ("DBDATAKIT_SECRET_X", "1"), ("DBDATAKIT_BUILD_X_READ", "1")), () => ["DBDATAKIT_Gateway__Listen__Port", "DBDATAKIT_SECRET_X", "DBDATAKIT_BUILD_X_READ"]));
    }

    [Fact]
    public void The_process_environment_is_listed_when_none_is_injected()
    {
        const string name = "DBGATEWAY_Gateway__Sc31aRefusalProbe";
        Environment.SetEnvironmentVariable(name, "x");
        try
        {
            var problem = SuiteEnvironment.OldNameProblem();
            Assert.NotNull(problem);
            Assert.Contains(name, problem);
            Assert.Contains("DBDATAKIT_Gateway__Sc31aRefusalProbe", problem);
        }
        finally { Environment.SetEnvironmentVariable(name, null); }
    }
}
