using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Sandbox.Tests;

/// <summary>The time limit on a platform call, and the order and limits of a session's end.</summary>
public sealed class SessionStopTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_call_that_never_returns_gives_up_after_its_limit_and_does_not_block_the_caller()
    {
        var never = new ManualResetEventSlim();
        try
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            var e = await Assert.ThrowsAsync<PlatformCallTimeoutException>(() =>
                PlatformCalls.RunAsync("a call that hangs", () => never.Wait(), TimeSpan.FromMilliseconds(200), Cancel));
            Assert.Equal("a call that hangs", e.What);
            Assert.True(started.Elapsed < TimeSpan.FromSeconds(5));
        }
        finally
        {
            never.Set();
        }
    }

    [Fact]
    public async Task A_call_that_throws_throws_the_same_error_to_the_caller()
    {
        var thrown = new InvalidOperationException("the platform said no");
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => PlatformCalls.RunAsync<int>("a call that fails", () => throw thrown, TimeSpan.FromSeconds(5), Cancel));
        Assert.Same(thrown, e);
    }

    [Fact]
    public async Task A_session_ends_in_the_order_streams_stop_delete_terminate_release()
    {
        var order = new List<string>();
        var plan = new SessionStopPlan
        {
            CloseStreams = () => order.Add("streams"),
            Containers = [new("a", () => order.Add("stop a"), () => order.Add("delete a")), new("b", () => order.Add("stop b"), () => order.Add("delete b"))],
            Terminate = () => order.Add("terminate"),
            Release = () => order.Add("release"),
        };
        var result = await SessionStop.RunAsync(plan, NullLogger.Instance, Cancel);
        Assert.Equal(["streams", "stop a", "stop b", "delete a", "delete b", "terminate", "release"], order);
        Assert.False(result.Left);
        Assert.All(result.Steps, s => Assert.Equal("ok", s.Outcome));
    }

    [Fact]
    public async Task A_terminate_that_hangs_leaves_the_session_and_is_not_followed_by_a_release()
    {
        var never = new ManualResetEventSlim();
        var released = false;
        try
        {
            var plan = new SessionStopPlan
            {
                CloseStreams = () => { },
                Terminate = () => never.Wait(),
                Release = () => released = true,
                EndLimit = TimeSpan.FromMilliseconds(200),
            };
            var result = await SessionStop.RunAsync(plan, NullLogger.Instance, Cancel);
            Assert.True(result.Left);
            Assert.False(released);
            Assert.Contains(("terminate", "timed out"), result.Steps);
        }
        finally
        {
            never.Set();
        }
    }

    [Fact]
    public async Task A_stop_that_hangs_skips_the_calls_into_the_session_but_still_ends_it()
    {
        var never = new ManualResetEventSlim();
        var calls = new List<string>();
        try
        {
            var plan = new SessionStopPlan
            {
                CloseStreams = () => calls.Add("streams"),
                Containers = [new("a", () => never.Wait(), () => calls.Add("delete a")), new("b", () => calls.Add("stop b"), () => calls.Add("delete b"))],
                Terminate = () => calls.Add("terminate"),
                Release = () => calls.Add("release"),
                StepLimit = TimeSpan.FromMilliseconds(200),
            };
            var result = await SessionStop.RunAsync(plan, NullLogger.Instance, Cancel);
            Assert.Equal(["streams", "terminate", "release"], calls);
            Assert.False(result.Left);
            Assert.Contains(("stop b", "skipped: the session did not answer"), result.Steps);
        }
        finally
        {
            never.Set();
        }
    }

    [Fact]
    public async Task A_step_that_fails_does_not_stop_the_steps_after_it()
    {
        var calls = new List<string>();
        var plan = new SessionStopPlan
        {
            CloseStreams = () => throw new InvalidOperationException("a stream was already closed"),
            Containers = [new("a", () => calls.Add("stop a"), () => calls.Add("delete a"))],
            Terminate = () => calls.Add("terminate"),
            Release = () => calls.Add("release"),
        };
        var result = await SessionStop.RunAsync(plan, NullLogger.Instance, Cancel);
        Assert.Equal(["stop a", "delete a", "terminate", "release"], calls);
        Assert.False(result.Left);
        Assert.Contains(result.Steps, s => s.Step == "close streams" && s.Outcome.Contains("already closed", StringComparison.Ordinal));
    }
}
