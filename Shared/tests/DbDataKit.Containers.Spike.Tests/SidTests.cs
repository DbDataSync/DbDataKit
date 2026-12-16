using DbDataKit.Containers.Spike.Probe;

namespace DbDataKit.Containers.Spike.Tests;

public class SidTests
{
    [Fact]
    public void A_binary_sid_reads_as_text() =>
        Assert.Equal("S-1-5-21-1004336348-1177238915-682003330-512",
            Sids.ToText(Convert.FromHexString("010500000000000515000000dcf4dc3b833d2b46828ba62800020000")));
}
