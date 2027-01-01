using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataBuild.Cli;
using DbDataKit.Build.Runner;
using DbDataKit.Build.Core;
using DbDataKit.Build.Planning;
using DbDataKit.Runner;
using Json.Schema;
using DbDataKit.Build.Commands.Runner;
using DbDataKit.Build.Commands;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataBuild.Tests.Unit;

/// <summary>
/// `project publish --to runner --out`: the committed files become a `package/1` manifest (one task per refresh plan) and a file set, the checks the project would meet at run time are made before
/// anything is written (DDB-106 for a schedule, DDB-448 for a script that is not the one `loads.yml` was compiled from), and the manifest comes back from the runner's own reader as the same manifest. The command sends nothing: the
/// options that sent the package answer the sentence naming the console's deploy. Sending the written package, staging on two runners and promotion, with the client library the deploy uses, are in <c>ProjectPublishOnRunnerTests</c>
/// (conformance project, real runners).
/// </summary>
public class ProjectPublishTests
{
    private const string Plans = "refresh:\n  plans:\n    hourly: { schedule: \"15 * * * *\", time_zone: Europe/Berlin, max_runtime: 30m }\n    quiet: {}\n";

    private static string CompiledProject()
    {
        var dir = RefreshPlansTests.Project("refresh: { hourly: incremental }\n", Plans, summaryRefresh: "refresh: { quiet: default }\n");
        Assert.Equal(0, RefreshPlansTests.Compile(dir).Exit);
        return dir;
    }

    private static BuiltPackage Built(string dir, string package = "sales")
    {
        var diagnostics = new List<Diagnostic>();
        var built = RunnerProject.Build(dir, package, "0.4.x", diagnostics);
        Assert.True(built is not null, string.Join("\n", diagnostics.Select(DiagnosticFormatter.Format)));
        return built!;
    }

    private static List<Diagnostic> Refused(string dir)
    {
        var diagnostics = new List<Diagnostic>();
        Assert.Null(RunnerProject.Build(dir, "sales", "0.4.x", diagnostics));
        return diagnostics;
    }

    [Fact]
    public void Each_refresh_plan_is_a_task_with_its_schedule_zone_slots_and_limits_and_the_manifest_round_trips_through_the_runners_reader()
    {
        var dir = CompiledProject();
        var built = Built(dir);

        // after the plans: the follower on its own (plan 28c E16), on demand, holding the connections of the plans; then the database-facing views, manual only (plan 33 SC20p); then the re-check of the checks (plan 35 I3a)
        Assert.Equal(["sqlserver-hourly", "sqlserver-quiet", "catch-up", "tests", "status", "compare", "inspect", "monitor", "semantic_check", "key_map_show", "check", "preflight"], built.Manifest.Tasks.Select(t => t.Name));
        var catchUp = built.Manifest.Tasks[2];
        var check = built.Manifest.Tasks.Single(t => t.Name == DbDataKit.Quality.QualityCheckTask.Name);
        Assert.False(check.Schedule.HasSchedule);
        Assert.Equal([TaskTrigger.ByHand()], check.Triggers);
        Assert.Equal(catchUp.Connections, check.Connections);                 // the package's own slots, never another package's
        Assert.Equal(["check-result"], check.StepList.Select(s => s.Name));
        Assert.Equal([("dataset", "")], check.Inputs.Select(i => (i.Name, i.Default!)));
        Assert.Equal((1, 1), (check.Limits.Concurrency, check.Limits.Attempts));
        // the preflight, which a control service runs on a version staged in production: by hand, the same slots, every connection by default
        var preflight = built.Manifest.Tasks.Single(t => t.Name == DbDataKit.Runner.Preflight.TaskName);
        Assert.Equal([TaskTrigger.ByHand()], preflight.Triggers);
        Assert.Equal(catchUp.Connections, preflight.Connections);
        Assert.Equal(["preflight-findings"], preflight.StepList.Select(s => s.Name));
        // a dry run is offered for the read-only tasks that honour it, never for a refresh plan or the catch-up, which would run for real
        Assert.Equal(["tests", "status", "compare", "inspect", "monitor", "semantic_check", "key_map_show", "check", "preflight"], built.Manifest.Tasks.Where(t => t.SupportsDryRun).Select(t => t.Name));
        Assert.Contains("capabilities: [dry-run]", built.ManifestText, StringComparison.Ordinal);
        Assert.Equal([("connections", string.Join(",", catchUp.Connections.Select(c => c.Name)))], preflight.Inputs.Select(i => (i.Name, i.Default!)));
        foreach (var view in built.Manifest.Tasks.Where(t => BuildViews.All.Contains(t.Name)))
        {
            Assert.False(view.Schedule.HasSchedule);
            Assert.Equal([TaskTrigger.ByHand()], view.Triggers);
            Assert.Equal(catchUp.Connections, view.Connections);
            Assert.Equal(["view-result"], view.StepList.Select(s => s.Name));
        }
        Assert.Equal(["connection", "plan"], built.Manifest.Tasks[4].Inputs.Select(i => i.Name));
        Assert.False(catchUp.Schedule.HasSchedule);
        Assert.Equal(built.Manifest.Tasks[0].Connections.Select(c => c.Name).Union(built.Manifest.Tasks[1].Connections.Select(c => c.Name)).Order(StringComparer.Ordinal), catchUp.Connections.Select(c => c.Name));
        var hourly = built.Manifest.Tasks[0];
        Assert.Equal("15 * * * *", hourly.Schedule.Cron);
        Assert.Equal("Europe/Berlin", hourly.Schedule.TimeZoneId);
        Assert.False(built.Manifest.Tasks[1].Schedule.HasSchedule);       // a plan with no schedule is run by a person or a trigger
        Assert.Equal([new ConnectionSlot(EngineNames.SqlServer, EngineNames.SqlServer, SlotEnvironmentFormats.BuildLogin)], hourly.Connections);
        Assert.Equal(1, hourly.Limits.Concurrency);
        Assert.False(hourly.AllowOverlap);
        Assert.Equal([("connection", EngineNames.SqlServer), ("plan", "hourly")], hourly.Inputs.Select(i => (i.Name, i.Default!)));
        Assert.Equal(new RuntimeReference(RunnerProject.RuntimeName, "0.4.x"), built.Manifest.Launch.Runtime);

        // the limit is what the plan says: 30 minutes for each of its loads (the plan's max_runtime), added up, and the grace
        var members = RefreshPlanDocument.Parse(File.ReadAllText(Path.Combine(dir, "rendered/sqlserver/refresh/hourly.yml")), "hourly.yml", [])!.Members.Count;
        Assert.Equal(TimeSpan.FromMinutes(30) * members + RunnerProject.TimeoutGrace, hourly.Limits.Timeout);
        Assert.Null(built.Manifest.Tasks[1].Limits.Timeout);              // no max_runtime: nothing bounds the run, so the task has no timeout either

        var load = PackageManifestReader.Load(built.ManifestText, "package.yaml");
        Assert.True(load.Ok, string.Join("\n", load.Diagnostics));
        Assert.Equal(built.ManifestText, PackageManifestWriter.Write(load.Manifest!));
        Assert.Empty(PackageManifestValidator.Validate(load.Manifest!, "package.yaml"));
        Assert.Equal(built.Manifest.Tasks.Select(t => (t.Name, t.Schedule.Cron, t.Connections.Count)), load.Manifest!.Tasks.Select(t => (t.Name, t.Schedule.Cron, t.Connections.Count)));
    }

    [Fact]
    public void The_package_holds_the_committed_files_and_nothing_else_and_is_the_same_bytes_whatever_the_line_endings_of_the_checkout()
    {
        var dir = CompiledProject();
        var built = Built(dir);
        var paths = built.Files.Select(f => f.Path).ToList();
        Assert.Contains("dbdatabuild.yml", paths);
        Assert.Contains("rendered/sqlserver/loads.yml", paths);
        Assert.Contains("rendered/sqlserver/refresh/hourly.yml", paths);
        Assert.All(paths.Where(p => p.StartsWith("connections/", StringComparison.Ordinal)), p => Assert.EndsWith(".yaml", p, StringComparison.Ordinal));
        Assert.Contains("models/marts/fct_events.yml", paths);                // the sources the views read: compare finds a table's grain in its model
        Assert.DoesNotContain(paths, p => p.StartsWith(".dbdatabuild", StringComparison.Ordinal) || p.StartsWith("plans/", StringComparison.Ordinal));

        var first = Path.Combine(dir, "out1");
        RunnerProject.Write(built, first);
        // a checkout with CRLF files: the same package
        foreach (var file in Directory.EnumerateFiles(Path.Combine(dir, "rendered"), "*.yml", SearchOption.AllDirectories))
            File.WriteAllText(file, File.ReadAllText(file).Replace("\r\n", "\n").Replace("\n", "\r\n"));
        var second = Path.Combine(dir, "out2");
        RunnerProject.Write(Built(dir), second);

        string Hashes(string d) => string.Join("\n", Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => Path.GetRelativePath(d, f).Replace('\\', '/') + " " + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(f)))));
        Assert.Equal(Hashes(first), Hashes(second));
    }

    [Fact]
    public void The_refresh_package_carries_the_same_project_files_as_the_operations_package_so_its_views_see_the_tests_models_and_semantic_models()
    {
        var dir = CompiledProject();
        Directory.CreateDirectory(Path.Combine(dir, "tests/metadata/naming"));
        Directory.CreateDirectory(Path.Combine(dir, "semantic"));
        File.WriteAllText(Path.Combine(dir, "tests/metadata/naming/grain.sql"), "SELECT name FROM models WHERE grain IS NULL\n");
        File.WriteAllText(Path.Combine(dir, "semantic/events.yml"), "version: \"0.3\"\nname: events\n");
        var refresh = Built(dir).Files.Select(f => f.Path).ToList();
        Assert.Contains("tests/metadata/naming/grain.sql", refresh);
        Assert.Contains("semantic/events.yml", refresh);
        Assert.Contains("models/marts/summary.sql", refresh);

        var diagnostics = new List<Diagnostic>();
        var operations = OperationsPackage.Build(dir, "sales-ops", "0.4.x", diagnostics);
        Assert.True(operations is not null, string.Join("\n", diagnostics.Select(DiagnosticFormatter.Format)));
        Assert.Equal(operations!.Files.Select(f => f.Path), refresh);
    }

    [Fact]
    public void The_package_carries_the_projects_design_lineage_with_its_tables_named_by_their_slot()
    {
        // plan 18 G18: the models and their column edges, for the Runner's lineage; the Runner names a slot's tables by the connection the channel binds
        var dir = CompiledProject();
        var built = Built(dir);
        Assert.Null(built.LineageProblem);
        var output = Path.Combine(dir, "out");
        RunnerProject.Write(built, output);
        var text = File.ReadAllText(Path.Combine(output, "files", "lineage", "design.json"));
        var graph = DbDataKit.Lineage.PackageLineage.Read(text, "lineage/design.json");
        var datasets = graph.Nodes.Where(n => n.Kind == DbDataKit.Lineage.NodeKind.Dataset).ToList();
        Assert.NotEmpty(datasets);
        Assert.All(datasets, n => Assert.Equal(EngineNames.SqlServer, DbDataKit.Lineage.PackageLineage.SlotOf(n.Id)));
        Assert.Contains(graph.Edges, e => e.Granularity == DbDataKit.Lineage.Granularity.Column);
        Assert.DoesNotContain("\r", text);
    }

    [Fact]
    public void Each_model_is_a_node_whose_reads_and_writes_hold_every_table_edge_with_the_columns_the_analysis_gives_or_a_mapped_models_declared_ones()
    {
        var dir = CompiledProject();
        // a count reads the mapped table and no column of it: its read lists the mapped model's declared columns
        TestFiles.WriteAllText(Path.Combine(dir, "models", "marts", "event_count.yml"), "name: marts.event_count\nkind: full\ncolumns:\n  - {name: n, type: BIGINT, nullable: false}\n");
        TestFiles.WriteAllText(Path.Combine(dir, "models", "marts", "event_count.sql"), "SELECT COUNT(*) AS n FROM staging.events\n");
        Assert.Equal(0, RefreshPlansTests.Compile(dir).Exit);
        var output = Path.Combine(dir, "out");
        RunnerProject.Write(Built(dir), output);

        var (graph, nodes) = DbDataKit.Lineage.PackageLineage.ReadDocument(File.ReadAllText(Path.Combine(output, "files", "lineage", "design.json")), "lineage/design.json");

        Assert.Equal(["build-model:marts.event_count", "build-model:marts.fct_events", "build-model:marts.summary"], nodes.Select(n => n.Key.Local));
        Assert.All(nodes, n => Assert.Equal("sales", n.Key.Project));
        static string TableOf(string id) => id.IndexOf('#') is var hash and >= 0 ? id[..hash] : id;
        foreach (var edge in graph.Edges.Where(e => e.Kind != DbDataKit.Lineage.EdgeKind.Binds))
        {
            var node = Assert.Single(nodes, n => n.Key.Reference == edge.Node);
            Assert.Contains(node.Writes, w => w.Table == TableOf(edge.To));
            Assert.Contains(node.Reads, r => r.Table == TableOf(edge.From));
        }

        var events = graph.Nodes.Single(n => n.Kind == DbDataKit.Lineage.NodeKind.Dataset && n.Name == "staging.events").Id;
        var fct = nodes.Single(n => n.Key.Name == "marts.fct_events");
        Assert.Equal(["amount", "event_id", "event_ts"], Assert.Single(fct.Reads).Columns);                     // the query analysis's column edges
        Assert.Equal(["event_id", "event_ts", "amount"], nodes.Single(n => n.Key.Name == "marts.event_count").Reads.Single(r => r.Table == events).Columns);   // the mapped model's declared columns
        var written = Assert.Single(fct.Writes);
        Assert.Equal([("event_id", "bigint"), ("event_ts", "datetime2(6)"), ("amount", "decimal(14, 2)")], written.Columns.Select(c => (c.Name, c.Type)));       // as SQL Server names them
        Assert.Equal(["event_id"], written.Key);
        Assert.Equal(new DbDataKit.Lineage.NodeReports("sqlserver-hourly"), fct.Reports);
        Assert.Equal("sqlserver-quiet", nodes.Single(n => n.Key.Name == "marts.summary").Reports.Job);
    }

    [Fact]
    public void A_connection_file_of_the_previous_format_is_published_as_the_current_one_and_the_file_in_the_project_stays_as_written()
    {
        // plan 33 6d, rule 5: nothing that leaves the machine carries an old number
        var dir = CompiledProject();
        var file = Path.Combine(dir, "connections", "sqlserver.yaml");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        const string AsWritten = "# the warehouse\nschema: connection/1\nname: sqlserver\nengine: sqlserver\n";
        File.WriteAllText(file, AsWritten);

        var output = Path.Combine(dir, "out");
        RunnerProject.Write(Built(dir), output);

        var published = File.ReadAllText(Path.Combine(output, "files", "connections", "sqlserver.yaml"));
        Assert.Equal("# the warehouse\nschema: connection/2\nname: sqlserver\nengine: sqlserver\n", published);
        Assert.Equal(AsWritten, File.ReadAllText(file));
        Assert.Equal(2, DbDataKit.Connections.ConnectionDefinitionLoader.LoadDatabaseConnection(published, "sqlserver.yaml", addressRequired: false).Require().SchemaVersion);
    }

    [Fact]
    public void A_plan_with_a_schedule_that_is_not_cron_is_refused_naming_the_plans_file_and_the_key_as_DDB_106()
    {
        var dir = CompiledProject();
        var path = Path.Combine(dir, "rendered/sqlserver/refresh/hourly.yml");
        var plan = RefreshPlanDocument.Parse(File.ReadAllText(path), "hourly.yml", [])!;
        // a file that is valid in every way (its hash is right) except that its schedule is not a schedule: what a hand edit that also fixed the hash, or a tool of another version, would leave
        TestFiles.WriteAllText(path, RefreshPlanDocument.Serialize(plan with { Settings = plan.Settings with { Schedule = "every fifteen minutes" } }));

        var diagnostics = Refused(dir);

        var refused = Assert.Single(diagnostics);
        Assert.Equal("DDB-106", refused.Code);
        Assert.Equal("rendered/sqlserver/refresh/hourly.yml", refused.Location.File);
        Assert.Contains("`schedule`", refused.Found);
        Assert.Contains(DbDataKit.Scheduling.Schedule.OnCron("every fifteen minutes", "Europe/Berlin").Validate()!, refused.Found);
    }

    [Fact]
    public void A_script_that_is_not_the_one_loads_yml_was_compiled_from_is_refused_as_DDB_448_naming_it()
    {
        var dir = CompiledProject();
        var script = Directory.EnumerateFiles(Path.Combine(dir, "rendered/sqlserver"), "*.sql", SearchOption.AllDirectories).Order(StringComparer.Ordinal).First();
        File.AppendAllText(script, "-- edited by hand\n");

        var diagnostics = Refused(dir);

        Assert.All(diagnostics, d => Assert.Equal("DDB-448", d.Code));
        Assert.Contains(diagnostics, d => d.Location.File == "sqlserver/" + Path.GetRelativePath(Path.Combine(dir, "rendered/sqlserver"), script).Replace('\\', '/') || d.Location.File.EndsWith(Path.GetFileName(script), StringComparison.Ordinal));
        Assert.Contains(diagnostics, d => d.Found.Contains("is not the one `loads.yml` was compiled from", StringComparison.Ordinal));

        // and a script that is gone
        File.Delete(script);
        Assert.Contains(Refused(dir), d => d.Code == "DDB-448" && d.Found.Contains("does not exist", StringComparison.Ordinal));
    }

    [Fact]
    public void A_project_that_was_never_compiled_has_nothing_to_publish_and_a_package_name_the_runner_would_refuse_is_refused_here()
    {
        var empty = RefreshPlansTests.Project("refresh: { hourly: incremental }\n");
        Assert.Equal("DDB-446", Assert.Single(Refused(empty)).Code);

        var diagnostics = new List<Diagnostic>();
        Assert.Null(RunnerProject.Build(CompiledProject(), "Sales Data", "0.4.x", diagnostics));
        Assert.Equal("DDB-106", Assert.Single(diagnostics).Code);
        Assert.Equal("sales-data", RunnerProject.NameOf("Sales Data"));
    }

    [Fact]
    public void The_runtime_range_is_the_tools_minor_line_and_a_name_is_written_in_the_runners_alphabet()
    {
        Assert.Equal("0.4.x", RunnerProject.RuntimeRange("0.4.0"));
        Assert.Equal("1.12.x", RunnerProject.RuntimeRange("1.12.3-beta.4+abc"));
        Assert.Equal("*", RunnerProject.RuntimeRange("dev"));
        Assert.Equal("sqlserver-hourly", RunnerProject.TaskName(EngineNames.SqlServer, "hourly"));
        Assert.Equal("my-wh-nightly-1", RunnerProject.TaskName("My.Wh", "Nightly 1"));
    }

    private static (int Exit, JsonNode Doc, string Err) Cli(params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var exit = CliApp.Run([.. args, "--format", "json"], o, e, environment: _ => null);
        var doc = JsonNode.Parse(o.ToString())!;
        var result = SchemaConformanceTests.LoadSchema("output").Evaluate(JsonSerializer.SerializeToNode(doc), new EvaluationOptions { OutputFormat = OutputFormat.List });
        Assert.True(result.IsValid, $"output does not satisfy output.schema.json:\n{doc}");
        return (exit, doc, e.ToString());
    }

    [Fact]
    public void The_command_writes_the_package_with_out_and_refuses_with_a_usage_message_without_it()
    {
        var dir = CompiledProject();
        var target = Path.Combine(dir, "package-out");

        var written = Cli("project", "publish", "--to", "runner", "--project", dir, "--package", "sales", "--out", target);
        Assert.Equal(0, written.Exit);
        Assert.True(File.Exists(Path.Combine(target, "package.yaml")));
        Assert.True(File.Exists(Path.Combine(target, "files", "rendered", EngineNames.SqlServer, "loads.yml")));
        Assert.Equal(["sqlserver-hourly", "sqlserver-quiet"], written.Doc["data"]!["tasks"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()));
        Assert.Null(written.Doc["data"]!["version"]);                      // nothing was sent

        Assert.Equal(CliApp.ExitUsage, Cli("project", "publish", "--to", "somewhere", "--project", dir).Exit);
        var bare = Cli("project", "publish", "--to", "runner", "--project", dir);                                   // no --out: nothing to do
        Assert.Equal(CliApp.ExitUsage, bare.Exit);
        Assert.Contains("--out", bare.Doc + bare.Err);

        // a project that disagrees with itself is refused before anything is written, with the diagnostic in the document
        File.AppendAllText(Directory.EnumerateFiles(Path.Combine(dir, "rendered/sqlserver"), "*.sql", SearchOption.AllDirectories).First(), "-- x\n");
        var refused = Cli("project", "publish", "--to", "runner", "--project", dir, "--out", Path.Combine(dir, "refused-out"));
        Assert.Equal(CliApp.ExitFindings, refused.Exit);
        Assert.Contains(refused.Doc["diagnostics"]!.AsArray(), d => d!["code"]!.GetValue<string>() == "DDB-448");
        Assert.False(Directory.Exists(Path.Combine(dir, "refused-out")));
    }

    [Theory]
    [InlineData("--server", new[] { "--server", "https://runner.example:7840", "--channel", "dev" })]
    [InlineData("--code", new[] { "--code", "AAAAA-AAAAA" })]
    [InlineData("--channel", new[] { "--channel", "test", "--promote-from", "dev" })]
    [InlineData("--promote-from", new[] { "--promote-from=dev" })]
    [InlineData("--bind", new[] { "--out", "folder", "--bind", "sqlserver=wh" })]
    public void An_option_of_sending_to_a_runner_is_an_unknown_option(string named, string[] options)
    {
        var dir = CompiledProject();
        var o = new StringWriter(); var e = new StringWriter();
        var exit = CliApp.Run(["project", "publish", "--to", "runner", "--project", dir, .. options], o, e, environment: _ => null);
        Assert.NotEqual(CliApp.ExitOk, exit);
        Assert.Contains(named, e.ToString() + o.ToString());
        Assert.False(Directory.Exists(Path.Combine(dir, "folder")));
    }
}
