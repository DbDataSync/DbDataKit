namespace DbDataKit.VmKeeper.Tests;

public sealed class WaitForTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void A_value_that_comes_after_some_looks_is_returned_and_the_waits_between_them_are_made()
    {
        var clock = new Clock();
        var looks = 0;
        var waits = new List<TimeSpan>();
        var found = WaitFor.Value(() => ++looks < 4 ? null : "ready", "Hyper-V", TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(2), clock, w => { waits.Add(w); clock.Now += w; });
        Assert.Equal("ready", found);
        Assert.Equal(Enumerable.Repeat(TimeSpan.FromSeconds(2), 3), waits);
    }

    [Fact]
    public void A_look_that_throws_is_taken_for_not_there_yet()
    {
        var clock = new Clock();
        var looks = 0;
        var found = WaitFor.Value(() => ++looks < 3 ? throw new InvalidOperationException("Sequence contains no elements") : "ready", "Hyper-V", TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(1), clock, w => clock.Now += w);
        Assert.Equal("ready", found);
    }

    [Fact]
    public void When_the_time_is_out_the_failure_names_what_did_not_answer_and_carries_the_last_exception()
    {
        var clock = new Clock();
        var failure = Assert.Throws<VmKeeperException>(() => WaitFor.Value<string>(() => throw new InvalidOperationException("no host system"), "Hyper-V's management service", TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(2), clock, w => clock.Now += w));
        Assert.Equal("Hyper-V's management service did not answer within 10 s.", failure.Message);
        Assert.Equal("no host system", failure.InnerException?.Message);
        var nothing = Assert.Throws<VmKeeperException>(() => WaitFor.Value<string>(() => null, "X", TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(2), clock, w => clock.Now += w));
        Assert.Null(nothing.InnerException);
    }
}
