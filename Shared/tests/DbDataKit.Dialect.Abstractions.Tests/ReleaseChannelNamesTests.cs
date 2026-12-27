using DbDataKit.Dialect;
using Xunit;

namespace DbDataKit.Dialect.Abstractions.Tests;

public class ReleaseChannelNamesTests
{
    [Fact]
    public void Only_the_production_name_itself_is_production()
    {
        Assert.True(ReleaseChannelNames.IsProduction(ReleaseChannelNames.Production));
        Assert.False(ReleaseChannelNames.IsProduction(null));
        Assert.False(ReleaseChannelNames.IsProduction("dev"));
        // a channel name is compared as written: the Runner and the bindings refuse a name that is not lower case, so `Prod` is never production
        Assert.False(ReleaseChannelNames.IsProduction("Prod"));
        Assert.False(ReleaseChannelNames.IsProduction(" prod"));
    }
}
