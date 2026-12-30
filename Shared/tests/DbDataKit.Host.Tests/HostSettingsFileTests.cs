using DbDataKit.Config.Yaml;
using DbDataKit.Hosting.Startup;
using DbDataKit.Web.Trust;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Host.Tests;

/// <summary>The host's settings file: what it takes, its defaults, and the refusals that name the file, the line and the key.</summary>
public sealed class HostSettingsFileTests
{
    private const string Digest = "sha256:0a0e20d12b84b081fb737fddb92d8d205edce9ac2dc62796d2aab30f03804498";

    private static HostSettings Read(string text)
    {
        var diagnostics = new List<ConfigDiagnostic>();
        return HostSettingsFile.Read(StrictYamlReader.Read(text, "host.yaml", diagnostics), "host.yaml");
    }

    private static string Refusal(string text) => Assert.Throws<HostSettingsException>(() => Read(text)).Message;

    [Fact]
    public void The_file_names_the_services_the_machine_runs_with_their_images_and_the_rest_has_defaults()
    {
        var settings = Read($"""
            schema: host/1
            services:
              runner:
                image: ghcr.io/example/dbdatakit-runner@{Digest}
              console:
                image: ghcr.io/example/dbdatakit-console@{Digest}
              gateway:
                image: {Digest}
                publish: [7821, 7820]
            """);

        Assert.Equal("/var/run/docker.sock", settings.Platform);
        Assert.Equal("/etc/dbdatakit", settings.Folders);
        Assert.Equal(5, settings.WatchSeconds);
        // in the suite's start order, the console first
        Assert.Equal(["console", "gateway", "runner"], settings.Services.Select(s => s.Name));
        Assert.Equal([7800, 7802], settings.Services[0].Publish);   // its web address and its listener for peers
        Assert.Equal([7821, 7820], settings.Services[1].Publish);
        Assert.Empty(settings.Services[2].Publish);
        Assert.Equal(SuiteServices.Runner, settings.Services[2].Service);
    }

    [Fact]
    public void A_Runner_s_entry_names_its_group_main_without_one_and_a_group_that_is_no_name_or_on_another_service_stops_the_host()
    {
        Assert.Equal("main", Read($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\n").Services.Single().Group);
        Assert.Equal("eu", Read($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\n    group: eu\n").Services.Single().Group);
        Assert.Null(Read($"schema: host/1\nservices:\n  console:\n    image: {Digest}\n").Services.Single().Group);

        Assert.Contains("`services.runner.group` (line 5): 'EU West' is not a group name: use 1 to 64 lowercase letters",
            Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\n    group: EU West\n"));
        Assert.Contains("`services.gateway.group` (line 5): the host gives a group to the runner only",
            Refusal($"schema: host/1\nservices:\n  gateway:\n    image: {Digest}\n    group: sales\n"));
    }

    [Fact]
    public void The_runtime_image_of_sandboxed_runs_is_pinned_like_the_services_and_a_file_without_one_has_none()
    {
        Assert.Null(Read($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\n").Runtime);
        Assert.Equal($"ghcr.io/example/dbdatakit-runtime@{Digest}",
            Read($"schema: host/1\nruntime: ghcr.io/example/dbdatakit-runtime@{Digest}\nservices:\n  runner:\n    image: {Digest}\n").Runtime);
        var message = Refusal($"schema: host/1\nruntime: dbdatakit-runtime:dev\nservices:\n  runner:\n    image: {Digest}\n");
        Assert.Contains("`runtime` (line 2) is 'dbdatakit-runtime:dev', which is not pinned", message);
    }

    [Fact]
    public void The_master_key_is_kept_in_a_file_unless_the_file_says_tpm()
    {
        Assert.Equal(HostKeyProtection.File, Read($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\n").MasterKey);
        Assert.Equal(HostKeyProtection.Tpm, Read($"schema: host/1\nmaster_key: tpm\nservices:\n  runner:\n    image: {Digest}\n").MasterKey);
        Assert.Equal(HostKeyProtection.File, Read($"schema: host/1\nmaster_key: file\nservices:\n  runner:\n    image: {Digest}\n").MasterKey);
        Assert.Equal("host.yaml: `master_key` (line 2) is 'tpm2'; it is file or tpm.", Refusal($"schema: host/1\nmaster_key: tpm2\nservices:\n  runner:\n    image: {Digest}\n"));
    }

    [Fact]
    public void A_Gateway_with_no_publish_line_publishes_its_public_listener_and_Flight_SQL_and_never_its_management_port()
    {
        // the Gateway's image listens on its management port (7822) on the container's addresses for the console's network; the machine's
        // addresses reach it only when the administrator names 7822 under publish
        var settings = Read($"schema: host/1\nservices:\n  gateway:\n    image: {Digest}\n");
        Assert.Equal([7820, 7821], settings.Services.Single().Publish);
    }

    private const string Thumbprint = "sha256:3f0c4b1e2d5a6978877665544332211000ffeeddccbbaa998877665544332211";

    private static string RemoteConsole(string machine = "runner-1.example.com") =>
        $"console:\n  address: https://console.example.com:7802\n  suite_root: {Thumbprint}\n  machine: {machine}\n";

    [Fact]
    public void A_console_on_another_machine_is_kept_with_the_suites_root_and_each_service_then_publishes_the_port_the_console_calls_it_at()
    {
        var settings = Read($"schema: host/1\nservices:\n  gateway:\n    image: {Digest}\n  runner:\n    image: {Digest}\n  workspace:\n    image: {Digest}\n" + RemoteConsole());
        var console = settings.Console!;
        Assert.Equal(new Uri("https://console.example.com:7802"), console.Address);
        Assert.Equal(Thumbprint["sha256:".Length..], console.SuiteRoot);
        Assert.Equal("runner-1.example.com", console.Machine);
        Assert.Equal([7820, 7821, 7822], settings.Services.Single(s => s.Name == "gateway").Publish);
        Assert.Equal([7840], settings.Services.Single(s => s.Name == "runner").Publish);
        Assert.Equal([7860], settings.Services.Single(s => s.Name == "workspace").Publish);
        Assert.Equal("https://runner-1.example.com:7822", console.AddressOf(SuiteServices.Gateway));
        Assert.Equal("https://runner-1.example.com:7840", console.AddressOf(SuiteServices.Runner));
        Assert.Null(Read($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\n").Console);
    }

    [Fact]
    public void A_console_on_another_machine_beside_one_on_this_machine_or_a_publish_line_without_its_port_is_refused_naming_the_lines()
    {
        Assert.Contains("`console` names the console at https://console.example.com:7802 and `services.console` (line 3) runs a console on this machine",
            Refusal($"schema: host/1\nservices:\n  console:\n    image: {Digest}\n" + RemoteConsole()));
        Assert.Contains("`services.runner.publish` names 7841, and the console at https://console.example.com:7802 calls the runner at port 7840; add 7840",
            Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\n    publish: [7841]\n" + RemoteConsole()));
        Assert.Contains("`console.suite_root` (line 7) is not sha256: and 64 hex digits",
            Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\nconsole:\n  address: https://c:7802\n  suite_root: sha1:00\n  machine: m1\n"));
        // a section written before the suite had a root pins the console's own certificate, and says how to join again
        Assert.Contains("`console.thumbprint` (line 7) pins the console's own certificate",
            Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\nconsole:\n  address: https://c:7800\n  thumbprint: {Thumbprint}\n  machine: m1\n"));
        Assert.Contains("`console.machine` is missing", Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\nconsole:\n  address: https://c:7802\n  suite_root: {Thumbprint}\n"));
        Assert.Contains("`console.address` (line 6) is 'http://c:7802'", Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\nconsole:\n  address: http://c:7802\n  suite_root: {Thumbprint}\n  machine: m1\n"));
        Assert.Contains("`console.port` (line 9) is not a setting of the host service", Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\n" + RemoteConsole() + "  port: 1\n"));
    }

    [Fact]
    public void The_prefix_names_the_host_s_containers_and_is_dbdatakit_unless_the_file_names_another()
    {
        Assert.Equal("dbdatakit", Read($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\n").Prefix);
        Assert.Equal("ddk2", Read($"schema: host/1\nprefix: ddk2\nservices:\n  runner:\n    image: {Digest}\n").Prefix);
        Assert.Contains("`prefix` (line 2) is 'Ddk-2'; it is 1 to 24 lower-case letters and digits", Refusal($"schema: host/1\nprefix: Ddk-2\nservices:\n  runner:\n    image: {Digest}\n"));
    }

    [Fact]
    public void Join_writes_the_console_into_the_file_once_keeping_every_line_and_refuses_another_console_or_a_console_of_this_machine()
    {
        var folder = Directory.CreateTempSubdirectory("host-settings-").FullName;
        try
        {
            var path = Path.Combine(folder, "host.yaml");
            var text = $"schema: host/1\n# the services\nservices:\n  runner:\n    image: {Digest}\n";
            File.WriteAllText(path, text);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var console = new HostConsole(new Uri("https://console.example.com:7800"), Thumbprint["sha256:".Length..], "m1.example.com");
            HostSettingsFile.WriteConsole(path, console);
            var written = File.ReadAllText(path);
            Assert.StartsWith(text, written);
            Assert.Equal(console, HostSettingsFile.Load(path).Console);
            if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));

            // the same console again changes nothing; another one fails loudly, naming both and the way out
            HostSettingsFile.WriteConsole(path, console);
            Assert.Equal(written, File.ReadAllText(path));
            var other = Assert.Throws<HostSettingsException>(() => HostSettingsFile.WriteConsole(path, console with { Address = new Uri("https://other.example.com:7800") })).Message;
            Assert.Contains("names the console at https://console.example.com:7800", other);
            Assert.Contains("not https://other.example.com:7800", other);
            Assert.Contains("host forget m1.example.com", other);
            Assert.Equal(written, File.ReadAllText(path));

            File.WriteAllText(path, $"schema: host/1\nservices:\n  console:\n    image: {Digest}\n");
            Assert.Contains("`services.console` runs a console on this machine", Assert.Throws<HostSettingsException>(() => HostSettingsFile.WriteConsole(path, console)).Message);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // the settings as the install writes them: the four services of the suite, with the state database the host runs
    private static string Installed(string folders) => $"""
        schema: host/1
        folders: {folders}
        # the machine's services
        services:
          console:
            image: {Digest}
          gateway:
            image: {Digest}
            publish: [7821, 7820, 7822]
          runner:
            image: {Digest}
          workspace:
            image: {Digest}

        # the services' state
        state:
          engine: postgres
          image: {Digest}

        """.Replace("\r\n", "\n");

    private static readonly HostConsole Remote = new(new Uri("https://console.example.com:7800"), Thumbprint["sha256:".Length..], "m2.example.com");

    [Fact]
    public void A_join_on_a_machine_whose_host_started_no_service_writes_the_services_the_token_names_and_the_console()
    {
        var folders = Directory.CreateTempSubdirectory("host-settings-join-").FullName;
        try
        {
            var path = Path.Combine(folders, "host.yaml");
            File.WriteAllText(path, Installed(folders));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Assert.True(HostSettingsFile.TakesServicesFromToken(HostSettingsFile.Load(path)));
            HostSettingsFile.CheckJoin(path, Remote);
            Assert.Equal(Installed(folders), File.ReadAllText(path));

            HostSettingsFile.WriteJoin(path, Remote, [new HostGrant("runner", "eu", ["runner"]), new HostGrant("gateway", null, [])]);

            var written = File.ReadAllText(path);
            Assert.StartsWith($"schema: host/1\nfolders: {folders}\n# the machine's services\nservices:\n  gateway:\n    image: {Digest}\n    publish: [7821, 7820, 7822]\n" +
                $"  runner:\n    image: {Digest}\n    group: eu\n\n# the services' state\nstate:\n  engine: postgres\n  image: {Digest}\n", written);
            var settings = HostSettingsFile.Load(path);
            Assert.Equal(["gateway", "runner"], settings.Services.Select(s => s.Name).Order(StringComparer.Ordinal));
            Assert.Equal("eu", settings.Services.Single(s => s.Name == "runner").Group);
            Assert.Equal(Remote, settings.Console);
            if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
        finally
        {
            Directory.Delete(folders, recursive: true);
        }
    }

    [Fact]
    public void Settings_an_administrator_narrowed_and_a_machine_that_ran_a_service_keep_their_services()
    {
        var folders = Directory.CreateTempSubdirectory("host-settings-join-").FullName;
        try
        {
            var path = Path.Combine(folders, "host.yaml");
            File.WriteAllText(path, $"schema: host/1\nfolders: {folders}\nservices:\n  runner:\n    image: {Digest}\n");
            Assert.False(HostSettingsFile.TakesServicesFromToken(HostSettingsFile.Load(path)));
            File.WriteAllText(path, Installed(folders));
            // a service that has started has its host folder
            Directory.CreateDirectory(Path.Combine(folders, "console"));
            Assert.False(HostSettingsFile.TakesServicesFromToken(HostSettingsFile.Load(path)));
        }
        finally
        {
            Directory.Delete(folders, recursive: true);
        }
    }

    [Fact]
    public void A_host_with_a_join_to_make_serves_no_service_until_the_mark_is_gone()
    {
        var folders = Directory.CreateTempSubdirectory("host-join-pending-").FullName;
        try
        {
            var path = Path.Combine(folders, "host.yaml");
            File.WriteAllText(path, Installed(folders));
            var settings = HostSettingsFile.Load(path);
            Assert.Same(settings, HostJoinPending.Apply(settings));
            File.WriteAllText(HostJoinPending.PathIn(folders), "");
            Assert.Empty(HostJoinPending.Apply(settings).Services);
            Assert.NotNull(HostJoinPending.Apply(settings).State);
            HostJoinPending.Clear(folders);
            HostJoinPending.Clear(folders);
            Assert.False(HostJoinPending.IsPending(settings));
        }
        finally
        {
            Directory.Delete(folders, recursive: true);
        }
    }

    [Fact]
    public void The_state_container_of_a_host_with_no_service_is_on_no_network()
    {
        var body = DockerServiceContainers.StateBody(new StateContainerSpec("dbdatakit-state", Digest, "dbdatakit-state", "/var/lib/postgresql/data", [], "dbdatakit"));
        Assert.Equal("none", (string)body["HostConfig"]!["NetworkMode"]!);
        Assert.Empty(body["NetworkingConfig"]!["EndpointsConfig"]!.AsObject());
    }

    [Fact]
    public void A_file_of_another_schema_or_none_is_refused_naming_both()
    {
        Assert.Equal("host.yaml: the file is `host/2`, and this host reads `host/1`.", Refusal($"schema: host/2\nservices:\n  runner:\n    image: {Digest}\n"));
        Assert.Contains("`schema` is missing", Refusal($"services:\n  runner:\n    image: {Digest}\n"));
    }

    [Fact]
    public void An_image_that_is_not_pinned_by_its_digest_is_refused()
    {
        var message = Refusal("schema: host/1\nservices:\n  runner:\n    image: dbdatakit-runner:dev\n");
        Assert.Contains("`services.runner.image` (line 4) is 'dbdatakit-runner:dev', which is not pinned", message);
        Assert.Contains("docker image inspect", message);
    }

    [Fact]
    public void A_key_a_service_or_a_port_the_host_does_not_take_is_refused_with_its_line()
    {
        Assert.Contains("`privileged` (line 2) is not a setting of the host service",
            Refusal($"schema: host/1\nprivileged: true\nservices:\n  runner:\n    image: {Digest}\n"));
        Assert.Contains("`services.runner.privileged` (line 5) is not a setting of the host service",
            Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\n    privileged: true\n"));
        Assert.Contains("`services.store` (line 3) is not a service; the host runs console, gateway, runner, workspace",
            Refusal($"schema: host/1\nservices:\n  store:\n    image: {Digest}\n"));
        Assert.Contains("names 7800, outside the runner's ports 7840 to 7859",
            Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\n    publish: [7800]\n"));
        Assert.Contains("`services` lists the services this machine runs", Refusal("schema: host/1\n"));
        Assert.Contains("`folders` must be an absolute folder", Refusal($"schema: host/1\nfolders: etc\nservices:\n  runner:\n    image: {Digest}\n"));
    }

    [Fact]
    public void The_state_database_names_the_engine_and_the_server_and_a_login_or_a_password_in_it_is_refused_with_its_line()
    {
        var settings = Read($"""
            schema: host/1
            services:
              runner:
                image: {Digest}
            state:
              engine: postgres
              connection: "Host=db.example.com;Port=5432;Database=dbdatakit"
            """);
        Assert.Equal(new HostStateDatabase(EngineNames.Postgres, "Host=db.example.com;Port=5432;Database=dbdatakit"), settings.State);
        Assert.Null(Read($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\n").State);

        var password = Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\nstate:\n  engine: sqlserver\n  connection: \"Server=db;Database=dbdatakit;Pwd=hunter2\"\n");
        Assert.Contains("`state.connection` (line 7) has a password in it (pwd=...), and a password is never written in the host's settings", password);
        Assert.DoesNotContain("hunter2", password);
        Assert.Contains("dbdatakit:server:state:host", password);
        Assert.Contains("`state.connection` (line 7) names a login (username=...)",
            Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\nstate:\n  engine: postgres\n  connection: \"Host=db;Database=dbdatakit;Username=postgres\"\n"));
        Assert.Contains("`state.engine` (line 6) is 'sqlite'; the services' state is on postgres or sqlserver",
            Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\nstate:\n  engine: sqlite\n  connection: \"Data Source=x\"\n"));
        Assert.Contains("`state.connection` is missing", Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\nstate:\n  engine: postgres\n"));
        Assert.Contains("`state.schemas` (line 8) is not a setting of the host service",
            Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\nstate:\n  engine: postgres\n  connection: \"Host=db\"\n  schemas: x\n"));
    }

    [Fact]
    public void A_state_image_has_the_host_start_a_PostgreSQL_container_that_the_services_reach_as_state()
    {
        var settings = Read($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\nstate:\n  engine: postgres\n  image: postgres@{Digest}\n");
        Assert.Equal(EngineNames.Postgres, settings.State!.Engine);
        Assert.Equal($"postgres@{Digest}", settings.State.Image);
        Assert.Equal("Host=state;Port=5432;Database=dbdatakit", settings.State.Connection);

        Assert.Contains("`state.connection` (line 8) and `state.image` (line 7) are both given",
            Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\nstate:\n  engine: postgres\n  image: postgres@{Digest}\n  connection: \"Host=db\"\n"));
        Assert.Contains("`state.image` (line 7) starts a state container, which the host runs for postgres only",
            Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\nstate:\n  engine: sqlserver\n  image: mssql@{Digest}\n"));
        Assert.Contains("`state.image` (line 7) is 'postgres:17', which is not pinned",
            Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\nstate:\n  engine: postgres\n  image: postgres:17\n"));
    }

    [Fact]
    public void The_networks_join_only_the_pairs_that_call_each_other()
    {
        IReadOnlyCollection<SuiteService> all = SuiteServices.All.ToList();
        Assert.Equal(["p-console-gateway", "p-console-runner", "p-console-workspace"], ServicePairs.NetworksOf("p", SuiteServices.Console, all));
        Assert.Equal(["p-console-gateway", "p-gateway-runner"], ServicePairs.NetworksOf("p", SuiteServices.Gateway, all));
        Assert.Equal(["p-console-runner", "p-gateway-runner"], ServicePairs.NetworksOf("p", SuiteServices.Runner, all));
        Assert.Equal(["p-console-workspace"], ServicePairs.NetworksOf("p", SuiteServices.Workspace, all));
        // a service with no partner on the machine gets a network of its own
        Assert.Equal(["p-workspace"], ServicePairs.NetworksOf("p", SuiteServices.Workspace, [SuiteServices.Workspace, SuiteServices.Runner]));
    }

    [Fact]
    public void The_gateway_network_takes_the_egress_image_and_a_service_s_outbound_line_is_refused_naming_where_the_list_is()
    {
        var settings = Read($"""
            schema: host/1
            network: gateway
            egress: ghcr.io/example/dbdatakit-egress@{Digest}
            services:
              runner:
                image: {Digest}
            """);
        Assert.Equal(HostNetwork.Gateway, settings.Network);
        Assert.Equal($"ghcr.io/example/dbdatakit-egress@{Digest}", settings.Egress);

        var refusal = Refusal($"schema: host/1\nnetwork: gateway\negress: ghcr.io/example/dbdatakit-egress@{Digest}\nservices:\n  runner:\n    image: {Digest}\n    outbound:\n      - https://api.example.com\n");
        Assert.Contains("host.yaml: `services.runner.outbound` (line 7) is not a setting of the host service", refusal);
    }

    [Fact]
    public void The_relay_is_the_default_and_the_egress_image_is_read_with_it_but_not_used()
    {
        var settings = Read($"schema: host/1\negress: ghcr.io/example/dbdatakit-egress@{Digest}\nservices:\n  runner:\n    image: {Digest}\n");
        Assert.Equal(HostNetwork.Relay, settings.Network);
        Assert.Equal($"ghcr.io/example/dbdatakit-egress@{Digest}", settings.Egress);
    }

    [Fact]
    public void The_network_settings_are_refused_naming_the_file_the_line_and_what_to_write()
    {
        Assert.Contains("host.yaml: `network` (line 2) is 'nat'; it is relay or gateway.",
            Refusal($"schema: host/1\nnetwork: nat\nservices:\n  runner:\n    image: {Digest}\n"));
        Assert.Contains("host.yaml: `network` is gateway, which needs `egress`",
            Refusal($"schema: host/1\nnetwork: gateway\nservices:\n  runner:\n    image: {Digest}\n"));
        Assert.Contains("`egress` (line 3) is 'dbdatakit-egress:dev', which is not pinned",
            Refusal($"schema: host/1\nnetwork: gateway\negress: dbdatakit-egress:dev\nservices:\n  runner:\n    image: {Digest}\n"));
        // a list in the host's settings is refused with either network, as any setting the host does not have: the list is the service's own, which the console gives the host
        Assert.Contains("`services.runner.outbound` (line 5) is not a setting of the host service",
            Refusal($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\n    outbound:\n      - https://api.example.com\n"));
    }

    [Fact]
    public void The_front_names_each_name_it_answers_on_with_its_certificate_and_a_wrong_entry_is_refused_naming_the_line()
    {
        Assert.Empty(Read($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\n").Front);
        var settings = Read($"""
            schema: host/1
            front:
              - name: Suite.Example.com
                certificate: CN=suite.example.com
              - name: build-1.example.com
                certificate: 0A0E20D12B84B081FB737FDDB92D8D205EDCE9AC
            services:
              gateway:
                image: {Digest}
            """);
        Assert.Equal([new HostFrontName("suite.example.com", "CN=suite.example.com"), new HostFrontName("build-1.example.com", "0A0E20D12B84B081FB737FDDB92D8D205EDCE9AC")], settings.Front);

        Assert.Contains("`front` (line 2) must be a list of the names the front answers on",
            Refusal($"schema: host/1\nfront: suite.example.com\nservices:\n  runner:\n    image: {Digest}\n"));
        Assert.Contains("`front.certificate` is missing in the entry at line 3",
            Refusal($"schema: host/1\nfront:\n  - name: suite.example.com\nservices:\n  runner:\n    image: {Digest}\n"));
        Assert.Contains("`front.name` (line 3) is '10.0.0.5', which is not a DNS name",
            Refusal($"schema: host/1\nfront:\n  - name: 10.0.0.5\n    certificate: CN=x\nservices:\n  runner:\n    image: {Digest}\n"));
        Assert.Contains("`front.certificate` (line 4) is 'suite.pfx'; name the certificate of the machine's store by its thumbprint",
            Refusal($"schema: host/1\nfront:\n  - name: suite.example.com\n    certificate: suite.pfx\nservices:\n  runner:\n    image: {Digest}\n"));
        Assert.Contains("`front` names SUITE.example.com twice (line 4)",
            Refusal($"schema: host/1\nfront:\n  - {{ name: suite.example.com, certificate: CN=a }}\n  - name: SUITE.example.com\n    certificate: CN=b\nservices:\n  runner:\n    image: {Digest}\n"));
        Assert.Contains("`front.port` (line 5) is not a setting of the host service",
            Refusal($"schema: host/1\nfront:\n  - name: suite.example.com\n    certificate: CN=a\n    port: 443\nservices:\n  runner:\n    image: {Digest}\n"));
    }

    [Fact]
    public void On_the_VM_the_Windows_host_takes_its_folders_and_front_only_and_refuses_the_inner_host_s_settings_naming_the_line()
    {
        var settings = Read("schema: host/1\nplatform: vm\nfront:\n  - name: suite.example.com\n    certificate: CN=suite.example.com\n");
        Assert.True(settings.OnVm);
        Assert.Equal(HostSettingsFile.WindowsDefaultFolders, settings.Folders);
        Assert.Empty(settings.Services);
        Assert.Equal([new HostFrontName("suite.example.com", "CN=suite.example.com")], settings.Front);

        settings = Read("schema: host/1\nplatform: vm\nfolders: D:\\DbDataKit\nwatch_seconds: 10\n");
        Assert.Equal(@"D:\DbDataKit", settings.Folders);
        Assert.Equal(10, settings.WatchSeconds);

        Assert.Contains("`services` (line 3) is a setting of the host in the VM, and `platform` is vm",
            Refusal($"schema: host/1\nplatform: vm\nservices:\n  runner:\n    image: {Digest}\n"));
        Assert.Contains("`folders` must be an absolute folder of this Windows machine; leave it out for the host's own settings folder",
            Refusal("schema: host/1\nplatform: vm\nfolders: /etc/dbdatakit\n"));
    }
}
