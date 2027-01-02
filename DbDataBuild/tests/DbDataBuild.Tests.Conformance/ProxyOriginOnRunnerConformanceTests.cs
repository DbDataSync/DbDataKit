using DbDataBuild.Cli;
using DbDataKit.Build.Commands.Runner;
using DbDataKit.Build.Execution;
using DbDataKit.Build.Runner;
using DbDataKit.Connections;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Jobs.Testing;
using Xunit;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataBuild.Tests.Conformance;

/// <summary>
/// (A part of the apply group.) A copy from a source behind the ODBC proxy: the runtime's <c>refresh</c> task, run through the DbDataKit.Jobs run simulator, asks its Runner for the connection and reads the copy's rows over it into
/// PostgreSQL. A DuckDB file stands in for the data source and the simulator's slot opener for the Runner.
/// </summary>
public partial class ApplyConformanceTests
{
    [SkippableFact]
    public async Task A_refresh_on_the_runner_copies_the_rows_of_a_source_behind_the_odbc_proxy_over_the_connection_the_runner_opens()
    {
        var engine = EngineEnv.Require(EngineNames.Postgres);
        await engine.StartAsync();
        var dir = Path.Combine(Path.GetTempPath(), "ddb-proxy-copy-" + Guid.NewGuid().ToString("N")[..10]);
        var file = dir + ".duckdb";
        try
        {
            var source = new ConnectionDefinition { Name = "sales", Engine = EngineNames.DuckDb, Access = AccessMode.Readwrite, Address = new AddressSpec { Database = file } };
            await using (var seed = await DbDataKit.Connectors.DatabaseConnector.OpenAsync(new ConnectionContext { Definition = source }))
            {
                await seed.ExecuteAsync(new DatabaseCommand("CREATE SCHEMA src"));
                await seed.ExecuteAsync(new DatabaseCommand("CREATE TABLE src.events (id BIGINT NOT NULL, day DATE NOT NULL, v VARCHAR)"));
                await seed.ExecuteAsync(new DatabaseCommand("INSERT INTO src.events VALUES (1, '2026-03-01', 'a'), (2, '2026-03-02', 'b'), (3, '2026-03-03', 'c')"));
            }

            var opened = new List<FakeProxy>();
            async Task<IDatabaseConnection> Open(string slot, CancellationToken ct)
            {
                Assert.Equal("sales", slot);
                var proxy = new FakeProxy(await DbDataKit.Connectors.DatabaseConnector.OpenAsync(new ConnectionContext { Definition = new ConnectionDefinition { Name = "sales", Engine = EngineNames.DuckDb, Access = AccessMode.Readonly, Address = new AddressSpec { Database = file } } }, cancellationToken: ct));
                lock (opened) opened.Add(proxy);
                return proxy;
            }

            void Write(string rel, string text)
            {
                var path = Path.Combine(dir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                TestFiles.WriteAllText(path, text);
            }
            const string Columns = "columns:\n  - {name: id, type: BIGINT, nullable: false}\n  - {name: day, type: DATE, nullable: false}\n  - {name: v, type: VARCHAR}\n";
            Write("dbdatabuild.yml", "defaults: {connections: [postgres]}\ntracking: { connection: postgres }\nrefresh:\n  plans:\n    hourly: { on_failure: continue }\n"
                + "string_semantics:\n  case: sensitive\n  trailing_space: significant\n  collations:\n    default: { duckdb: NFC, postgres: C }\n");
            Write("connections/sales.yaml", "schema: connection/2\nname: sales\nengine: odbc\ndialect: duckdb\naccess: readonly\nodbc_proxy: { proxy: winsrv01, source: sales }\n");
            Write("models/src/events.yml", $"name: src.events\nkind: mapped\nconnections=: [sales]\ngrain: [id]\n{Columns}");
            Write("models/dst/events.yml", "name: dst.events\nkind: {copy: {from: src.events, unique_key: [id], watermark: {column: day, lookback: 1 days}}}\nrefresh: { hourly: default }\n");

            Func<string, string?> env = v => v == LoginSettings.VariableName(EngineNames.Postgres, Login.Read) || v == LoginSettings.VariableName(EngineNames.Postgres, Login.Write) ? engine.ConnectionString : null;
            void Cli(params string[] args)
            {
                var o = new StringWriter(); var e = new StringWriter();
                var exit = CliApp.Run([.. args, "--project", dir], o, e, environment: env);
                Assert.True(exit == 0, o.ToString() + e);
            }
            Task<List<string>> Rows() => engine.RowsAsync("SELECT CAST(id AS VARCHAR(10)) || ':' || v FROM dst.events ORDER BY id");

            Cli("connection", "init", "postgres", "--apply");
            Cli("project", "compile");
            var plans = new StringWriter();
            Assert.Equal(0, CliApp.Run(["connection", "deploy", "postgres", "--write-plan", "--project", dir], plans, new StringWriter(), environment: env));
            var planFile = Path.Combine(dir, System.Text.RegularExpressions.Regex.Match(plans.ToString(), @"plan:\s+(\S+\.plan\.yml)").Groups[1].Value);
            using (ProxySources.Use(Open)) Cli("connection", "deploy", "--apply-plan", planFile);

            await using (var more = await DbDataKit.Connectors.DatabaseConnector.OpenAsync(new ConnectionContext { Definition = source }))
                await more.ExecuteAsync(new DatabaseCommand("INSERT INTO src.events VALUES (4, '2026-03-05', 'd')"));
            opened.Clear();

            using var task = new TaskEnvironment(dir, EngineNames.Postgres, engine.ConnectionString, null);
            using var simulator = new RunSimulator<RefreshJob>(new RefreshInput("postgres", "hourly"), slots: async (slot, _, ct) => await Open(slot, ct), package: "sales", channel: "prod");
            var attempt = await simulator.RunAsync();

            Assert.True(attempt.Outcome == DbDataKit.Monitoring.RunOutcome.Succeeded, attempt.Result?.End.Failure?.Message ?? attempt.Outcome.ToString());
            Assert.Equal(["1:a", "2:b", "3:c", "4:d"], await Rows());
            var reads = opened.SelectMany(p => p.Statements).Where(s => s.Text.Contains("events", StringComparison.Ordinal)).ToList();
            Assert.Contains(reads, s => s.Parameters is { Count: > 0 } && s.Parameters.Keys.All(name => s.Text.Contains("@" + name, StringComparison.Ordinal)));
        }
        finally
        {
            await engine.DisposeAsync();
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            File.Delete(file);
        }
    }
}
