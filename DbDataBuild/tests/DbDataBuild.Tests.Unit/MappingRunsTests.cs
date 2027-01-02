using DbDataKit.Build.Apply;
using DbDataKit.Build.Commands;
using DbDataKit.Build.Commands.Runner;
using DbDataKit.Build.Core;
using DbDataKit.Build.Execution;
using DbDataKit.Build.Models;
using DbDataKit.Build.Planning;
using DbDataKit.Jobs.Api;
using static DbDataBuild.Tests.Unit.TestSupport;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataBuild.Tests.Unit;

/// <summary>
/// A refresh runs the scheduled replication mappings its loads read before those loads (Design: DbDataBuild/DESIGN.md#107-mapping-runs-in-a-refresh): `project compile` writes one mapping run for each mapping of a periodic
/// replication a loaded model reads, none for a continuous one; the engine runs it before its readers and a failed run skips them naming the mapping; the preflight asks the Runner whether each start would be allowed.
/// </summary>
public class MappingRunsTests
{
    private static ReplicationMapping Mapping(string replication, string mapping, bool continuous = false) =>
        new($"erp-sync/{replication}/{mapping}", "erp-sync", "erp-sync", replication, mapping, ["warehouse"], "staging", mapping,
            [new ColumnDefinition("id", "BIGINT", false), new ColumnDefinition("amount", "DECIMAL(14, 2)")], ["id"], continuous);

    private static readonly ReplicationMapping Orders = Mapping("erp", "orders");
    private static readonly ReplicationMapping Events = Mapping("live", "events", continuous: true);

    private sealed class Mappings(params ReplicationMapping[] known) : IReplicationMappings
    {
        public ReplicationLookup Find(string project, string replication, string mapping) =>
            known.FirstOrDefault(m => m.Reference == $"{project}/{replication}/{mapping}") is { } found ? ReplicationLookup.Found(found) : ReplicationLookup.Missing($"no mapping `{mapping}`");
    }

    // ---------------------------------------------------------------- what `project compile` writes

    /// <summary>staging.orders (a periodic mapping) -> marts.orders_view (a view) -> marts.totals (full) -> marts.report (full); staging.events (a continuous mapping) -> marts.events (full); marts.other reads neither.</summary>
    private static string Project()
    {
        var dir = NewProjectDir();
        void Write(string rel, string text) { var p = Path.Combine(dir, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); TestFiles.WriteAllText(p, text); }
        const string Columns = "columns:\n  - {name: id, type: BIGINT, nullable: false}\n";
        Write("dbdatabuild.yml", "defaults: {connections: [sqlserver]}\n");
        Write("models/staging/orders.yml", "replication: erp-sync/erp/orders\n");
        Write("models/staging/events.yml", "replication: erp-sync/live/events\n");
        Write("models/staging/other.yml", "name: staging.other\nkind: mapped\ngrain: [id]\n" + Columns);
        Write("models/marts/orders_view.yml", "name: marts.orders_view\nkind: view\n" + Columns);
        Write("models/marts/orders_view.sql", "SELECT id FROM staging.orders\n");
        Write("models/marts/totals.yml", "name: marts.totals\nkind: full\ngrain: [id]\n" + Columns);
        Write("models/marts/totals.sql", "SELECT id FROM marts.orders_view\n");
        Write("models/marts/report.yml", "name: marts.report\nkind: full\ngrain: [id]\n" + Columns);
        Write("models/marts/report.sql", "SELECT id FROM marts.totals\n");
        Write("models/marts/events.yml", "name: marts.events\nkind: full\ngrain: [id]\n" + Columns);
        Write("models/marts/events.sql", "SELECT id FROM staging.events\n");
        Write("models/marts/other.yml", "name: marts.other\nkind: full\ngrain: [id]\n" + Columns);
        Write("models/marts/other.sql", "SELECT id FROM staging.other\n");
        return dir;
    }

    private static LoadsFile ReadLoads(string dir)
    {
        var diags = new List<Diagnostic>();
        var file = LoadsDocument.Parse(File.ReadAllText(Path.Combine(dir, "rendered/sqlserver/loads.yml")), "loads.yml", diags);
        Assert.True(file != null, string.Join("\n", diags.Select(DiagnosticFormatter.Format)));
        return file!;
    }

    [Fact]
    public void Compile_gives_a_periodic_mapping_a_run_read_by_every_loaded_model_that_reads_its_table_and_a_continuous_one_none()
    {
        var dir = Project();
        using (ReplicationReferences.Use(new Mappings(Orders, Events)))
        {
            var compiled = RenderFiles("--write", "--project", dir);
            Assert.True(compiled.Exit == 0, compiled.Out + compiled.Err);
        }
        var loads = ReadLoads(dir);
        var run = Assert.Single(loads.MappingRuns);
        Assert.Equal(("staging.orders", "erp-sync/erp/orders", "erp-sync", "erp", "orders"), (run.Model, run.Reference, run.Package, run.Replication, run.Mapping));
        // through the view, and through the model that reads the model that reads it; marts.events reads a continuous mapping and marts.other neither
        Assert.Equal(["marts.report", "marts.totals"], run.ReadBy);
        var text = File.ReadAllText(Path.Combine(dir, "rendered/sqlserver/loads.yml"));
        Assert.Contains("  replications: 1\n", text, StringComparison.Ordinal);
        Assert.Equal(text, LoadsDocument.Serialize(loads));

        // a file that lists a reader it does not load, or a count that differs, is refused as any edited loads file is
        var diags = new List<Diagnostic>();
        Assert.Null(LoadsDocument.Parse(text.Replace("      - \"marts.report\"\n", "      - \"marts.ghost\"\n", StringComparison.Ordinal), "loads.yml", diags));
        Assert.Contains(diags, d => d.Found.Contains("marts.ghost", StringComparison.Ordinal));
    }

    [Fact]
    public void A_project_whose_models_read_no_mapping_compiles_to_a_loads_file_with_no_replications()
    {
        var dir = Project();
        foreach (var f in new[] { "staging/orders.yml", "staging/events.yml", "marts/orders_view.yml", "marts/orders_view.sql", "marts/totals.yml", "marts/totals.sql", "marts/report.yml", "marts/report.sql", "marts/events.yml", "marts/events.sql" })
            File.Delete(Path.Combine(dir, "models", f));
        Assert.Equal(0, RenderFiles("--write", "--project", dir).Exit);
        Assert.Empty(ReadLoads(dir).MappingRuns);
        Assert.DoesNotContain("replications", File.ReadAllText(Path.Combine(dir, "rendered/sqlserver/loads.yml")), StringComparison.Ordinal);
    }

    [Fact]
    public void The_record_says_whether_a_replication_is_continuous_and_a_record_that_does_not_is_published_again()
    {
        var text = RecordedReplications.Write([Orders, Events]);
        Assert.Equal([("erp-sync/erp/orders", false), ("erp-sync/live/events", true)], RecordedReplications.Parse(text).Mappings.Select(m => (m.Reference, m.Continuous)));
        var without = text.Replace("\"continuous\": false,", "", StringComparison.Ordinal);
        var refused = Assert.Throws<InvalidDataException>(() => RecordedReplications.Parse(without));
        Assert.Contains("erp-sync/erp/orders", refused.Message, StringComparison.Ordinal);
        Assert.Contains("publish the project again", refused.Message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- the engine

    private sealed class Order
    {
        private readonly object gate = new();
        public List<string> Events { get; } = [];
        public void Add(string e) { lock (gate) Events.Add(e); }
        public bool Has(string e) { lock (gate) return Events.Contains(e); }
    }

    private sealed class Loads(Order order) : IWriteExecutor
    {
        public async Task<long> ExecuteAsync(string text, IReadOnlyList<GateParameter> parameters, CancellationToken ct)
        {
            var model = text.Split(':')[1];
            order.Add("start " + model);
            await Task.Yield();
            order.Add("end " + model);
            return 1;
        }
        public Task<bool> TryLockAsync(string resource, bool shared, CancellationToken ct) => Task.FromResult(true);
        public Task UnlockAsync(string resource, bool shared, CancellationToken ct) => Task.CompletedTask;
        public Task RecoverAsync(CancellationToken ct) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static readonly RefreshReplication OrdersRun = new("staging.orders", "erp-sync/erp/orders", "erp-sync", "erp", "orders", ["marts.totals"]);

    /// <summary>marts.totals reads the mapping's table and marts.report reads marts.totals; marts.other reads neither. The mapping run is first, as the command puts it.</summary>
    private static async Task<(ApplyResult Result, Order Order)> RunAsync(Func<RefreshReplication, CancellationToken, Task<MappingRunEnd>>? runMapping, int parallel = 3, string onFailure = OnFailureModes.Continue, bool dryRun = false, Order? order = null)
    {
        order ??= new Order();
        string[] models = ["marts.totals", "marts.report", "marts.other"];
        var units = new List<RefreshUnit> { RefreshUnit.ForMapping(OrdersRun, onFailure) };
        units.AddRange(models.Select((m, i) => new RefreshUnit(i + 1, "default", m, "default", m + ".default", "h" + i, null, (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), onFailure, OnBusyModes.Skip, TimeSpan.Zero, null, null, null)));
        IReadOnlySet<string> Downstream(string model) => model switch
        {
            "staging.orders" => new HashSet<string>(["marts.totals", "marts.report"]),
            "marts.totals" => new HashSet<string>(["marts.report"]),
            _ => new HashSet<string>(),
        };
        PrepareLoad prepare = (unit, session, ct) =>
            Task.FromResult(new PreparedLoad([new PlanStep(unit.LoadStepId, StepType.Load, unit.Model, "load", $"work:{unit.Model}", RiskClass.Safe, [], null, [])], "[]"));
        var execution = new RefreshExecution(units, prepare, Downstream) { RunMapping = runMapping };
        var options = new ApplyOptions(dryRun, false, new HashSet<string>(), null, false, "test", Lane: "refresh", Refresh: true, RecordShapes: false, Execution: execution, Parallel: parallel);
        var gate = MutationGate.ForTesting(new Loads(order), "apply", StatementKind.Tracking | StatementKind.Data | StatementKind.Ddl, new MemoryStatementLog(), dryRun: dryRun);
        var plan = new Plan("p1", EngineNames.SqlServer, null, false, "t", [], [], [], []);
        Func<CancellationToken, Task<RefreshWorker>> open = _ => Task.FromResult(new RefreshWorker(ReadSession.ForTesting(null!), gate.SiblingForTesting(new Loads(order)), Tracker.None));
        var result = await RefreshEngine.RunAsync(plan, "", "plan-hash", ReadSession.ForTesting(null!), Tracker.None, gate, open, options, Guid.NewGuid(), "lock", _ => { }, CancellationToken.None);
        return (result, order);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task The_mapping_run_ends_before_the_loads_that_read_its_table_start(int parallel)
    {
        var order = new Order();
        var asked = new List<RefreshReplication>();
        var (result, _) = await RunAsync(async (mapping, ct) =>
        {
            asked.Add(mapping);
            order.Add("start mapping");
            // together, the run ends only once the load that reads nothing of it has started beside it; one at a time, it takes a moment, so a reader that did not wait for it would start inside it
            if (parallel > 1)
                for (var until = DateTime.UtcNow.AddSeconds(30); !order.Has("start marts.other") && DateTime.UtcNow < until;) await Task.Delay(5, ct);
            else await Task.Delay(50, ct);
            order.Add("end mapping");
            return new MappingRunEnd(true, "run 1 of erp-sync/dev/erp ended succeeded");
        }, parallel, order: order);
        Assert.Equal(RefreshSummary.Completed, result.Refresh!.Outcome);
        Assert.Equal(OrdersRun, Assert.Single(asked));
        var mappingOutcome = result.Refresh.Loads[0];
        Assert.Equal((LoadStatus.Done, "staging.orders", "erp-sync/erp/orders"), (mappingOutcome.Status, mappingOutcome.Unit.Model, mappingOutcome.Unit.Mapping!.Reference));
        Assert.Equal(["marts.totals", "marts.report", "marts.other"], result.Refresh.Loads.Skip(1).Select(l => l.Unit.Model));
        Assert.All(result.Refresh.Loads, l => Assert.Equal(LoadStatus.Done, l.Status));
        int At(string e) => order.Events.IndexOf(e);
        Assert.True(At("end mapping") < At("start marts.totals"), string.Join(", ", order.Events));
        Assert.True(At("end mapping") < At("start marts.report"), string.Join(", ", order.Events));
        // marts.other reads nothing the mapping writes: together, it may run beside the mapping run
        if (parallel > 1) Assert.True(At("start marts.other") < At("end mapping"), string.Join(", ", order.Events));
    }

    [Fact]
    public async Task A_failed_mapping_run_skips_what_reads_its_table_naming_the_mapping_and_the_rest_runs()
    {
        var (result, order) = await RunAsync((_, _) => Task.FromResult(new MappingRunEnd(false, "run 7 of erp-sync/dev/erp ended failed: the source is down")));
        var summary = result.Refresh!;
        Assert.Equal(RefreshSummary.CompletedWithFailures, summary.Outcome);
        Assert.Equal((LoadStatus.Failed, "run 7 of erp-sync/dev/erp ended failed: the source is down"), (summary.Loads[0].Status, summary.Loads[0].Detail));
        var totals = summary.Loads.Single(l => l.Unit.Model == "marts.totals");
        Assert.Equal(LoadStatus.SkippedUpstreamFailed, totals.Status);
        Assert.Contains("`erp-sync/erp/orders`", totals.Detail, StringComparison.Ordinal);
        Assert.Equal(LoadStatus.SkippedUpstreamFailed, summary.Loads.Single(l => l.Unit.Model == "marts.report").Status);
        Assert.Equal(LoadStatus.Done, summary.Loads.Single(l => l.Unit.Model == "marts.other").Status);
        Assert.DoesNotContain("start marts.totals", order.Events);
    }

    [Fact]
    public async Task A_refused_start_fails_the_mapping_run_and_on_failure_stop_runs_nothing_after_it()
    {
        var (result, order) = await RunAsync((_, _) => throw new InvalidOperationException("refused"), parallel: 1, onFailure: OnFailureModes.Stop);
        var summary = result.Refresh!;
        Assert.Equal(RefreshSummary.Stopped, summary.Outcome);
        Assert.Equal(LoadStatus.Failed, summary.Loads[0].Status);
        Assert.Contains("InvalidOperationException", summary.Loads[0].Detail, StringComparison.Ordinal);
        Assert.All(summary.Loads.Skip(1), l => Assert.Equal(LoadStatus.NotRun, l.Status));
        Assert.Empty(order.Events);
    }

    [Fact]
    public async Task A_dry_run_starts_no_mapping_run_and_says_what_it_would_run()
    {
        var started = false;
        var (result, _) = await RunAsync((_, _) => { started = true; return Task.FromResult(new MappingRunEnd(true, "")); }, dryRun: true);
        Assert.False(started);
        Assert.Contains("would run the task `erp` of `erp-sync` for the mapping `orders`", result.Refresh!.Loads[0].Detail, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- the preflight

    [Fact]
    public async Task The_preflight_warns_for_each_mapping_the_Runner_would_not_run_naming_the_mapping_the_package_and_the_reason()
    {
        var recorded = new RecordedReplications([Orders, Events]);
        var asked = new List<(string Package, string Task, string Mappings)>();
        Task<string?> RefusalOf(string package, string task, IReadOnlyDictionary<string, string> inputs, CancellationToken _)
        {
            asked.Add((package, task, inputs[ReplicationStarts.MappingsInput]));
            return Task.FromResult(task == "erp" ? "sales-dw/dev/refresh may not start erp-sync/dev/erp: the package 'erp-sync' is not served in the channel 'dev'." : null);
        }
        var found = await BuildPreflight.MappingRunFindingsAsync(recorded, RefusalOf, CancellationToken.None);
        Assert.Equal([("erp-sync", "erp", "[\"orders\"]"), ("erp-sync", "live", "[\"events\"]")], asked.Order());
        var warning = Assert.Single(found, f => f.Severity == DbDataKit.Runner.Preflight.Warning);
        Assert.Contains("`erp-sync/erp/orders`", warning.Message, StringComparison.Ordinal);
        Assert.Contains("`erp-sync`", warning.Message, StringComparison.Ordinal);
        Assert.Contains("is not served in the channel 'dev'", warning.Message, StringComparison.Ordinal);
        Assert.Equal(DbDataKit.Runner.Preflight.Info, Assert.Single(found, f => f.About == Events.Reference).Severity);
        Assert.Empty(await BuildPreflight.MappingRunFindingsAsync(null, RefusalOf, CancellationToken.None));
    }
}
