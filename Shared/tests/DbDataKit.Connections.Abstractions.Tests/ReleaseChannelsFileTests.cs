using DbDataKit.Connections.Bindings;
using DbDataKit.Dialect;
using Xunit;

namespace DbDataKit.Connections.Abstractions.Tests;

public class ReleaseChannelsFileTests
{
    private const string Live = """
        schema: channels/1
        channels:
          live-eu: { production: true }
          live-us: { production: true }
          test-us: { reads_from: live-us }
        """;

    [Fact]
    public void A_list_with_two_production_channels_reads_and_writes_back_the_same()
    {
        var list = ReleaseChannelsFile.Parse(Live, "channels.yaml");
        Assert.Equal(["live-eu", "live-us"], list.ProductionChannels);
        Assert.Equal("live-us", list.ReadsFrom("test-us"));
        var again = ReleaseChannelsFile.Parse(ReleaseChannelsFile.Write(list), "channels.yaml");
        Assert.Equal(list.ToString(), again.ToString());
    }

    [Theory]
    [InlineData("schema: channels/2\nchannels:\n  prod: { production: true }\n", "channels/2")]
    [InlineData("schema: channels/1\nchannels:\n  prod: { production: yes }\n", "line 3")]
    [InlineData("schema: channels/1\nchannels:\n  prod: { production: true, colour: red }\n", "colour")]
    [InlineData("schema: channels/1\nchannels:\n  dev: {}\n", "production")]
    [InlineData("schema: channels/1\nchannels:\n  a: { production: true }\n  b: { production: true }\n  c: {}\n", "'c'")]
    [InlineData("schema: channels/1\nchannels:\n  prod: { production: true }\n  dev: { reads_from: nowhere }\n", "nowhere")]
    [InlineData("channels:\n  prod: { production: true }\n", "schema")]
    public void A_file_that_breaks_a_rule_fails_naming_the_file_and_what_is_wrong(string text, string named)
    {
        var ex = Assert.Throws<ReleaseChannelListException>(() => ReleaseChannelsFile.Parse(text, "servers/r-1/channels.yaml"));
        Assert.Contains("channels.yaml", ex.Message, StringComparison.Ordinal);
        Assert.Contains(named, ex.Message, StringComparison.Ordinal);
        Assert.NotNull(ReleaseChannelsFile.Check(text, "channels.yaml"));
    }

    [Fact]
    public void A_folder_with_no_file_has_a_new_installs_list_and_a_changed_file_is_read_again()
    {
        var folder = Directory.CreateTempSubdirectory("channels-").FullName;
        try
        {
            var source = new ReleaseChannelsSource(folder);
            Assert.Equal(ReleaseChannelList.Default.ToString(), source.Current.ToString());
            File.WriteAllText(Path.Combine(folder, ReleaseChannelsFile.FileName), Live);
            Assert.True(source.Current.IsProduction("live-us"));
            File.WriteAllText(Path.Combine(folder, ReleaseChannelsFile.FileName), "schema: channels/1\nchannels:\n  dev: {}\n");
            Assert.Throws<ReleaseChannelListException>(() => source.Current);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
