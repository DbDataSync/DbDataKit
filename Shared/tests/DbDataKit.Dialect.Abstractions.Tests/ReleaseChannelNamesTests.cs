using DbDataKit.Dialect;
using Xunit;

namespace DbDataKit.Dialect.Abstractions.Tests;

public class ReleaseChannelNamesTests
{
    // an install whose production channels are live-eu and live-us, with no channel named prod
    private static readonly ReleaseChannelList Live = ReleaseChannelList.Create([("live-eu", ChannelKinds.Production, null), ("live-us", ChannelKinds.Production, null), ("test-eu", ChannelKinds.Test, ["live-eu"]), ("test-us", ChannelKinds.Test, ["live-us"])]);

    [Fact]
    public void A_new_installs_list_has_prod_as_its_one_production_channel()
    {
        var list = ReleaseChannelList.Default;
        Assert.True(ReleaseChannelNames.IsProduction(list, ReleaseChannelNames.Production));
        Assert.False(ReleaseChannelNames.IsProduction(list, null));
        Assert.False(ReleaseChannelNames.IsProduction(list, "dev"));
        // a channel name is compared as written: `Prod` is not on the list, so it is never production
        Assert.False(ReleaseChannelNames.IsProduction(list, "Prod"));
        Assert.False(ReleaseChannelNames.IsProduction(list, " prod"));
        Assert.Equal(ReleaseChannelNames.Production, list.ReadsFrom("test"));
        Assert.Equal(ReleaseChannelNames.Production, list.ChannelWhenNoneNamed());
    }

    [Fact]
    public void Production_is_the_setting_of_the_list_and_several_channels_may_have_it()
    {
        Assert.True(ReleaseChannelNames.IsProduction(Live, "live-eu"));
        Assert.True(ReleaseChannelNames.IsProduction(Live, "live-us"));
        Assert.False(ReleaseChannelNames.IsProduction(Live, "test-us"));
        Assert.False(ReleaseChannelNames.IsProduction(Live, ReleaseChannelNames.Production));
        Assert.Equal(["live-eu", "live-us"], Live.ProductionChannels);
        Assert.Equal("live-us", Live.ReadsFrom("test-us"));
        Assert.Null(Live.ReadsFrom("live-eu"));   // a production channel reads from none
    }

    [Fact]
    public void A_call_that_names_no_channel_fails_naming_the_channels_when_the_list_has_no_prod()
    {
        Assert.Null(Live.ChannelWhenNoneNamedOrNull());
        var ex = Assert.Throws<ReleaseChannelListException>(() => Live.ChannelWhenNoneNamed());
        Assert.Contains("live-eu", ex.Message, StringComparison.Ordinal);
        Assert.Contains("test-us", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_read_slot_falls_back_to_the_first_production_channel_may_read_names_and_to_none_without_one()
    {
        var list = ReleaseChannelList.Create([("main", ChannelKinds.Production, null), ("qa", ChannelKinds.Test, ["try", "main"]), ("try", ChannelKinds.Development, null)]);
        Assert.Equal("main", list.ReadsFrom("qa"));
        Assert.Null(list.ReadsFrom("try"));      // may_read names no production channel: no fallback
        Assert.Null(list.ReadsFrom("main"));
        Assert.Equal(ChannelKinds.Development, list.KindOf("try"));
        Assert.Equal(["try", "main"], list.Find("qa")!.MayRead);
    }

    [Fact]
    public void Production_follows_the_kind_whatever_the_channels_name()
    {
        var list = ReleaseChannelList.Create([("main", ChannelKinds.Production, null), ("prod", ChannelKinds.Test, ["main"])]);
        Assert.True(list.IsProduction("main"));
        Assert.False(list.IsProduction(ReleaseChannelNames.Production));
        Assert.Equal(ReleaseChannelNames.Production, list.ChannelWhenNoneNamed());
    }

    [Theory]
    [InlineData("no production channel")]
    [InlineData("a bad name")]
    [InlineData("twice")]
    [InlineData("an unknown kind")]
    [InlineData("may read a channel not on the list")]
    [InlineData("may read itself")]
    public void A_list_that_breaks_a_rule_fails(string what)
    {
        (string, string, IReadOnlyList<string>?)[] channels = what switch
        {
            "no production channel" => [("dev", ChannelKinds.Development, null)],
            "a bad name" => [("Live", ChannelKinds.Production, null)],
            "twice" => [("prod", ChannelKinds.Production, null), ("prod", ChannelKinds.Test, null)],
            "an unknown kind" => [("prod", ChannelKinds.Production, null), ("qa", "staging", null)],
            "may read a channel not on the list" => [("prod", ChannelKinds.Production, null), ("dev", ChannelKinds.Development, ["nowhere"])],
            _ => [("prod", ChannelKinds.Production, ["prod"])],
        };
        Assert.Throws<ReleaseChannelListException>(() => ReleaseChannelList.Create(channels));
    }

    [Fact]
    public void The_screens_order_puts_the_production_channels_first()
    {
        var names = new[] { "zz", "test-us", "live-us", "test-eu", "live-eu" }.OrderBy(Live.ListOrder).ThenBy(n => n, StringComparer.Ordinal);
        Assert.Equal(["live-eu", "live-us", "test-eu", "test-us", "zz"], names);
    }

    [Theory]
    [InlineData("prod", true)]
    [InlineData("live-eu_2", true)]
    [InlineData("Prod", false)]
    [InlineData("-x", false)]
    [InlineData("", false)]
    public void A_channel_name_follows_one_rule(string name, bool ok)
    {
        Assert.Equal(ok, ReleaseChannelNames.IsChannelName(name));
        Assert.Equal(ok, ReleaseChannelNames.ChannelNameProblem(name) is null);
    }
}
