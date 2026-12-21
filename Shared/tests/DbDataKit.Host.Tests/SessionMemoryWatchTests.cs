namespace DbDataKit.Host.Tests;

/// <summary>When the containers together fill the session's memory, and which of them is restarted.</summary>
public sealed class SessionMemoryWatchTests
{
    private static Dictionary<string, long> Use(long a, long b) => new() { ["gateway"] = a, ["runner"] = b };

    [Fact]
    public void The_container_using_the_most_is_named_after_three_looks_over_the_limit()
    {
        var watch = new SessionMemoryWatch();
        Assert.Null(watch.Look(Use(1000, 2700), 4000));
        Assert.Null(watch.Look(Use(1000, 2700), 4000));
        Assert.Equal("runner", watch.Look(Use(1000, 2700), 4000));
    }

    [Fact]
    public void A_look_under_the_limit_starts_the_count_again()
    {
        var watch = new SessionMemoryWatch();
        Assert.Null(watch.Look(Use(1000, 2700), 4000));
        Assert.Null(watch.Look(Use(1000, 2700), 4000));
        Assert.Null(watch.Look(Use(1000, 1000), 4000));
        Assert.Null(watch.Look(Use(1000, 2700), 4000));
        Assert.Null(watch.Look(Use(1000, 2700), 4000));
        Assert.Equal("runner", watch.Look(Use(1000, 2700), 4000));
    }

    [Fact]
    public void No_containers_or_no_session_size_name_nothing()
    {
        var watch = new SessionMemoryWatch(samples: 1);
        Assert.Null(watch.Look(new Dictionary<string, long>(), 4000));
        Assert.Null(watch.Look(Use(5000, 5000), 0));
    }
}
