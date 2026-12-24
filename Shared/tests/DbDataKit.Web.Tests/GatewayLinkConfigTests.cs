using DbDataKit.Web.Trust;

namespace DbDataKit.Web.Tests;

/// <summary>The Runner group a Gateway group is linked with (<c>gateway/link.yaml</c>): addresses of one Runner group, and a check that names the file.</summary>
public sealed class GatewayLinkConfigTests
{
    private const string Header = "schema: gateway-link/1\n";

    [Fact]
    public void The_addresses_of_one_runner_group_read()
    {
        var text = Header + "runners:\n  - runner/eu https://runner-a.example.com:7840\n  - runner/eu https://runner-b.example.com:7840\n";

        Assert.Null(GatewayLinkConfig.Check(text, GatewayLinkConfig.FileName));
        var addresses = GatewayLinkConfig.Addresses(["runner/eu https://runner-a.example.com:7840", "runner/eu https://runner-b.example.com:7840"]);
        Assert.Equal(["eu", "eu"], addresses.Select(a => a.Group));
        Assert.Equal("runner-b.example.com", addresses[1].Url.Host);
    }

    [Fact]
    public void A_file_with_no_runner_group_is_a_gateway_group_with_no_link()
    {
        Assert.Null(GatewayLinkConfig.Check(Header, GatewayLinkConfig.FileName));
        Assert.Empty(GatewayLinkConfig.Addresses(null));
    }

    [Fact]
    public void Another_kinds_address_or_two_runner_groups_are_refused_naming_the_file()
    {
        var gateway = GatewayLinkConfig.Check(Header + "runners:\n  - gateway/edge https://gw.example.com:7810\n", GatewayLinkConfig.FileName);
        Assert.NotNull(gateway);
        Assert.StartsWith("gateway/link.yaml: an entry in `runners` is not a Runner group's address", gateway, StringComparison.Ordinal);

        var two = GatewayLinkConfig.Check(Header + "runners:\n  - runner/eu https://a.example.com:7840\n  - runner/us https://b.example.com:7840\n", GatewayLinkConfig.FileName);
        Assert.Equal("gateway/link.yaml: `runners` names the Runner groups eu and us; a Gateway group is linked with one Runner group, so keep the entries of one.", two);
    }

    [Fact]
    public void A_file_of_another_format_is_refused()
    {
        Assert.NotNull(GatewayLinkConfig.Check("schema: gateway-link/2\n", GatewayLinkConfig.FileName));
    }
}
