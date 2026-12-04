using DbDataKit.Config.Yaml;

namespace DbDataKit.Connections.Abstractions.Tests;

/// <summary>The <c>hosts:</c> section of an API connection (connection/2, kind http): the extra hosts, the deny entries and the hosts the sign-in goes to, read and checked by the loader, and how a host list decides.</summary>
public sealed class ConnectionHttpHostsTests
{
    private const string Api = "schema: connection/2\nkind: http\nname: vendor\nendpoint: https://api.vendor.com/v1\nsign_in: { method: api_key, key_secret: env:KEY }\n";

    private static ConnectionLoadResult Load(string hosts) => ConnectionDefinitionLoader.LoadConnectionOfAnyKind(Api + hosts, "connections/vendor.yml");

    private static string[] Problems(string yaml) => [.. ConnectionDefinitionLoader.LoadConnectionOfAnyKind(yaml, "connections/vendor.yml").Diagnostics.Where(d => d.Severity == ConfigSeverity.Error).Select(d => d.Message)];

    [Fact]
    public void An_api_connection_reads_its_extra_hosts_deny_entries_and_signed_in_hosts()
    {
        var result = Load("hosts:\n  extra: [files.vendor-cdn.net, \"*.blob.core.windows.net\", api2.vendor.com]\n  deny: [backup.blob.core.windows.net]\n  sign_in: [api2.vendor.com]\n");
        Assert.Empty(result.Diagnostics);
        var hosts = result.Definition!.Hosts!;
        Assert.Equal(["files.vendor-cdn.net", "*.blob.core.windows.net", "api2.vendor.com"], hosts.Extra);
        Assert.Equal(["backup.blob.core.windows.net"], hosts.Deny);
        Assert.Equal(["api2.vendor.com"], hosts.SignIn);
    }

    [Theory]
    [InlineData("hosts:\n  extra: [\"https://files.vendor-cdn.net\"]\n", "is not a host name or a wildcard")]
    [InlineData("hosts:\n  extra: [\"files.vendor-cdn.net:8443\"]\n", "is not a host name or a wildcard")]
    [InlineData("hosts:\n  extra: [files.vendor-cdn.net, FILES.vendor-cdn.net]\n", "is listed twice")]
    [InlineData("hosts:\n  deny: [\"*\"]\n", "`*` (any host) belongs only to `hosts.extra`")]
    [InlineData("hosts:\n  extra: [\"*\"]\n  sign_in: [\"*\"]\n", "`*` (any host) belongs only to `hosts.extra`")]
    [InlineData("hosts:\n  extra: [\"*.vendor.com\"]\n", "")]
    [InlineData("hosts:\n  deny: [\"*.vendor.com\"]\n", "denies the endpoint's own host")]
    [InlineData("hosts:\n  sign_in: [files.vendor-cdn.net]\n", "is not a host the connection reaches")]
    [InlineData("hosts:\n  extra: [\"*.vendor-cdn.net\"]\n  sign_in: [\"*.example.com\"]\n", "is not a host the connection reaches")]
    public void A_host_entry_that_is_not_right_is_refused_with_the_reason(string hosts, string expected)
    {
        var problems = Problems(Api + hosts);
        if (expected.Length == 0) Assert.Empty(problems);
        else Assert.Contains(problems, p => p.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void Hosts_belong_to_an_api_connection_and_not_to_a_webhook_or_another_kind()
    {
        Assert.Contains(Problems("schema: connection/2\nkind: http\nname: hook\nendpoint: https://receiver.example.com/hooks\nwebhook: { format: signed }\nsign_in: { method: signed_webhook, key_secret: env:K }\nhosts: { extra: [a.example.com] }\n"),
            p => p.Contains("a webhook posts to its one address", StringComparison.Ordinal));
        Assert.Contains(Problems("schema: connection/2\nkind: s3\nname: drops\nendpoint: https://s3.eu-west-1.amazonaws.com\nobject_store: { bucket: drops }\nsign_in: { method: none }\nhosts: { extra: [a.example.com] }\n"),
            p => p.Contains("`hosts` belongs to the kind `http`", StringComparison.Ordinal));
        Assert.Contains(Problems("schema: connection/2\nname: wh\nengine: postgres\naddress: { host: db, database: d }\nhosts: { extra: [a.example.com] }\n"),
            p => p.Contains("`hosts` belongs to an outside kind", StringComparison.Ordinal));
    }

    [Fact]
    public void An_open_connection_reads_with_a_warning_that_says_where_it_opens()
    {
        var result = Load("hosts:\n  extra: [\"*\"]\n");
        Assert.True(result.Ok);
        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal((ConnectionDefinitionLoader.ReachesAnyHost, ConfigSeverity.Warning), (warning.Code, warning.Severity));
        Assert.Contains("connections.allow_any_host: true", warning.Message, StringComparison.Ordinal);
        Assert.True(HttpHostList.IsOpenSpec(result.Definition!.Hosts));
    }

    [Fact]
    public void A_host_list_reaches_the_endpoints_host_and_the_listed_ones_and_signs_in_to_the_marked_ones_only()
    {
        var list = new HttpHostList(new Uri("https://API.vendor.com/v1/"), new HttpHostsSpec { Extra = ["files.vendor-cdn.net", "*.blob.core.windows.net"], Deny = ["backup.blob.core.windows.net"], SignIn = ["*.blob.core.windows.net"] });

        Assert.Equal(HttpHostVerdict.Allowed, list.Check(new Uri("https://api.vendor.com/v1/orders")));
        Assert.Equal(HttpHostVerdict.Allowed, list.Check(new Uri("https://files.vendor-cdn.net./x")));
        Assert.Equal(HttpHostVerdict.Allowed, list.Check(new Uri("https://a.b.blob.core.windows.net/x")));
        Assert.Equal(HttpHostVerdict.NotListed, list.Check(new Uri("https://blob.core.windows.net/x")));
        Assert.Equal(HttpHostVerdict.NotListed, list.Check(new Uri("https://evilblob.core.windows.net/x")));
        Assert.Equal(HttpHostVerdict.Denied, list.Check(new Uri("https://backup.blob.core.windows.net/x")));
        Assert.Equal(HttpHostVerdict.Scheme, list.Check(new Uri("http://files.vendor-cdn.net/x")));
        Assert.False(list.IsOpen);

        Assert.True(list.SignsIn(new Uri("https://api.vendor.com/v1/orders")));
        Assert.True(list.SignsIn(new Uri("orders", UriKind.Relative)));
        Assert.True(list.SignsIn(new Uri("https://acct.blob.core.windows.net/x")));
        Assert.False(list.SignsIn(new Uri("https://files.vendor-cdn.net/x")));
    }
}
