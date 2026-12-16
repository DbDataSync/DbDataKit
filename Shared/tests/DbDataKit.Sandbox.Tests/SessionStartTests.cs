using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Sandbox.Tests;

/// <summary>How a session that keeps its name after a crash is started again: the remedies, the backing off and the notice that Windows must be restarted.</summary>
public sealed class SessionStartTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly SessionStartOptions Quick = new()
    {
        StartLimit = TimeSpan.FromSeconds(5),
        FirstWait = TimeSpan.FromMilliseconds(5),
        MaxWait = TimeSpan.FromMilliseconds(20),
        AttemptsBeforeRestartNeeded = 3,
        SlowRetry = TimeSpan.FromMilliseconds(30),
    };

    private static bool Taken(Exception e) => e is InvalidOperationException { Message: "taken" };

    [Fact]
    public async Task A_session_that_starts_is_returned_and_no_remedy_runs()
    {
        var ran = false;
        var remedy = new SessionRemedy("never", (_, _) =>
        {
            ran = true;
            return Task.FromResult(true);
        });
        var session = await SessionStart.StartAsync("s", () => "started", Taken, [remedy], Quick, NullLogger.Instance, null, Cancel);
        Assert.Equal("started", session);
        Assert.False(ran);
    }

    [Fact]
    public async Task A_taken_name_is_freed_by_the_first_remedy_that_works_and_the_later_remedies_do_not_run()
    {
        var taken = true;
        var order = new List<string>();
        var first = new SessionRemedy("first", (_, _) =>
        {
            order.Add("first");
            return Task.FromResult(true);
        });
        var second = new SessionRemedy("second", (_, _) =>
        {
            order.Add("second");
            taken = false;
            return Task.FromResult(true);
        });
        var third = new SessionRemedy("third", (_, _) =>
        {
            order.Add("third");
            return Task.FromResult(true);
        });
        var session = await SessionStart.StartAsync("s", () => taken ? throw new InvalidOperationException("taken") : "started", Taken, [first, second, third],
            Quick, NullLogger.Instance, null, Cancel);
        Assert.Equal("started", session);
        Assert.Equal(["first", "second"], order);
    }

    [Fact]
    public async Task When_nothing_frees_the_name_the_host_says_so_once_backs_off_and_clears_the_notice_when_the_session_starts()
    {
        var starts = 0;
        var notices = new List<string?>();
        var session = await SessionStart.StartAsync("s", () => ++starts < 12 ? throw new InvalidOperationException("taken") : "started", Taken,
            [new SessionRemedy("none", (_, _) => Task.FromResult(true))], Quick, NullLogger.Instance, notices.Add, Cancel);
        Assert.Equal("started", session);
        Assert.Equal(2, notices.Count);
        Assert.Contains("Windows must be restarted", notices[0], StringComparison.Ordinal);
        Assert.Null(notices[1]);
    }

    [Fact]
    public async Task A_remedy_that_throws_does_not_stop_the_next_one()
    {
        var taken = true;
        var boom = new SessionRemedy("boom", (_, _) => throw new InvalidOperationException("the command is missing"));
        var frees = new SessionRemedy("frees", (_, _) =>
        {
            taken = false;
            return Task.FromResult(true);
        });
        var session = await SessionStart.StartAsync("s", () => taken ? throw new InvalidOperationException("taken") : "started", Taken, [boom, frees],
            Quick, NullLogger.Instance, null, Cancel);
        Assert.Equal("started", session);
    }

    [Fact]
    public async Task A_start_that_never_returns_counts_as_a_failed_attempt()
    {
        var never = new ManualResetEventSlim();
        var starts = 0;
        try
        {
            var options = new SessionStartOptions
            {
                StartLimit = TimeSpan.FromMilliseconds(100),
                FirstWait = TimeSpan.FromMilliseconds(5),
                MaxWait = TimeSpan.FromMilliseconds(20),
                AttemptsBeforeRestartNeeded = 5,
            };
            var session = await SessionStart.StartAsync("s", () =>
            {
                if (Interlocked.Increment(ref starts) == 1) never.Wait();
                return "started";
            }, Taken, [], options, NullLogger.Instance, null, Cancel);
            Assert.Equal("started", session);
            Assert.Equal(2, starts);
        }
        finally
        {
            never.Set();
        }
    }
}
