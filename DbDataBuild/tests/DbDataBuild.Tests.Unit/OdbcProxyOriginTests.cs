using DbDataBuild.Cli;
using DbDataKit.Build.Core;
using DbDataKit.Build.Execution;
using DbDataKit.Build.Models;
using DbDataKit.Build.Runner;
using DbDataKit.Jobs.Testing;
using DbDataKit.Connections;
using DbDataKit.Connections.Api.Database;
using static DbDataBuild.Tests.Unit.TestSupport;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataBuild.Tests.Unit;

/// <summary>
/// A source behind the ODBC proxy (a connection file with an <c>odbc_proxy</c> section): a Runner task opens it for Build, which reads its rows and catalog through the database connection API. A DuckDB file stands in for
/// the data source, and a function that opens it stands in for the Runner.
/// </summary>
public class OdbcProxyOriginTests : IAsyncLifetime
{
    private const string Sales = "schema: connection/2\nname: sales\nengine: odbc\ndialect: duckdb\naccess: readonly\nodbc_proxy: { proxy: winsrv01, source: sales }\n";
    private readonly string dir = NewProjectDir();
    private readonly string file = Path.Combine(Path.GetTempPath(), "ddb-proxy-" + Guid.NewGuid().ToString("N")[..10] + ".duckdb");
    private readonly List<string> _opened = [];

    public async Task InitializeAsync()
    {
        await using var seed = await DbDataKit.Connectors.DatabaseConnector.OpenAsync(Source(AccessMode.Readwrite));
        await seed.ExecuteAsync(new DatabaseCommand("CREATE SCHEMA src"));
        await seed.ExecuteAsync(new DatabaseCommand("CREATE TABLE src.orders (id INTEGER PRIMARY KEY, customer VARCHAR NOT NULL, day DATE, amount DECIMAL(10,2))"));
        await seed.ExecuteAsync(new DatabaseCommand("INSERT INTO src.orders VALUES (1, 'Ada', '2026-03-01', 12.50), (2, 'Grace', '2026-03-02', 7.25), (3, 'Edsger', '2026-03-03', NULL)"));

        Write("dbdatabuild.yml", "defaults: {connections: [sqlserver]}\ntracking: { connection: sqlserver }\n");
        Write("connections/sales.yaml", Sales);
    }

    public Task DisposeAsync()
    {
        foreach (var path in new[] { dir }) try { Directory.Delete(path, true); } catch (IOException) { }
        try { File.Delete(file); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private void Write(string rel, string text)
    {
        var p = Path.Combine(dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        TestFiles.WriteAllText(p, text);
    }

    private ConnectionContext Source(AccessMode access) => new() { Definition = new ConnectionDefinition { Name = "sales", Engine = EngineNames.DuckDb, Access = access, Address = new AddressSpec { Database = file } } };

    /// <summary>What a Runner does for the slot: it opens the connection itself and hands the task the open connection.</summary>
    private async Task<IDatabaseConnection> Runner(string slot, CancellationToken ct)
    {
        _opened.Add(slot);
        return new FakeProxy(await DbDataKit.Connectors.DatabaseConnector.OpenAsync(Source(AccessMode.Readonly), cancellationToken: ct));
    }

    private ProjectConfig Config()
    {
        var diagnostics = new List<Diagnostic>();
        var config = ProjectConfigLoader.LoadFromProject(dir, diagnostics);
        Assert.DoesNotContain(diagnostics, d => d.Severity == Severity.Error);
        return config;
    }

    private static string? NoVariable(string name) => null;

    [Fact]
    public void A_connection_file_with_an_odbc_proxy_section_is_a_read_only_odbc_origin_that_takes_parameters_by_name()
    {
        var connection = Config().Connections["sales"];
        Assert.Equal((EngineNames.Odbc, "winsrv01", "sales", true), (connection.Engine, connection.OdbcProxy?.Proxy, connection.OdbcProxy?.Source, connection.ReadOnly));
        Assert.Equal(ParameterStyle.NamedAt, Config().DialectOf("sales").Parameters);
    }

    [Theory]
    [InlineData("schema: connection/2\nname: sales\nengine: odbc\nodbc_proxy: { proxy: winsrv01, source: sales }\n", "`access` must be `readonly`")]
    [InlineData("schema: connection/2\nname: sales\nengine: postgres\naccess: readonly\nodbc_proxy: { proxy: winsrv01, source: sales }\n", "reads data sources through ODBC drivers")]
    public void A_proxy_connection_must_be_a_read_only_odbc_one(string text, string said)
    {
        Write("connections/sales.yaml", text);
        var diagnostics = new List<Diagnostic>();
        ProjectConfigLoader.LoadFromProject(dir, diagnostics);
        Assert.Contains(diagnostics, d => d.Found.Contains(said, StringComparison.Ordinal));
    }

    [Fact]
    public void Outside_a_runner_task_opening_it_fails_naming_the_connection_even_with_a_login_variable()
    {
        var (login, problem) = LoginSettings.FromEnvironment(Config().Connections["sales"], Login.Read, _ => "Driver={anything}");
        Assert.Null(login);
        Assert.Equal("The connection `sales` is read through the ODBC proxy, which holds the source's address and login, so it is opened only in a Runner task: publish the project and run the task there.", problem!.Found);

        var o = new StringWriter(); var e = new StringWriter();
        var exit = CliApp.Run(["connection", "inspect", "sales", "--project", dir], o, e, environment: NoVariable);
        Assert.NotEqual(0, exit);
        Assert.Contains("read login    none: The connection `sales` is read through the ODBC proxy", o.ToString());
        Assert.Empty(_opened);
    }

    [Fact]
    public async Task In_a_runner_task_the_rows_are_read_through_the_connection_the_runner_opens_with_parameters_by_name()
    {
        using var runner = ProxySources.Use(Runner);
        var (login, problem) = LoginSettings.FromEnvironment(Config().Connections["sales"], Login.Read, NoVariable);
        Assert.Null(problem);
        Assert.Equal("ODBC through the ODBC proxy (the Runner's connection)", login!.Describe());

        await using var read = await ReadSession.OpenAsync(login);
        var found = new List<string>();
        await using (var rows = await read.OpenStreamAsync("SELECT id, customer FROM src.orders WHERE day >= @watermark ORDER BY id", [new GateParameter("watermark", System.Data.DbType.Date, new DateTime(2026, 3, 2))]))
            await foreach (var row in rows.ReadAsync()) found.Add($"{row[0]}|{row[1]}");

        Assert.Equal(["2|Grace", "3|Edsger"], found);
        Assert.Equal(["sales"], _opened);
        Assert.Equal(["id", "customer", "amount"], (await read.DescribeAsync("SELECT id, customer, amount FROM src.orders", EngineNames.Odbc))!.Select(c => c.Name));
    }

    [Fact]
    public void A_channel_that_binds_the_slot_to_a_connection_with_a_login_of_its_own_is_read_with_that_login()
    {
        using var runner = ProxySources.Use(Runner);
        var (login, _) = LoginSettings.FromEnvironment(Config().Connections["sales"], Login.Read, _ => "Driver={local}");
        Assert.Equal("DBDATAKIT_BUILD_SALES_READ", login!.Variable);
    }

    [Fact]
    public void Project_import_reads_the_tables_of_the_source_from_the_proxys_catalog()
    {
        using var runner = ProxySources.Use(Runner);
        var o = new StringWriter(); var e = new StringWriter();
        var exit = CliApp.Run(["project", "import", "sales", "src.*", "--write", "--project", dir], o, e, environment: NoVariable);

        Assert.True(exit == 0, o.ToString() + e);
        var model = File.ReadAllText(Path.Combine(dir, "models", "src", "orders.yml"));
        Assert.Contains("grain:", model);
        Assert.Contains("BIGINT", model.Replace("INTEGER", "BIGINT", StringComparison.Ordinal));
        Assert.Contains("DECIMAL(10, 2)", model);
        Assert.Contains("the ODBC proxy's catalog does not say them", o.ToString() + e);
    }

    [Fact]
    public void Project_model_update_compares_a_mapped_model_with_the_proxys_catalog()
    {
        using var runner = ProxySources.Use(Runner);
        Cli("project", "import", "sales", "src.orders", "--write");
        var (exit, said) = Cli("project", "model", "update", "--check");
        Assert.True(exit == 0, said);

        Execute("ALTER TABLE src.orders ADD COLUMN channel VARCHAR");
        (exit, said) = Cli("project", "model", "update", "--check");
        Assert.NotEqual(0, exit);
        Assert.Contains("channel", said);

        (exit, said) = Cli("project", "model", "update", "--write");
        Assert.True(exit == 0, said);
        Assert.Contains("channel", File.ReadAllText(Path.Combine(dir, "models", "src", "orders.yml")));
    }

    [Fact]
    public void Outside_a_runner_task_project_model_update_says_why_the_connection_was_not_read()
    {
        using (ProxySources.Use(Runner)) Cli("project", "import", "sales", "src.orders", "--write");
        _opened.Clear();
        var (_, said) = Cli("project", "model", "update", "--write");
        Assert.Contains("The connection `sales` is read through the ODBC proxy", said);
        Assert.Empty(_opened);
    }

    [Fact]
    public async Task The_inspect_task_of_a_runner_asks_its_runner_for_the_connection()
    {
        var before = Environment.GetEnvironmentVariable(RefreshJob.PackageDirectoryVariable);
        Environment.SetEnvironmentVariable(RefreshJob.PackageDirectoryVariable, dir);
        try
        {
            using var simulator = new RunSimulator<InspectViewJob>(new InspectViewInput("sales"), slots: async (slot, _, ct) => await Runner(slot, ct), package: "sales", channel: "prod");
            var attempt = await simulator.RunAsync();

            Assert.True(attempt.Outcome == DbDataKit.Monitoring.RunOutcome.Succeeded, attempt.Result?.End.Failure?.Message ?? attempt.Outcome.ToString());
            Assert.NotEmpty(_opened);
            Assert.All(_opened, slot => Assert.Equal("sales", slot));
        }
        finally { Environment.SetEnvironmentVariable(RefreshJob.PackageDirectoryVariable, before); }
    }

    private (int Exit, string Said) Cli(params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var exit = CliApp.Run([.. args, "--project", dir], o, e, environment: NoVariable);
        return (exit, o.ToString() + e);
    }

    private void Execute(string sql)
    {
        var connection = DbDataKit.Connectors.DatabaseConnector.OpenAsync(Source(AccessMode.Readwrite)).GetAwaiter().GetResult();
        try { connection.ExecuteAsync(new DatabaseCommand(sql)).GetAwaiter().GetResult(); }
        finally { connection.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
