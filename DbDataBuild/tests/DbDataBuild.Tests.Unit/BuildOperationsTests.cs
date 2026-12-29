using DbDataBuild.Cli;
using DbDataKit.Build.Runner;
using DbDataKit.Build.Core;
using DbDataKit.Runner;
using DbDataKit.Build.Commands;
using DbDataKit.Build.Commands.Runner;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataBuild.Tests.Unit;

/// <summary>
/// Plan 28c E21, the part that needs no runner and no engine: the person-driven writes (apply a plan, acknowledge a block, load sample data) as the manual-only tasks of a package of their own, the command line each task runs, the refusal of inputs
/// that are not what a command should be given, and who a run is for (the console starts such a task on the Runner). The real runner and a real engine are
/// in the conformance project (<c>BuildOperationsOnRunnerTests</c>).
/// </summary>
public sealed class BuildOperationsTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ddb-ops-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string project;

    public BuildOperationsTests()
    {
        project = RefreshPlansTests.Project("refresh: { hourly: incremental }\n", "refresh:\n  plans:\n    hourly: { schedule: \"15 * * * *\", time_zone: UTC }\n");
        Assert.Equal(0, RefreshPlansTests.Compile(project).Exit);
    }

    public void Dispose()
    {
        foreach (var d in new[] { root, project }) try { Directory.Delete(d, true); } catch (IOException) { }
    }

    private BuiltPackage Built()
    {
        var diagnostics = new List<Diagnostic>();
        var built = OperationsPackage.Build(project, "sales-ops", "0.4.x", diagnostics);
        Assert.True(built is not null, string.Join("\n", diagnostics.Select(DiagnosticFormatter.Format)));
        return built!;
    }

    [Fact]
    public void Sample_data_lists_the_statements_a_person_approves_and_connects_to_nothing_without_applying()
    {
        Directory.CreateDirectory(Path.Combine(project, "samples", "staging"));
        File.WriteAllText(Path.Combine(project, "samples", "staging", "events.sql"), "SELECT 1::BIGINT AS event_id, TIMESTAMP '2026-01-01 00:00:00' AS event_ts, 2.50::DECIMAL(14, 2) AS amount\n");
        string? Env(string _) => null;
        Dictionary<string, string> Inputs(params (string, string)[] pairs) => pairs.ToDictionary(p => p.Item1, p => p.Item2);
        var (exit, output, error) = BuildOperations.Call(BuildOperations.SampleData, Inputs(("connection", "sqlserver")), project, null, dryRun: true).Run(Env);
        Assert.True(exit == 0, output + error);
        using var document = System.Text.Json.JsonDocument.Parse(output);
        var statements = BuildOperations.StatementTextOf(document);
        Assert.Contains("CREATE TABLE", statements, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("events", statements, StringComparison.Ordinal);
        // the run's record carries them as statementText, which the console offers for approval
        Assert.Equal(statements, (string?)BuildOperations.Recorded(BuildOperations.SampleData, exit, document)["statementText"]);
        // an operation that changes no table records no statements
        using var ack = System.Text.Json.JsonDocument.Parse("{\"data\":{\"recorded\":true}}");
        Assert.Null(BuildOperations.Recorded(BuildOperations.Ack, 0, ack)["statementText"]);
    }

    [Fact]
    public void The_operations_package_has_eight_manual_only_tasks_the_used_connections_as_slots_and_the_sources_but_no_written_plan()
    {
        var built = Built();
        Assert.Equal(["deploy_plan", "apply_plan", "ack", "sample_data", "seeds", "init", "publish", "key_map_repair"], built.Manifest.Tasks.Select(t => t.Name));
        // each records its document: what the command printed, or for the seeds what the load changed
        Assert.All(built.Manifest.Tasks, t => Assert.Equal(["operation-result"], t.StepList.Select(s => s.Name)));
        // the four that create, alter or drop tables declare ddl, so a runner starts them only with a person's approval of their statements
        Assert.Equal(["apply_plan", "sample_data", "seeds", "init"], built.Manifest.Tasks.Where(t => t.Capabilities.Contains(TaskCapabilities.Ddl)).Select(t => t.Name));
        Assert.All(built.Manifest.Tasks, t =>
        {
            Assert.False(t.Schedule.HasSchedule);                                    // nothing starts it but a person
            Assert.Equal([TriggerKind.Manual], t.Triggers.Select(x => x.Kind));
            Assert.Equal(1, t.Limits.Concurrency);
            Assert.Null(t.Limits.Attempts);                                          // a write is never repeated by the runner
            Assert.True(t.SupportsDryRun);                                           // each honours the Runner's dry run, so the Runner accepts one
            // only what the project uses: its models build on `sqlserver`, so the built-in `postgres` and `fabric` it never touches are no slot
            Assert.Equal([EngineNames.SqlServer], t.Connections.Select(c => c.Name));
            Assert.All(t.Connections, c => Assert.Equal(SlotEnvironmentFormats.BuildLogin, c.Env));
        });
        Assert.All(built.Manifest.Tasks, t => Assert.DoesNotContain('-', t.Name));   // a refresh task is `connection-plan`: a plan is never taken for an operation
        var paths = built.Files.Select(f => f.Path).ToList();
        Assert.Contains("dbdatabuild.yml", paths);
        Assert.Contains(paths, p => p.StartsWith("models/", StringComparison.Ordinal));
        Assert.DoesNotContain(paths, p => p.StartsWith("plans/", StringComparison.Ordinal) || p.StartsWith(".dbdatabuild", StringComparison.Ordinal));

        // the runner's own reader and validator accept the manifest, and it comes back the same
        var load = PackageManifestReader.Load(built.ManifestText, "package.yaml");
        Assert.True(load.Ok, string.Join("\n", load.Diagnostics));
        Assert.Equal(built.ManifestText, PackageManifestWriter.Write(load.Manifest!));
        Assert.Empty(PackageManifestValidator.Validate(load.Manifest!, "package.yaml"));
        Assert.Equal(["connection", "plan", "plan_text", "allow_risky", "allow_destructive", "allow_consumers", "input_pins"], load.Manifest!.Tasks[1].Inputs.Select(i => i.Name));
    }

    [Fact]
    public void The_refresh_package_holds_none_of_the_operations_and_the_same_project_files()
    {
        var diagnostics = new List<Diagnostic>();
        var refresh = RunnerProject.Build(project, "sales", "0.4.x", diagnostics)!;
        Assert.DoesNotContain(refresh.Manifest.Tasks, t => BuildOperations.All.Contains(t.Name));
        Assert.Equal(OperationsPackage.Build(project, "sales-ops", "0.4.x", diagnostics)!.Files.Select(f => f.Path), refresh.Files.Select(f => f.Path));
    }

    [Fact]
    public void Each_task_runs_the_command_of_that_name_with_the_inputs_it_was_given_and_a_dry_run_is_the_commands_own()
    {
        Dictionary<string, string> Inputs(params (string, string)[] pairs) => pairs.ToDictionary(p => p.Item1, p => p.Item2);
        var apply = BuildOperations.Arguments(BuildOperations.ApplyPlan, Inputs(("connection", "wh"), ("plan", "2026-11-12-0a1b2c3d"), ("allow_risky", "true"), ("allow_destructive", "marts.fct, marts.dim"), ("input_pins", "a.b=1\nc=2")), "/p", null, dryRun: false);
        Assert.Equal(["connection", "deploy", "wh", "--apply-plan", "2026-11-12-0a1b2c3d", "--allow-risky", "--allow-destructive", "marts.fct", "--allow-destructive", "marts.dim", "--input=a.b=1", "--input=c=2", "--project", "/p", "--format", "json"], apply);
        Assert.Contains("--dry-run", BuildOperations.Arguments(BuildOperations.ApplyPlan, Inputs(("connection", "wh"), ("plan", "x")), "/p", "/scratch/x.plan.yml", dryRun: true));
        Assert.Contains("/scratch/x.plan.yml", BuildOperations.Arguments(BuildOperations.ApplyPlan, Inputs(("connection", "wh"), ("plan", "x")), "/p", "/scratch/x.plan.yml", dryRun: false));

        Assert.Equal(["connection", "deploy", "wh", "--ack", "drift:marts.fct", "--reason=it was me", "--project", "/p", "--format", "json"],
            BuildOperations.Arguments(BuildOperations.Ack, Inputs(("connection", "wh"), ("kind", "drift"), ("name", "marts.fct"), ("reason", "it was me")), "/p", null, dryRun: false));

        var seed = BuildOperations.Arguments(BuildOperations.SampleData, Inputs(("connection", "wh"), ("seed", "7"), ("scale", "100"), ("replace", "true")), "/p", null, dryRun: false);
        Assert.Equal(["connection", "sample-data", "wh", "--seed", "7", "--scale", "100", "--replace", "--apply", "--project", "/p", "--format", "json"], seed);
        Assert.DoesNotContain("--apply", BuildOperations.Arguments(BuildOperations.SampleData, Inputs(("connection", "wh")), "/p", null, dryRun: true));
        Assert.Equal(["connection", "sample-data", "wh", "--replace", "--confirm-replace", "raw.customers", "--confirm-replace", "raw.orders", "--apply", "--project", "/p", "--format", "json"],
            BuildOperations.Arguments(BuildOperations.SampleData, Inputs(("connection", "wh"), ("replace", "true"), ("confirm_replace", "raw.customers, raw.orders")), "/p", null, dryRun: false));

        Assert.Equal(["connection", "init", "wh", "--upgrade", "--apply", "--project", "/p", "--format", "json"],
            BuildOperations.Arguments(BuildOperations.Init, Inputs(("connection", "wh"), ("upgrade", "true")), "/p", null, dryRun: false));
        Assert.Equal(["connection", "init", "wh", "--project", "/p", "--format", "json"], BuildOperations.Arguments(BuildOperations.Init, Inputs(("connection", "wh")), "/p", null, dryRun: true));
        Assert.Equal(["connection", "publish", "wh", "tag:finance", "+marts.fct", "--project", "/p", "--format", "json"],
            BuildOperations.Arguments(BuildOperations.Publish, Inputs(("connection", "wh"), ("models", "tag:finance, +marts.fct")), "/p", null, dryRun: false));

        // a business key's parts come one per line, so a part keeps its commas
        Assert.Equal(["connection", "key-map", "repair", "wh", "customer_key", "--operation", "add", "--value", "42", "--part=EU", "--part=Smith, Ann", "--reason=lost in the load of 3 May", "--apply", "--project", "/p", "--format", "json"],
            BuildOperations.Arguments(BuildOperations.KeyMapRepair, Inputs(("connection", "wh"), ("key", "customer_key"), ("operation", "add"), ("value", "42"), ("parts", "EU\nSmith, Ann"), ("reason", "lost in the load of 3 May")), "/p", null, dryRun: false));
        Assert.DoesNotContain("--apply", BuildOperations.Arguments(BuildOperations.KeyMapRepair, Inputs(("connection", "wh"), ("key", "k"), ("operation", "reseed"), ("reason", "r")), "/p", null, dryRun: true));
    }

    [Fact]
    public void A_deploy_plan_is_written_to_the_directory_of_the_run_with_the_answers_it_is_given()
    {
        Dictionary<string, string> Inputs(params (string, string)[] pairs) => pairs.ToDictionary(p => p.Item1, p => p.Item2);
        Assert.Equal(["connection", "deploy", "wh", "--write-plan", "--out", "/s/plans", "--answers", "/s/answers.yml", "--project", "/p", "--format", "json"],
            BuildOperations.Call(BuildOperations.DeployPlan, Inputs(("connection", "wh")), "/p", null, dryRun: false, "/s/answers.yml", "/s/plans").Arguments);
        // without a directory a project that keeps its plans in the database would be written to, so there is no such call
        Assert.Throws<ArgumentException>(() => BuildOperations.Call(BuildOperations.DeployPlan, Inputs(("connection", "wh")), "/p", null, dryRun: false));
        Assert.False(BuildOperations.ChangesStructure(BuildOperations.DeployPlan));
    }

    [Fact]
    public void A_deploy_plan_answers_the_questions_and_the_run_records_no_value()
    {
        using var document = System.Text.Json.JsonDocument.Parse("""
            {"data":{"connection":"wh","open_questions":[{"id":"Q-rename-a","context":["secret 42"]}],"inputs":[{"value":"2024-01-01"}],
              "plan":{"id":"2026-01-01-ab","steps":[{"id":"s1","type":"ddl","object":"a.b","description":"d","risk":"safe","text":"ALTER"}]}},"messages":["secret 42"],"diagnostics":[{"code":"DDB-1","found":"secret"}]}
            """);
        var answered = DeployPlanDocument.Answered(document).ToJsonString();
        Assert.Contains("secret 42", answered);
        Assert.DoesNotContain("ALTER", answered);
        Assert.DoesNotContain("2024-01-01", answered);
        using var kept = DeployPlanDocument.Kept(document);
        var text = kept.RootElement.GetRawText();
        Assert.Contains("Q-rename-a", text);
        Assert.Contains("2026-01-01-ab", text);
        Assert.Contains("DDB-1", text);
        Assert.DoesNotContain("secret", text);
        Assert.DoesNotContain("2024-01-01", text);
    }

    [Fact]
    public void An_operations_document_is_recorded_under_its_name()
    {
        using var document = System.Text.Json.JsonDocument.Parse("""{"data":{"applied":true}}""");
        var recorded = BuildOperations.Recorded(BuildOperations.Init, 0, document);
        Assert.Equal("init", (string)recorded["operation"]!);
        Assert.Null(recorded["view"]);
        Assert.True((bool)recorded["document"]!["data"]!["applied"]!);
    }

    [Fact]
    public void What_an_apply_takes_away_is_recorded_whole_beside_its_document()
    {
        // the control service reads it from the dry run before it starts the approved run, so it is kept even when the document is recorded only in part
        var dropped = string.Join(",", Enumerable.Range(0, 3).Select(i => $$"""{"description":"drop the column 'c{{i}}' of 'marts.fct'","columnId":"mssql://db/sales.marts.fct/c{{i}}","datasetId":"mssql://db/sales.marts.fct"}"""));
        var padding = new string('x', 300_000);
        using var document = System.Text.Json.JsonDocument.Parse($$$"""{"data":{"plan_id":"p","contract":{"dryRun":true,"planDigest":"abc","dropped":[{{{dropped}}}]},"note":"{{{padding}}}"}}""");
        var recorded = BuildOperations.Recorded(BuildOperations.ApplyPlan, 0, document);
        var contract = DbDataKit.Lineage.ApplyPlanContract.Read(recorded[DbDataKit.Lineage.ApplyPlanContract.Property]);
        Assert.Equal(("abc", 3), (contract!.PlanDigest, contract.Dropped.Count));
        // another operation records none
        Assert.Null(BuildOperations.Recorded(BuildOperations.Init, 0, document)[DbDataKit.Lineage.ApplyPlanContract.Property]);
    }

    [Theory]
    [InlineData("apply_plan", "connection=--help;plan=x")]
    [InlineData("apply_plan", "connection=wh;plan=../../etc/passwd")]
    [InlineData("apply_plan", "connection=wh;plan=x;allow_destructive=--yes")]
    [InlineData("apply_plan", "connection=wh;plan=x;input_pins=--project=/")]
    [InlineData("ack", "connection=wh;kind=nothing;name=a;reason=r")]
    [InlineData("ack", "connection=wh;kind=drift;name=--x;reason=r")]
    [InlineData("ack", "connection=wh;kind=drift;name=a;reason= ")]
    [InlineData("sample_data", "connection=wh;seed=many")]
    [InlineData("sample_data", "connection=wh;confirm_replace=--project")]
    [InlineData("deploy", "connection=wh")]
    [InlineData("init", "connection=--apply")]
    [InlineData("publish", "connection=wh;models=--project=/")]
    [InlineData("key_map_repair", "connection=wh;key=k;operation=drop;reason=r")]
    [InlineData("key_map_repair", "connection=wh;key=--apply;operation=add;reason=r")]
    [InlineData("key_map_repair", "connection=wh;key=k;operation=add;value=one;reason=r")]
    [InlineData("key_map_repair", "connection=wh;key=k;operation=add;text=--apply;reason=r")]
    [InlineData("key_map_repair", "connection=wh;key=k;operation=reseed;reason= ")]
    public void An_input_that_is_an_option_or_a_path_or_not_the_kind_of_thing_asked_for_is_refused_before_anything_runs(string task, string pairs)
    {
        var inputs = pairs.Split(';').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
        Assert.NotNull(BuildOperations.Refusal(task, inputs));
    }

    [Fact]
    public void A_run_is_for_the_person_the_runner_recorded_and_for_the_run_itself_when_nobody_was()
    {
        var asked = BuildOperations.ActorOf(n => n == "DBDATAKIT_RUN_REQUESTED_BY" ? "Ada via Main console (sent by deploy-bot)" : null, "sales-ops", "prod");
        Assert.Equal("Ada via Main console (sent by deploy-bot)", asked);
        Assert.Equal("runner sales-ops/prod", BuildOperations.ActorOf(_ => null, "sales-ops", "prod"));
        // and it is the name the commands write into the tracking tables
        Assert.Equal(asked, Actor.Of(n => n == Actor.Variable ? asked : null, "login"));
    }
}
