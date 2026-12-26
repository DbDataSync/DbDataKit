using DbDataKit.Operations;
using DbDataKit.Web;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace DbDataKit.Logs.Tests;

public sealed class LogLevelsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dbdatakit-levels-").FullName;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero));
    private readonly OperationCaller _omar = new("omar", new HashSet<string> { "admin" }, OperationConnection.Web);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static Task<LogLevelState> Run<TInput>(Operation<TInput, LogLevelState> operation, OperationCaller caller, TInput input) =>
        ((Func<OperationCaller, TInput, CancellationToken, Task<LogLevelState>>)operation.Handler)(caller, input, CancellationToken.None);

    [Fact]
    public void A_category_level_covers_the_loggers_under_it_and_the_longest_wins()
    {
        var levels = new LogLevels(LogLevel.Information, _time);
        levels.Set("DbDataKit.Runner", LogLevel.Debug, TimeSpan.FromHours(1), "omar");
        levels.Set("DbDataKit.Runner.Triggers.TriggerEngine", LogLevel.Error, TimeSpan.FromHours(1), "omar");

        Assert.Equal(LogLevel.Debug, levels.LowestFor("DbDataKit.Runner"));
        Assert.Equal(LogLevel.Debug, levels.LowestFor("DbDataKit.Runner.Execution.TaskExecutor"));
        Assert.Equal(LogLevel.Error, levels.LowestFor("DbDataKit.Runner.Triggers.TriggerEngine.Pass"));
        Assert.Equal(LogLevel.Information, levels.LowestFor("DbDataKit.RunnerX"));
        Assert.Equal(LogLevel.Warning, levels.LowestFor("Microsoft.AspNetCore.Routing"));
    }

    [Fact]
    public void The_frameworks_loggers_stay_at_warning_under_a_raise_of_the_whole_service_and_follow_a_level_of_their_own()
    {
        var levels = new LogLevels(LogLevel.Information, _time);
        levels.Set(null, LogLevel.Trace, TimeSpan.FromMinutes(10), "omar");
        Assert.Equal(LogLevel.Trace, levels.LowestFor("DbDataKit.Gateway"));
        Assert.Equal(LogLevel.Warning, levels.LowestFor("Grpc.AspNetCore.Server.ServerCallHandler"));

        levels.Set("Microsoft.AspNetCore.Routing", LogLevel.Debug, TimeSpan.FromMinutes(10), "omar");
        Assert.Equal(LogLevel.Debug, levels.LowestFor("Microsoft.AspNetCore.Routing.EndpointMiddleware"));

        // a quieter settings file is not raised by the floor
        Assert.Equal(LogLevel.Error, new LogLevels(LogLevel.Error, _time).LowestFor("System.Net.Http"));
    }

    [Fact]
    public void A_level_lasts_from_a_minute_to_seven_days_and_a_second_one_for_the_same_category_replaces_the_first()
    {
        var levels = new LogLevels(LogLevel.Information, _time);
        Assert.Contains("1 minute to 7 days", Assert.Throws<LogLevelException>(() => levels.Set(null, LogLevel.Debug, TimeSpan.FromSeconds(30), "omar")).Message, StringComparison.Ordinal);
        Assert.Contains("logs: section", Assert.Throws<LogLevelException>(() => levels.Set(null, LogLevel.Debug, TimeSpan.FromDays(8), "omar")).Message, StringComparison.Ordinal);
        Assert.Throws<LogLevelException>(() => levels.Set("DbDataKit Runner", LogLevel.Debug, TimeSpan.FromHours(1), "omar"));

        levels.Set("DbDataKit.Runner", LogLevel.Debug, TimeSpan.FromHours(1), "omar");
        levels.Set("DbDataKit.Runner", LogLevel.Trace, TimeSpan.FromHours(2), "ana");
        var set = Assert.Single(levels.Current);
        Assert.Equal((LogLevel.Trace, "ana", _time.GetUtcNow().AddHours(2)), (set.Level, set.By, set.Until));
    }

    [Fact]
    public async Task An_administrator_sets_shows_and_clears_a_level_through_the_operations()
    {
        using var book = LogBook.Open(_folder, new LogSettings(Level: LogLevel.Warning), time: _time);
        var operations = new FailureOperations(book);

        var set = await Run(operations.LogLevelSet, _omar, new LogLevelSetInput("debug", "10m", "DbDataKit.Runner"));
        Assert.Equal("warning", set.Level);
        var line = Assert.Single(set.Set);
        Assert.Equal(("DbDataKit.Runner", "debug", "omar", _time.GetUtcNow().AddMinutes(10)), (line.Category, line.Level, line.By, line.Until));
        Assert.Contains("DbDataKit.Runner: debug until 2026-12-24 09:10:00Z, set by omar", FailureOperations.DescribeLevels(set), StringComparison.Ordinal);

        _time.Advance(TimeSpan.FromMinutes(5));
        Assert.Single((await Run(operations.LogLevelShow, _omar, new LogLevelShowInput())).Set);
        Assert.Empty((await Run(operations.LogLevelClear, _omar, new LogLevelClearInput("DbDataKit.Runner"))).Set);
        Assert.Equal(LogLevel.Warning, book.Levels.LowestFor("DbDataKit.Runner"));

        var none = await Assert.ThrowsAsync<OperationFailedException>(() => Run(operations.LogLevelClear, _omar, new LogLevelClearInput()));
        Assert.Equal(OperationFailures.NotFound, none.Reason);
        Assert.Contains("'loud' is not a level", (await Assert.ThrowsAsync<OperationFailedException>(() => Run(operations.LogLevelSet, _omar, new LogLevelSetInput("loud", "10m")))).Message, StringComparison.Ordinal);
        Assert.Contains("for is how long", (await Assert.ThrowsAsync<OperationFailedException>(() => Run(operations.LogLevelSet, _omar, new LogLevelSetInput("debug", "soon")))).Message, StringComparison.Ordinal);
        Assert.Contains("1 minute to 7 days", (await Assert.ThrowsAsync<OperationFailedException>(() => Run(operations.LogLevelSet, _omar, new LogLevelSetInput("debug", "30d")))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_level_operations_are_an_administrators()
    {
        var operations = new FailureOperations(null!);
        Assert.All(new Operation[] { operations.LogLevelShow, operations.LogLevelSet, operations.LogLevelClear }, o => Assert.Equal("admin", o.Needs.Single().Role));
        Assert.Equal(["log_level_show", "log_level_set", "log_level_clear"], new Operation[] { operations.LogLevelShow, operations.LogLevelSet, operations.LogLevelClear }.Select(o => o.ToolName));
    }
}
