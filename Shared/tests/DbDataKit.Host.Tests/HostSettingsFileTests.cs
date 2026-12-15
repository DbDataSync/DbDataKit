using DbDataKit.Config.Yaml;
using DbDataKit.Hosting.Startup;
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
        Assert.Equal([7800], settings.Services[0].Publish);
        Assert.Equal([7821, 7820], settings.Services[1].Publish);
        Assert.Empty(settings.Services[2].Publish);
        Assert.Equal(SuiteServices.Runner, settings.Services[2].Service);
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
    public void A_Gateway_with_no_publish_line_publishes_Flight_SQL_and_never_its_management_port()
    {
        // the Gateway's image listens on its management port (7822) on the container's addresses for the console's network; the machine's
        // addresses reach it only when the administrator names 7822 under publish
        var settings = Read($"schema: host/1\nservices:\n  gateway:\n    image: {Digest}\n");
        Assert.Equal([7821], settings.Services.Single().Publish);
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
        Assert.Contains("`network` (line 2) is not a setting of the host service",
            Refusal($"schema: host/1\nnetwork: host\nservices:\n  runner:\n    image: {Digest}\n"));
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
}
