using Json.Schema;
using DbDataKit.Cli;
using DbDataGateway.Server.Hosting;

namespace DbDataGateway.Tests.Hosting;

/// <summary>The command line is <c>dbdatakit-gateway &lt;noun&gt; &lt;verb&gt;</c> (plan 13, C04): no default command, and the old forms are gone, not aliased.</summary>
public sealed class CliGrammarTests
{
    private static async Task<(int Exit, string Out, string Error)> Run(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = await Cli.RunAsync(args, new CliContext(output, error, TextReader.Null));
        return (exit, output.ToString().Replace("\r\n", "\n"), error.ToString().Replace("\r\n", "\n"));
    }

    [Fact]
    public async Task Ui_mcp_is_refused_with_the_way_to_connect_an_agent_to_the_gateways_mcp_endpoint()
    {
        var removed = await Run("ui", "mcp");

        Assert.Equal(CliExit.Usage, removed.Exit);
        Assert.Equal($"dbdatakit-gateway: {RemovedCommands.UiMcp}\n", removed.Error);
        Assert.Contains("/mcp", removed.Error);
        Assert.Contains("registered MCP client", removed.Error);
        Assert.Contains("is not a command", (await Run("nonsense", "mcp")).Error);
    }

    [Fact]
    public async Task The_help_lists_the_nouns()
    {
        var result = await Run("help");

        Assert.Equal(0, result.Exit);
        Assert.Equal("""
            Usage: dbdatakit-gateway <noun> <verb> [options]

            Commands:
              server     The long-running process
              pair       Join the console that printed this command: writes the join request into the data folder and restarts the service, which joins at its start
              cert       The server's TLS certificate
              secret     The encrypted secret store, secret references and protected values
              identity   The identity home this gateway serves: register consoles and apps, invite people, give them roles
              access     The access rules: why a person can or cannot see something, the values no rule covers, and the key of the hash mask
              apps       The apps host this gateway serves: its apps, instances and navigation sets
              views      The dashboards and reports this gateway's group serves: publish a document, list what is served
              export     The PDF export component: install it from the release (the pinned Chromium, the bundled fonts, the print page) and show its state
              config     The server's own configuration
              state      The state database: where it is, whether it works, and the rights it needs
              group-key  The key the group protects what it keeps in its shared state with
              query      A client for smoke-testing a running gateway
              semantic   A served semantic model: what it offers, a query on it, what a query would run, the values of an attribute
              lineage    What feeds what: the lineage graph, the impact of a change, the provenance of a result
              health     Is a running gateway answering

            Run 'dbdatakit-gateway <noun> help' for the verbs of one.
            Add --format json to any command for a JSON document instead of text.

            """.Replace("\r\n", "\n"), result.Out);
    }

    [Fact]
    public async Task The_removed_service_verbs_are_refused_naming_the_host_service()
    {
        foreach (var verb in new[] { "install", "uninstall", "status", "unit" })
        {
            var refused = await Run("service", verb);
            Assert.Equal(CliExit.Usage, refused.Exit);
            Assert.Equal($"dbdatakit-gateway: {DbDataKit.Hosting.Cli.ContainerServiceCommands.Service.Refusal}\n", refused.Error);
        }
        Assert.Contains("dbdatakit service install", DbDataKit.Hosting.Cli.ContainerServiceCommands.Service.Refusal);
        Assert.DoesNotContain((await Run("help")).Out.Split('\n'), line => line.StartsWith("  service ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_state_verbs_read_the_gateways_state_and_create_nothing()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ddk-gateway-state-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            TestGateway.WriteState(directory);
            var before = await Run("state", "show", "--repo", directory);
            Assert.Equal(0, before.Exit);
            Assert.Matches("not created yet|not registered", before.Out);   // the database is there (the test made it) or not reached yet; either way it holds nothing
            Assert.Contains("serving", before.Out);   // the gateway's own module
            Assert.Equal(0L, TestFolderStates.For(directory).Tables("%"));

            TestGateway.StateOf(directory).OpenConnection().Dispose();
            var tested = await Run("state", "test", "--repo", directory);
            Assert.Equal(0, tested.Exit);
            Assert.Contains("nothing is pending", tested.Out);

            var grants = await Run("state", "grants", "--login", "svc", "--repo", directory);
            if (TestFolderStates.For(directory).IsServer)
            {
                Assert.Equal(0, grants.Exit);
                Assert.Contains("svc", grants.Out);   // what the login needs on the database the gateway names
            }
            else
            {
                Assert.Equal(CliExit.Usage, grants.Exit);   // SQLite: nothing to grant
            }
        }
        finally { try { Directory.Delete(directory, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task With_no_arguments_it_prints_the_help_and_does_not_run_the_server()
    {
        var result = await Run();

        Assert.Equal(CliExit.Usage, result.Exit);
        Assert.Contains("Usage: dbdatakit-gateway <noun> <verb>", result.Out);
    }

    [Theory]
    [InlineData("run")]
    [InlineData("hash-password")]
    [InlineData("protect-secret")]
    [InlineData("install")]
    [InlineData("uninstall")]
    [InlineData("--healthcheck")]
    [InlineData("--Gateway:FlightSql:Listen=https://127.0.0.1:9000")]
    public async Task The_old_forms_are_not_commands(string old)
    {
        var result = await Run(old);

        Assert.Equal(CliExit.Usage, result.Exit);
        Assert.Contains("is not a command", result.Error);
    }

    [Fact]
    public async Task The_server_noun_has_run_the_pairing_verbs_and_id_and_the_secret_noun_has_protect_and_no_password_hash()
    {
        var router = Cli.Router();

        Assert.Equal(["run", "pair", "clients", "unpair", "id"], router.Nouns.Single(n => n.Name == "server").Verbs.Select(v => v.Name));
        Assert.DoesNotContain("hash", router.Nouns.Single(n => n.Name == "secret").Verbs.Select(v => v.Name));   // Gateway has no users of its own to hash a password for (P13)
        Assert.Contains("protect", router.Nouns.Single(n => n.Name == "secret").Verbs.Select(v => v.Name));
        Assert.Equal(["run"], router.Nouns.Single(n => n.Name == "query").Verbs.Select(v => v.Name));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Secret_hash_is_gone_with_the_users_it_made_hashes_for_and_a_password_given_to_it_is_not_echoed()
    {
        var result = await Run("secret", "hash", "hunter2");

        Assert.NotEqual(CliExit.Ok, result.Exit);
        Assert.DoesNotContain("hunter2", result.Error + result.Out);
    }

    [Fact]
    public async Task Query_run_without_its_options_prints_the_usage_with_the_new_name()
    {
        var result = await Run("query", "run");

        Assert.Equal(CliExit.Usage, result.Exit);
        Assert.Contains("dbdatakit-gateway query run --user", result.Error);
        Assert.DoesNotContain("--password", result.Error);
    }

    [Fact]
    public async Task Query_run_refuses_a_password_in_its_arguments_without_printing_it()
    {
        var result = await Run("query", "run", "--user", "me", "--password", "hunter2", "--sql", "SELECT 1");

        Assert.Equal(CliExit.Usage, result.Exit);
        Assert.Contains("does not take --password", result.Error);
        Assert.Contains("asked for without echo", result.Error);
        Assert.DoesNotContain("hunter2", result.Error + result.Out);
    }

    [Fact]
    public async Task Health_check_refuses_a_bad_address()
    {
        var result = await Run("health", "check", "--url", "ftp://x");

        Assert.Equal(CliExit.Usage, result.Exit);
    }

    // ---- the JSON form (plan 13, C05) ----

    private static string SchemaPath() => Path.Combine(Support.WorkerBuild.RepositoryRoot(), "schemas", "output.schema.json");

    [Fact]
    public void The_checked_in_output_schema_is_current()
    {
        string actual = Cli.Router().OutputSchema().Replace("\r\n", "\n");
        if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1") File.WriteAllText(SchemaPath(), actual);

        Assert.Equal(File.ReadAllText(SchemaPath()).Replace("\r\n", "\n"), actual);
    }

    [Fact]
    public void Every_command_the_help_lists_has_a_schema_for_its_data()
    {
        var router = Cli.Router();
        using var schema = System.Text.Json.JsonDocument.Parse(router.OutputSchema());
        var defs = schema.RootElement.GetProperty("$defs").EnumerateObject().Select(p => p.Name).ToHashSet();

        Assert.NotEmpty(router.Specs());
        Assert.All(router.Specs(), spec => Assert.Contains("data_" + spec.Id, defs));
    }

    [Fact]
    public async Task A_verb_on_a_gateway_whose_state_engine_is_not_named_is_refused_naming_the_setting()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ddk-gateway-nostate-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var refused = await Run("identity", "service-account-add", "--name", "svc", "--repo", directory);

            Assert.Equal(CliExit.Failure, refused.Exit);
            Assert.Contains("No state engine is named for the Gateway", refused.Error);
            Assert.Contains("DBDATAKIT_STATE_GATEWAY_ENGINE", refused.Error);
            Assert.DoesNotContain("   at ", refused.Error);   // the refusal, not a stack trace
        }
        finally { try { Directory.Delete(directory, true); } catch (IOException) { } }
    }

    [Theory]
    [InlineData("health", "check", "--url", "ftp://x")]
    [InlineData("identity", "token-create")]
    [InlineData("bogus")]
    [InlineData("query", "run")]
    public async Task A_command_that_fails_still_writes_one_document_that_satisfies_the_schema(params string[] args)
    {
        var originalError = Console.Error;
        using var captured = new StringWriter();
        Console.SetError(captured);
        try
        {
            var result = await Run([.. args, "--format", "json"]);

            using var document = System.Text.Json.JsonDocument.Parse(result.Out);
            var schema = Json.Schema.JsonSchema.FromText(Cli.Router().OutputSchema());
            Assert.NotEqual(0, result.Exit);
            Assert.Equal(result.Exit, document.RootElement.GetProperty("exit_code").GetInt32());
            Assert.True(schema.Evaluate(document.RootElement, new Json.Schema.EvaluationOptions { OutputFormat = Json.Schema.OutputFormat.List }).IsValid, result.Out);
            Assert.DoesNotContain("hunter2", result.Out);
        }
        finally { Console.SetError(originalError); }
    }
}

