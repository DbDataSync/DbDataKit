using DbDataKit.Web.Trust;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The relay's table for an ODBC proxy (<see cref="ServerProducts.OdbcProxyRoutes"/>): the proxy holds logins, so the console passes its screen's calls only, each for the role the proxy asks. The
/// table against a real proxy is <c>ProxySourcesThroughConsoleTests</c> of the console's server tests.
/// </summary>
public sealed class OdbcProxyRelayTableTests
{
    [Theory]
    [InlineData("dbdatakit-proxy-x64")]
    [InlineData("dbdatakit-proxy-x32")]
    public void A_proxy_gets_its_screens_calls_only_each_for_the_role_it_asks(string product)
    {
        Assert.True(ServerProducts.IsOdbcProxy(product));
        Assert.Equal(ServerRole.Viewer, ServerProducts.RouteOf(product, "GET", "api/v1/sources")!.Role);
        Assert.Equal(ServerRole.Viewer, ServerProducts.RouteOf(product, "GET", "api/v1/sources/sales")!.Role);
        Assert.Equal(ServerRole.Admin, ServerProducts.RouteOf(product, "PUT", "api/v1/sources/sales")!.Role);
        Assert.Equal(ServerRole.Admin, ServerProducts.RouteOf(product, "DELETE", "api/v1/sources/sales")!.Role);
        Assert.Equal(ServerRole.Admin, ServerProducts.RouteOf(product, "POST", "api/v1/sources/sales/test")!.Role);
        Assert.Equal(ServerRole.Admin, ServerProducts.RouteOf(product, "GET", "api/v1/audit?limit=20")!.Role);
        Assert.Equal(ServerRole.Admin, ServerProducts.RouteOf(product, "GET", "api/v1/failures/7f3a2c")!.Role);

        Assert.False(ServerProducts.Relayable(product, "GET", "api/v1/certificate"));
        Assert.False(ServerProducts.Relayable(product, "POST", "api/v1/key-rotation"));
        Assert.False(ServerProducts.Relayable(product, "PUT", "api/v1/sources/../secrets"));
        Assert.Contains("ODBC proxy", ServerProducts.RefusalFor(product, "Access proxy"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_proxys_products_are_its_programs()
    {
        Assert.Equal("dbdatakit-proxy-x64", ServerProducts.OdbcProxy64);
        Assert.Equal("dbdatakit-proxy-x32", ServerProducts.OdbcProxy32);
        Assert.False(ServerProducts.IsOdbcProxy(ServerProducts.Gateway));
    }
}
