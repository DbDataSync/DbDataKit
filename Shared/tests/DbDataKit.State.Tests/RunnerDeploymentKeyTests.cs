using DbDataKit.Testing.State;
namespace DbDataKit.State.Tests;

/// <summary>
/// The modules <c>runner_progress</c> and <c>runner</c> keep a task's records by deployment: a database at the layout keyed by channel name is not carried over, and gets each
/// module's notice once.
/// </summary>
public sealed class RunnerDeploymentKeyTests : IDisposable
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2027-01-02T09:00:00Z");

    private readonly TestStateDatabases _engines = new();

    public void Dispose() => _engines.Dispose();

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void A_runner_database_keyed_by_channel_name_starts_empty_and_names_each_module(string engine)
    {
        var target = _engines.Create(engine);
        var scope = new StateScope(Group: "runners-internal");
        var progressByChannel = new StateModule(ProgressModule.Name, StateScopeKind.Group, [.. ProgressModule.Module.Migrations.Take(3)]);
        var runnerByChannel = new StateModule(RunnerModule.Name, StateScopeKind.Group, [.. RunnerModule.Module.Migrations.Take(8)]);
        var old = target.Open([progressByChannel, runnerByChannel], scope, time: new StateTestClock(Start));
        using (var connection = old.OpenConnection())
        {
            using var state = old.Command(ProgressModule.Name, connection,
                "INSERT INTO {table:state_value} (package, channel, task, name, item_key, row_version, value_type, value_text, updated_at) VALUES ('sales', 'prod', 'refresh', 'last', '', 1, 'text', 'x', $at);");
            state.Bind(old, "at", Start).ExecuteNonQuery();
            using var trigger = old.Command(RunnerModule.Name, connection,
                "INSERT INTO {table:trigger_state} (package, channel, task, trigger_id, cursor_text) VALUES ('sales', 'prod', 'refresh', 'after:sales/load', 'c');");
            trigger.ExecuteNonQuery();
        }
        Assert.Empty(old.Notices);

        var database = target.Open([ProgressModule.Module, RunnerModule.Module], scope, time: new StateTestClock(Start));

        Assert.Equal(2, database.Notices.Count);
        Assert.Contains(database.Notices, n => n.Contains($"'{ProgressModule.Name}", StringComparison.Ordinal) && n.Contains("rewind or set its checkpoint", StringComparison.Ordinal));
        Assert.Contains(database.Notices, n => n.Contains($"'{RunnerModule.Name}'", StringComparison.Ordinal) && n.Contains("activated again", StringComparison.Ordinal));
        // nothing kept by the channel's name is read under any key; the new layout keeps by deployment
        Assert.Null(new ProgressStore(database, new ProgressKey("sales", "prod", "refresh")).GetState("last"));
        Assert.Null(new TriggerStates(database).Get("sales", "prod", "refresh", "after:sales/load"));
        var eu = new ProgressStore(database, new ProgressKey("sales", "sales-eu", "refresh"));
        Assert.True(eu.SetState("last", ProgressValue.OfText("eu")));
        Assert.Null(new ProgressStore(database, new ProgressKey("sales", "sales-us", "refresh")).GetState("last"));
        // opening it again, and a new database, say nothing
        Assert.Empty(target.Open([ProgressModule.Module, RunnerModule.Module], scope, time: new StateTestClock(Start)).Notices);
        Assert.Empty(_engines.Create(engine).Open([ProgressModule.Module, RunnerModule.Module], scope).Notices);
    }
}
