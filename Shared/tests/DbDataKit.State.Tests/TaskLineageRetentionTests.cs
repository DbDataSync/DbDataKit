using DbDataKit.Testing.State;
namespace DbDataKit.State.Tests;

/// <summary>What a task reported it read and wrote goes with the run history: the same age as the runs, on every engine.</summary>
public sealed class TaskLineageRetentionTests : IDisposable
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-11-06T12:00:00Z");

    private readonly TestStateDatabases _engines = new();

    public void Dispose() => _engines.Dispose();

    private StateDatabase Open(string engine) =>
        _engines.Create(engine).Open([RunnerModule.Module, RunsModule.Module], StateScope.Standalone, time: new StateTestClock(Start));

    private static Guid Run(StateDatabase database, TaskLineageStore lineage, string task, double daysAgo, params string[] reads)
    {
        var at = Start.AddDays(-daysAgo);
        var run = new RunStore(database, "dbdatakit-runner").Start(task, at: at);
        lineage.Record("pkg", "prod", task, run, reads, [], at);
        return run;
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void A_run_past_the_retention_goes_and_its_lineage_with_it_and_a_name_reported_again_stays(string engine)
    {
        var database = Open(engine);
        var lineage = new TaskLineageStore(database);
        var old = Run(database, lineage, "quiet", 31, "external://sftp/old");
        var before = Run(database, lineage, "nightly", 31, "external://http-api/crm");
        var recent = Run(database, lineage, "nightly", 1, "external://http-api/crm");

        var result = new RetentionJob(database).Run();

        var runs = new RunStore(database, "dbdatakit-runner");
        Assert.Null(runs.Get(old));
        Assert.Null(runs.Get(before));
        Assert.NotNull(runs.Get(recent));
        Assert.Equal(1, result.Removed["runner.task_lineage"]);
        var row = Assert.Single(lineage.Read());
        Assert.Equal("external://http-api/crm", row.Name);
        Assert.Equal(recent, row.LastRun);
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void The_age_set_for_the_runs_is_the_age_of_their_lineage_unless_the_lineage_has_its_own(string engine)
    {
        var database = Open(engine);
        var lineage = new TaskLineageStore(database);
        Run(database, lineage, "a", 10, "external://sftp/a");

        Dictionary<string, double> Figure(string key, double days) => new() { [key] = days };
        foreach (var keeps in new[]
        {
            new RetentionSettings { Days = 5, Tables = Figure("runs.run", 20) },
            new RetentionSettings { Days = 5, Modules = Figure("runs", 20) },
            new RetentionSettings { Tables = Figure("runs.run", 7).Concat(Figure("runner.task_lineage", RetentionSettings.Forever)).ToDictionary() },
            new RetentionSettings { Days = 5, Modules = Figure("runner", 20) },
        })
        {
            new RetentionJob(database, keeps).Run();
            Assert.Single(lineage.Read());
        }

        new RetentionJob(database, new RetentionSettings { Tables = Figure("runs.run", 7) }).Run();
        Assert.Empty(lineage.Read());
    }
}
