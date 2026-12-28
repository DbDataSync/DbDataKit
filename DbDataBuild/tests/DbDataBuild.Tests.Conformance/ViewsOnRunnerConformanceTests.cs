using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataBuild.Cli;
using DbDataKit.Build.Core;
using DbDataKit.Build.Execution;
using DbDataKit.Build.Runner;
using DbDataKit.Monitoring;
using DbDataKit.Jobs.Testing;
using Xunit;
using DbDataKit.Build.Commands;
using DbDataKit.Build.Commands.Runner;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataBuild.Tests.Conformance;

/// <summary>
/// (A part of the apply group.) Plan 33 SC20p on real engines: the database-facing views as the read-only manual tasks of the refresh package, run through the DbDataKit.Jobs library's run simulator in this process (the real task entry and the real command;
/// the runner's slots are the process environment): the status of a connection, compare and the project's tests each record the command's document as the step <c>view-result</c>, which the Workspace's Runs tab reads; a finding is the
/// document's, not a failure; nothing is written to the target.
/// </summary>
public partial class ApplyConformanceTests
{
    private static JsonObject ViewResult<TJob>(RunSimulator<TJob> simulator) where TJob : DbDataKit.Jobs.RunnerJobBase, new()
    {
        var step = Assert.Single(simulator.StoredSteps(), s => s.Name == BuildViews.StepName);
        return (JsonObject)JsonNode.Parse(step.ResultJson!)!;
    }

    [SkippableTheory, MemberData(nameof(Engines))]
    public async Task The_status_of_a_connection_compare_and_the_projects_tests_run_as_read_only_tasks_and_record_their_documents(string name)
    {
        var run = await SetUp(name);
        await using var engine = run.Engine;
        try
        {
            Ok(run.Cli("connection", "init", "--apply"), "init");
            Ok(run.Cli("project", "compile"), "compile");
            var plan = run.Cli("connection", "deploy", "--write-plan");
            Ok(plan, "plan");
            Ok(run.Cli("connection", "deploy", "--apply-plan", run.PlanFile(plan.Out)), "apply");
            var tracking = run.Q("dbdatabuild") + "." + run.Q("migration_log");
            var before = await CountAsync(run, tracking);

            using var env = new TaskEnvironment(run.Dir, name, engine.ConnectionString, Person);

            using (var status = new RunSimulator<StatusViewJob>(new StatusViewInput(name), package: "sales", channel: "prod"))
            {
                var attempt = await status.RunAsync();
                Assert.True(attempt.Outcome == RunOutcome.Succeeded, attempt.Result?.End.Failure?.Message ?? attempt.Outcome.ToString());
                var result = ViewResult(status);
                Assert.Equal("status", (string)result["view"]!);
                Assert.NotNull(result["document"]);
                Assert.Null(result["truncated"]);
            }

            // a copy made outside the tool, compared with the model's table
            await engine.ExecAsync(name == EngineNames.SqlServer ? "SELECT * INTO marts.fct_orders_copy FROM marts.fct_orders" : "CREATE TABLE marts.fct_orders_copy AS SELECT * FROM marts.fct_orders");
            using (var compare = new RunSimulator<CompareViewJob>(new CompareViewInput(name, "marts.fct_orders", Against: "marts.fct_orders_copy"), package: "sales", channel: "prod"))
            {
                var attempt = await compare.RunAsync();
                Assert.True(attempt.Outcome == RunOutcome.Succeeded, attempt.Result?.End.Failure?.Message ?? attempt.Outcome.ToString());
                Assert.Equal("compare", (string)ViewResult(compare)["view"]!);
                Assert.Null(JsonNode.Parse(compare.Answer!)!["document"]!["data"]!["samples"]);       // no value unless asked
            }

            // one value differs: asked with values, the answer has the rows and the smallest and largest values; the run record keeps the counts only
            await engine.ExecAsync("UPDATE marts.fct_orders_copy SET amount = amount + 1000000 WHERE order_id = (SELECT MIN(order_id) FROM marts.fct_orders)");
            using (var values = new RunSimulator<CompareViewJob>(new CompareViewInput(name, "marts.fct_orders", Against: "marts.fct_orders_copy", ShowValues: true, Limit: 2), package: "sales", channel: "prod"))
            {
                var attempt = await values.RunAsync();
                Assert.True(attempt.Outcome == RunOutcome.Succeeded, attempt.Result?.End.Failure?.Message ?? attempt.Outcome.ToString());
                var answered = JsonNode.Parse(values.Answer!)!["document"]!["data"]!;
                Assert.Equal(1, (long)answered["rows"]!["differing"]!);
                Assert.Single(answered["samples"]!["differing"]!.AsArray());
                Assert.Contains(answered["column_stats"]!.AsArray(), s => s!["left_max"] is not null);
                Assert.NotEmpty(answered["schema"]!["compared_columns"]!.AsArray());
                Assert.NotNull(answered["duplicate_keys"]);
                var kept = ViewResult(values)["document"]!["data"]!;
                Assert.Null(kept["samples"]);
                Assert.Equal(1, (long)kept["rows"]!["differing"]!);
                Assert.All(kept["column_stats"]!.AsArray(), s => Assert.False(s!.AsObject().ContainsKey("left_max")));
                Assert.Null(ViewResult(values)["document"]!["messages"]);
            }

            // columns left out are not compared, and the limit is bounded
            using (var narrowed = new RunSimulator<CompareViewJob>(new CompareViewInput(name, "marts.fct_orders", Against: "marts.fct_orders_copy", ExcludeColumns: "amount"), package: "sales", channel: "prod"))
            {
                Assert.Equal(RunOutcome.Succeeded, (await narrowed.RunAsync()).Outcome);
                Assert.Equal(0, (long)JsonNode.Parse(narrowed.Answer!)!["document"]!["data"]!["rows"]!["differing"]!);
            }
            using (var tooMany = new RunSimulator<CompareViewJob>(new CompareViewInput(name, "marts.fct_orders", Against: "marts.fct_orders_copy", Limit: 101), package: "sales", channel: "prod"))
                Assert.Equal(RunOutcome.Failed, (await tooMany.RunAsync()).Outcome);

            using (var tests = new RunSimulator<TestsViewJob>(new TestsViewInput(), package: "sales", channel: "prod"))
            {
                var attempt = await tests.RunAsync();
                Assert.True(attempt.Outcome == RunOutcome.Succeeded, attempt.Result?.End.Failure?.Message ?? attempt.Outcome.ToString());
                Assert.NotNull(ViewResult(tests)["document"]);
            }

            // an option in the place of a connection is refused before the command runs
            using (var refused = new RunSimulator<StatusViewJob>(new StatusViewInput("--apply"), package: "sales", channel: "prod"))
            {
                Assert.Equal(RunOutcome.Failed, (await refused.RunAsync()).Outcome);
                Assert.Contains("connection", refused.Failure!.Message);
            }

            Assert.Equal(before, await CountAsync(run, tracking));      // a view writes nothing
        }
        finally { if (Directory.Exists(run.Dir)) Directory.Delete(run.Dir, true); }
    }

    /// <summary>
    /// The views run from the published refresh package, not from the project's folder: the package carries the sources they read, so the tests find the project's test files, compare finds a table's grain
    /// in its model, and the semantic check finds the semantic model's checks. The project is the `calendar` template, with a refresh plan so it publishes.
    /// </summary>
    [SkippableTheory, MemberData(nameof(Engines))]
    public async Task The_views_of_a_published_refresh_package_see_the_projects_tests_models_and_semantic_models(string name)
    {
        var engine = EngineEnv.Require(name);
        await engine.StartAsync();
        await using var scope = engine;
        var dir = Path.Combine(Path.GetTempPath(), "ddb-views-package-" + Guid.NewGuid().ToString("N"));
        var packages = Directory.CreateTempSubdirectory("ddb-views-packages-").FullName;
        try
        {
            string? Env(string v) => v == LoginSettings.VariableName(name, Login.Read) || v == LoginSettings.VariableName(name, Login.Write) ? engine.ConnectionString : null;
            (int Exit, string Out, string Err) Cli(params string[] args)
            {
                var o = new StringWriter();
                var e = new StringWriter();
                var exit = CliApp.Run([.. args, .. (args[0] == "project" && args[1] == "create" ? [] : new[] { "--project", dir })], o, e, environment: Env);
                return (exit, o.ToString(), e.ToString());
            }
            void Succeeded((int Exit, string Out, string Err) r, string what) => Assert.True(r.Exit == 0, $"{what} failed ({r.Exit}):\n{r.Out}\n{r.Err}");

            Succeeded(Cli("project", "create", "calendar", dir), "create");
            if (name == EngineNames.Postgres) File.WriteAllText(Path.Combine(dir, "dbdatabuild.yml"), SemanticChecksConformanceTests.PostgresConfig);
            File.AppendAllText(Path.Combine(dir, "models/marts/fct_sales.yml"), "refresh: { nightly: default }\n");
            Succeeded(Cli("connection", "sample-data", "--apply"), "sample-data");
            Succeeded(Cli("project", "compile"), "compile");
            Succeeded(Cli("connection", "init", "--apply"), "init");
            var plan = Cli("connection", "deploy", "--write-plan", "--accept-inferred");
            Succeeded(plan, "plan");
            Succeeded(Cli("connection", "deploy", "--apply-plan", Path.Combine(dir, Regex.Match(plan.Out, @"plan:\s+(\S+\.plan\.yml)").Groups[1].Value)), "apply");
            await engine.ExecAsync(name == EngineNames.SqlServer ? "SELECT * INTO marts.dim_date_copy FROM marts.dim_date" : "CREATE TABLE marts.dim_date_copy AS SELECT * FROM marts.dim_date");

            var diagnostics = new List<Diagnostic>();
            var built = RunnerProject.Build(dir, "calendar", "0.4.x", diagnostics);
            Assert.True(built is not null, string.Join("\n", diagnostics.Select(DiagnosticFormatter.Format)));
            RunnerProject.Write(built!, packages);
            using var env = new TaskEnvironment(Path.Combine(packages, "files"), name, engine.ConnectionString, Person);

            using (var tests = new RunSimulator<TestsViewJob>(new TestsViewInput(), package: "calendar", channel: "prod"))
            {
                var attempt = await tests.RunAsync();
                Assert.True(attempt.Outcome == RunOutcome.Succeeded, attempt.Result?.End.Failure?.Message ?? attempt.Outcome.ToString());
                var data = ViewResult(tests)["document"]!["data"]!;
                Assert.Contains(data["tests"]!.AsArray(), t => (string?)t!["file"] == "tests/metadata/every_model_declares_its_grain.sql");
            }

            // no key given: the grain of marts.dim_date, from its model in the package
            using (var compare = new RunSimulator<CompareViewJob>(new CompareViewInput(name, "marts.dim_date", Against: "marts.dim_date_copy"), package: "calendar", channel: "prod"))
            {
                var attempt = await compare.RunAsync();
                Assert.True(attempt.Outcome == RunOutcome.Succeeded, attempt.Result?.End.Failure?.Message ?? attempt.Outcome.ToString());
                var key = JsonNode.Parse(compare.Answer!)!["document"]!["data"]!["key"]!;
                Assert.Equal("grain", (string?)key["source"]);
                Assert.Equal(["calendar_date"], key["columns"]!.AsArray().Select(c => (string?)c));
            }

            // the semantic model's checks, the four `connection check` runs on the project's folder
            using (var check = new RunSimulator<SemanticCheckViewJob>(new SemanticCheckViewInput(name), package: "calendar", channel: "prod"))
            {
                var attempt = await check.RunAsync();
                Assert.True(attempt.Outcome == RunOutcome.Succeeded, attempt.Result?.End.Failure?.Message ?? attempt.Outcome.ToString());
                var counts = JsonNode.Parse(check.Answer!)!["document"]!["data"]!["counts"]!;
                Assert.Equal(4, (int)counts["total"]!);
                Assert.Equal(4, (int)counts["passed"]!);
            }
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.Delete(packages, true);
        }
    }
}
