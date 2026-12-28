using System.Text.Json.Nodes;
using DbDataKit.Build.Core;
using DbDataKit.Build.Runner;
using DbDataKit.Monitoring;
using DbDataKit.Jobs.Testing;
using Xunit;
using DbDataKit.Build.Commands.Runner;

namespace DbDataBuild.Tests.Conformance;

/// <summary>
/// (A part of the apply group.) Build's connection verbs as the tasks of its packages, on real engines in the `dev` channel, through the DbDataKit.Jobs library's run simulator in this process (the real task entry and the real
/// command; the runner's slots are the process environment): `inspect`, `monitor`, `semantic_check` and `key_map_show` of the refresh package record the command's document as the step <c>view-result</c>; `init`, `publish`
/// and `key_map_repair` of the operations package record theirs as <c>operation-result</c>, write what the command writes for the person the run is for, and write nothing in a dry run.
/// </summary>
public partial class ApplyConformanceTests
{
    private static JsonObject OperationResult<TJob>(RunSimulator<TJob> simulator) where TJob : DbDataKit.Jobs.RunnerJobBase, new()
    {
        var step = Assert.Single(simulator.StoredSteps(), s => s.Name == BuildOperations.StepName);
        return (JsonObject)JsonNode.Parse(step.ResultJson!)!;
    }

    private static async Task<JsonObject> SucceedsAsync<TJob>(object input, Func<RunSimulator<TJob>, JsonObject> result, bool dryRun = false, string? approved = null) where TJob : DbDataKit.Jobs.RunnerJobBase, new()
    {
        using var simulator = new RunSimulator<TJob>(input, package: "sales", channel: "dev", dryRun: dryRun, approvedStatements: approved is null ? null : DbDataKit.Runner.RunnerProtocol.StatementsDigest(approved));
        var attempt = await simulator.RunAsync();
        Assert.True(attempt.Outcome == RunOutcome.Succeeded, attempt.Result?.End.Failure?.Message ?? attempt.Outcome.ToString());
        return result(simulator);
    }

    [SkippableTheory, MemberData(nameof(Engines))]
    public async Task A_deploy_plan_task_asks_about_a_renamed_column_and_plans_with_the_answers(string name)
    {
        var run = await SetUp(name);
        await using var engine = run.Engine;
        try
        {
            // a full load: an incremental model whose query changes is blocked until the change is acknowledged, and no question is asked
            var full = FctYaml.Replace("kind: {incremental_by_unique_key: {unique_key: [order_id]}}", "kind: full", StringComparison.Ordinal);
            run.Write("models/marts/fct_orders.yml", full);
            Ok(run.Cli("connection", "init", "--apply"), "init");
            Ok(run.Cli("project", "compile"), "compile");
            var first = run.Cli("connection", "deploy", "--write-plan");
            Ok(first, "plan");
            Ok(run.Cli("connection", "deploy", "--apply-plan", run.PlanFile(first.Out)), "apply");
            var fct = $"{run.Q("marts")}.{run.Q("fct_orders")}";
            run.Write("models/marts/fct_orders.yml", full.Replace("name: amount", "name: total", StringComparison.Ordinal));
            run.Write("models/marts/fct_orders.sql", "SELECT o.order_id, o.amount AS total FROM staging.orders o\n");
            Ok(run.Cli("project", "compile"), "compile the rename");
            // the plan task runs from the operations package as a runner lays it out, not from the project folder
            var packages = Directory.CreateTempSubdirectory("ddb-deploy-plan-").FullName;
            var diagnostics = new List<Diagnostic>();
            var built = OperationsPackage.Build(run.Dir, "sales-ops", "0.4.x", diagnostics);
            Assert.True(built is not null, string.Join("\n", diagnostics.Select(DiagnosticFormatter.Format)));
            RunnerProject.Write(built!, packages);
            var package = Path.Combine(packages, "files");
            var events = $"{run.Q("dbdatabuild")}.{run.Q("migration_log")}";
            var before = await CountAsync(run, events);
            using var env = new TaskEnvironment(package, name, engine.ConnectionString, Person);

            // no answers: the open questions are answered, with their options and the proposal, and nothing is planned or written
            var questions = await DeployPlanAsync(new DeployPlanInput(name));
            Assert.True(questions.Answer["document"]!["data"]!["open_questions"] is JsonArray, questions.Answer.ToJsonString());
            var open = questions.Answer["document"]!["data"]!["open_questions"]!.AsArray();
            var rename = Assert.Single(open, q => q!["options"]!.AsArray().Any(o => (string)o!["key"]! == "rename_to"));
            Assert.Equal("total", (string)rename!["proposal"]!["value"]!);
            Assert.Null(questions.Answer["plan_text"]);
            Assert.Contains((string)rename["id"]!, questions.Kept.ToJsonString(), StringComparison.Ordinal);

            // the answers file says what was chosen: the proposal where there is one, else what the person picks; the plan has no question left
            var answers = "answers:\n" + string.Concat(open.Select(q =>
            {
                var proposal = q!["proposal"];
                return $"  - id: {(string)q["id"]!}\n    choice: {(proposal is null ? "not_backfilled" : (string)proposal["option"]!)}\n" + (proposal?["value"] is { } value ? $"    value: {(string)value!}\n" : "");
            }));
            var planned = await DeployPlanAsync(new DeployPlanInput(name, answers));
            Assert.Equal(0, (int)planned.Answer["exit_code"]!);
            Assert.Null(planned.Answer["document"]!["data"]!["open_questions"]);
            var planId = (string)planned.Answer["document"]!["data"]!["plan"]!["id"]!;
            Assert.NotEmpty(planned.Answer["document"]!["data"]!["plan"]!["steps"]!.AsArray());
            Assert.Contains(planId, (string)planned.Answer["plan_text"]!, StringComparison.Ordinal);
            Assert.Contains(planId, planned.Kept.ToJsonString(), StringComparison.Ordinal);

            // making a plan writes neither the table nor a tracking row, and no plan file in the project
            Assert.Equal(before, await CountAsync(run, events));
            Assert.Contains("amount", (await engine.RowsAsync($"SELECT column_name FROM information_schema.columns WHERE table_schema = 'marts' AND table_name = 'fct_orders' AND column_name IN ('amount', 'total')")).Single(), StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(Path.Combine(run.Dir, "plans", name, planId + ".plan.yml")));

            // the plan it answered is the one apply_plan applies
            await SucceedsAsync<ApplyPlanJob>(new ApplyPlanInput(name, planId, (string)planned.Answer["plan_text"]!, AllowRisky: true, AllowDestructive: "marts.fct_orders"), OperationResult, approved: (string)planned.Answer["plan_text"]!);
        }
        finally { if (Directory.Exists(run.Dir)) Directory.Delete(run.Dir, true); }
    }

    private static async Task<(JsonObject Answer, JsonObject Kept)> DeployPlanAsync(DeployPlanInput input)
    {
        using var simulator = new RunSimulator<DeployPlanJob>(input, package: "sales-ops", channel: "dev");
        var attempt = await simulator.RunAsync();
        Assert.True(attempt.Outcome == RunOutcome.Succeeded, attempt.Result?.End.Failure?.Message ?? attempt.Outcome.ToString());
        return ((JsonObject)JsonNode.Parse(simulator.Answer!)!, OperationResult(simulator));
    }

    [SkippableTheory, MemberData(nameof(Engines))]
    public async Task The_connection_verbs_run_as_tasks_in_the_dev_channel_and_the_run_holds_what_each_printed(string name)
    {
        var run = await SetUp(name);
        await using var engine = run.Engine;
        try
        {
            // a dimension whose key is kept in a map, so the key map's tasks have a map to read and repair
            var text = engine.ColumnType("VARCHAR(10)");
            await engine.ExecAsync($"CREATE TABLE staging.customers ({run.Q("source_system")} {text} NOT NULL, {run.Q("customer_id")} BIGINT NOT NULL)");
            await engine.ExecAsync("INSERT INTO staging.customers VALUES ('SAP', 1), ('SAP', 2)");
            run.Write("models/staging/customers.yml", "name: staging.customers\nkind: mapped\ncolumns:\n  - {name: source_system, type: \"VARCHAR(10)\", nullable: false}\n  - {name: customer_id, type: BIGINT, nullable: false}\n");
            run.Write("models/marts/dim_customer.yml", "name: marts.dim_customer\nkind: full\ncolumns:\n  - {name: customer_key, type: BIGINT}\n  - {name: source_system, type: \"VARCHAR(10)\", nullable: false}\n  - {name: customer_id, type: BIGINT, nullable: false}\n"
                + "keys:\n  customer_key: {from: [source_system, customer_id], method: key_map}\n");
            run.Write("models/marts/dim_customer.sql", "SELECT customer_key(c.source_system, c.customer_id) AS customer_key, c.source_system, c.customer_id FROM staging.customers c\n");
            // and one with a hash key, whose uniqueness the data checks count
            run.Write("models/marts/dim_account.yml", "name: marts.dim_account\nkind: full\ncolumns:\n  - {name: account_key, type: BIGINT}\n  - {name: source_system, type: \"VARCHAR(10)\", nullable: false}\n  - {name: customer_id, type: BIGINT, nullable: false}\n"
                + "keys:\n  account_key: {from: [source_system, customer_id]}\n");
            run.Write("models/marts/dim_account.sql", "SELECT account_key(c.source_system, c.customer_id) AS account_key, c.source_system, c.customer_id FROM staging.customers c\n");
            var tracking = run.Q("dbdatabuild") + ".";

            using var env = new TaskEnvironment(run.Dir, name, engine.ConnectionString, Person);

            // init: a dry run prints the script, reports its statements and creates nothing; a run with other statements approved fails and creates nothing; the run with the script approved creates the tracking tables
            var script = await SucceedsAsync<InitJob>(new InitInput(name), OperationResult, dryRun: true);
            Assert.Equal("init", (string)script["operation"]!);
            Assert.NotNull(script["document"]);
            var statements = (string)script["statementText"]!;
            Assert.Contains("CREATE", statements, StringComparison.OrdinalIgnoreCase);
            var trackingSchema = name == DbDataKit.Dialect.EngineNames.Postgres
                ? "SELECT schema_name FROM information_schema.schemata WHERE schema_name = 'dbdatabuild'" : "SELECT name FROM sys.schemas WHERE name = 'dbdatabuild'";
            Assert.Empty(await engine.RowsAsync(trackingSchema));
            using (var other = new RunSimulator<InitJob>(new InitInput(name), package: "sales", channel: "dev", approvedStatements: DbDataKit.Runner.RunnerProtocol.StatementsDigest("CREATE SCHEMA other")))
            {
                var refused = await other.RunAsync();
                Assert.Equal(RunOutcome.Failed, refused.Outcome);
                Assert.Contains("not the ones the person approved", refused.Result!.End.Failure!.Message, StringComparison.Ordinal);
            }
            Assert.Empty(await engine.RowsAsync(trackingSchema));
            Assert.Equal(0, (int)(await SucceedsAsync<InitJob>(new InitInput(name), OperationResult, approved: statements))["exit_code"]!);

            Ok(run.Cli("project", "compile"), "compile");
            var plan = run.Cli("connection", "deploy", "--write-plan");
            Ok(plan, "plan");
            Ok(run.Cli("connection", "deploy", "--apply-plan", run.PlanFile(plan.Out)), "apply");
            Ok(run.Cli("connection", "refresh", name), "refresh");
            var events = tracking + run.Q("migration_log");
            var before = await CountAsync(run, events);

            // the views read and record; none of them writes
            Assert.Equal("inspect", (string)(await SucceedsAsync<InspectViewJob>(new InspectViewInput(name), ViewResult))["view"]!);
            var monitor = await SucceedsAsync<MonitorViewJob>(new MonitorViewInput(name, Last: 5), ViewResult);
            Assert.Equal("monitor", (string)monitor["view"]!);
            Assert.NotNull(monitor["document"]!["data"]);
            Assert.Equal("semantic_check", (string)(await SucceedsAsync<SemanticCheckViewJob>(new SemanticCheckViewInput(name), ViewResult))["view"]!);

            // the business keys go to the answer of the run; the run records the counts
            using (var shown = new RunSimulator<KeyMapShowViewJob>(new KeyMapShowViewInput(name, "customer_key", ShowValues: true), package: "sales", channel: "dev"))
            {
                Assert.Equal(RunOutcome.Succeeded, (await shown.RunAsync()).Outcome);
                var answered = JsonNode.Parse(shown.Answer!)!["document"]!["data"]!;
                Assert.Contains("SAP", answered["entries"]!.ToJsonString(), StringComparison.Ordinal);
                var map = ViewResult(shown);
                Assert.Equal("key_map_show", (string)map["view"]!);
                Assert.Null(map["document"]!["data"]!["entries"]);
                Assert.Equal(2, (long)map["document"]!["data"]!["rows"]!);
                Assert.Null(map["document"]!["messages"]);
                Assert.DoesNotContain("SAP", map.ToJsonString(), StringComparison.Ordinal);
            }
            Assert.Equal(before, await CountAsync(run, events));

            // a key map repair, adding a mapping a load lost (its business key given part by part): the dry run writes no log row; the run writes one naming the person and the reason
            var log = $"{run.Q("marts")}.{run.Q("customer_key_map_repair")}";
            var repair = new KeyMapRepairInput(name, "customer_key", "add", "lost in the load of 3 May", Value: "99", Parts: "SAP\n7");
            Assert.NotNull((await SucceedsAsync<KeyMapRepairJob>(repair, OperationResult, dryRun: true))["document"]);
            var logged = (await engine.RowsAsync(name == DbDataKit.Dialect.EngineNames.Postgres
                ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'marts' AND table_name = 'customer_key_map_repair'"
                : "SELECT COUNT(*) FROM sys.tables WHERE name = 'customer_key_map_repair'")).Single() == "1" ? await CountAsync(run, log) : 0;
            var repaired = await SucceedsAsync<KeyMapRepairJob>(repair, OperationResult);
            Assert.True((bool)repaired["document"]!["data"]!["applied"]!, repaired.ToJsonString());
            Assert.Equal(logged + 1, await CountAsync(run, log, run.Q("repaired_by") + $" = '{Person}' AND " + run.Q("reason") + " = 'lost in the load of 3 May'"));

            // publish: a dry run stores nothing; the run stores the metadata and records the command's document
            using (var dry = new RunSimulator<PublishJob>(new PublishInput(name), package: "sales-ops", channel: "dev", dryRun: true))
            {
                Assert.Equal(RunOutcome.Succeeded, (await dry.RunAsync()).Outcome);
                Assert.DoesNotContain(dry.StoredSteps(), s => s.Name == BuildOperations.StepName);
            }
            var published = await SucceedsAsync<PublishJob>(new PublishInput(name, "marts.dim_customer"), OperationResult);
            Assert.Equal(0, (int)published["exit_code"]!);
            Assert.Contains("marts.dim_customer", published["document"]!.ToJsonString(), StringComparison.Ordinal);

            // a check that fails, asked with values: the keys that break it are answered; the run records that it failed and how often, without them
            await engine.ExecAsync($"INSERT INTO marts.dim_account SELECT * FROM marts.dim_account WHERE {run.Q("customer_id")} = 1");
            using (var checks = new RunSimulator<SemanticCheckViewJob>(new SemanticCheckViewInput(name, ShowValues: true, Limit: 5), package: "sales", channel: "dev"))
            {
                var attempt = await checks.RunAsync();
                Assert.True(attempt.Outcome == RunOutcome.Succeeded, attempt.Result?.End.Failure?.Message ?? attempt.Outcome.ToString());
                var answered = JsonNode.Parse(checks.Answer!)!["document"]!["data"]!;
                Assert.Contains(answered["checks"]!.AsArray(), c => c!["examples"] is JsonArray { Count: > 0 });
                var kept = ViewResult(checks)["document"]!;
                Assert.Null(kept["messages"]);
                Assert.True((int)kept["data"]!["counts"]!["failed"]! > 0, kept.ToJsonString());
                Assert.All(kept["data"]!["checks"]!.AsArray(), c => Assert.Null(c!["examples"]));
                Assert.Contains(kept["data"]!["checks"]!.AsArray(), c => (long)c!["violations"]! > 0);
            }

            // an option in the place of a key never reaches the command
            using (var refused = new RunSimulator<KeyMapShowViewJob>(new KeyMapShowViewInput(name, "--apply"), package: "sales", channel: "dev"))
            {
                Assert.Equal(RunOutcome.Failed, (await refused.RunAsync()).Outcome);
                Assert.Contains("key", refused.Failure!.Message);
            }
        }
        finally { if (Directory.Exists(run.Dir)) Directory.Delete(run.Dir, true); }
    }
}
