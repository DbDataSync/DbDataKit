using DbDataKit.Config.Yaml;

namespace DbDataKit.Connections.Abstractions.Tests;

/// <summary>The <c>hosts:</c> section of an API connection (connection/2, kind http): the extra hosts, the deny entries and the hosts the sign-in goes to, read and checked by the loader, and how a host list decides.</summary>
public sealed class ConnectionHttpHostsTests
{
    private const string Api = "schema: connection/2\nkind: http\nname: vendor\nendpoint: https://api.vendor.com/v1\nsign_in: { method: api_key, key_secret: env:KEY }\n";

    private static ConnectionLoadResult Load(string hosts) => ConnectionDefinitionLoader.LoadConnectionOfAnyKind(Api + hosts, "connections/vendor.yml");

    private static string[] Problems(string yaml) => [.. ConnectionDefinitionLoader.LoadConnectionOfAnyKind(yaml, "connections/vendor.yml").Diagnostics.Where(d => d.Severity == ConfigSeverity.Error).Select(d => d.Message)];

    [Fact]
    public void An_api_connection_reads_its_extra_addresses_deny_entries_and_signed_in_addresses()
    {
        var result = Load("hosts:\n  extra: [\"https://files.vendor-cdn.net/exports/*\", \"https://*.blob.core.windows.net\", \"https://api2.vendor.com\"]\n  deny: [\"https://backup.blob.core.windows.net\"]\n  sign_in: [\"https://api2.vendor.com\"]\n");
        Assert.Empty(result.Diagnostics);
        var hosts = result.Definition!.Hosts!;
        Assert.Equal(["https://files.vendor-cdn.net/exports/*", "https://*.blob.core.windows.net", "https://api2.vendor.com"], hosts.Extra);
        Assert.Equal(["https://backup.blob.core.windows.net"], hosts.Deny);
        Assert.Equal(["https://api2.vendor.com"], hosts.SignIn);
    }

    [Theory]
    [InlineData("hosts:\n  extra: [files.vendor-cdn.net]\n", "hosts.extra[0]", "`files.vendor-cdn.net` is not an address pattern: write a scheme, a host and an optional port and path, such as `https://files.vendor-cdn.net/exports/*`")]
    [InlineData("hosts:\n  deny: [\"*.blob.core.windows.net\"]\n", "hosts.deny[0]", "is not an address pattern")]
    [InlineData("hosts:\n  extra: [\"https://files.vendor-cdn.net\"]\n  sign_in: [files.vendor-cdn.net]\n", "hosts.sign_in[0]", "is not an address pattern")]
    [InlineData("hosts:\n  extra: [\"ftp://files.vendor-cdn.net\"]\n", "hosts.extra[0]", "has the scheme `ftp`")]
    [InlineData("hosts:\n  extra: [\"https://files.vendor-cdn.net:99999\"]\n", "hosts.extra[0]", "has a port that is not a number")]
    [InlineData("hosts:\n  extra: [\"https://files.vendor-cdn.net/*/orders\"]\n", "hosts.extra[0]", "a `*` before its end")]
    [InlineData("hosts:\n  extra: [\"https://files.vendor-cdn.net/x?key=1\"]\n", "hosts.extra[0]", "a query")]
    [InlineData("hosts:\n  extra: [\"https://user@files.vendor-cdn.net\"]\n", "hosts.extra[0]", "holds a user name")]
    [InlineData("hosts:\n  extra: [\"https://files.vendor-cdn.net\", \"HTTPS://FILES.vendor-cdn.net:443/\"]\n", "hosts.extra[1]", "is listed twice")]
    [InlineData("hosts:\n  deny: [\"*\"]\n", "hosts.deny[0]", "`*` (any address) belongs only to `hosts.extra`")]
    [InlineData("hosts:\n  extra: [\"*\"]\n  sign_in: [\"*\"]\n", "hosts.sign_in[0]", "`*` (any address) belongs only to `hosts.extra`")]
    [InlineData("hosts:\n  extra: [\"https://*.vendor.com\", \"http://legacy.vendor.com:8080/feed/*\"]\n", "", "")]
    [InlineData("hosts:\n  deny: [\"https://*.vendor.com\"]\n", "hosts.deny[0]", "denies the endpoint's own address")]
    [InlineData("hosts:\n  deny: [\"https://api.vendor.com/v1/admin/*\"]\n", "", "")]
    [InlineData("hosts:\n  sign_in: [\"https://files.vendor-cdn.net\"]\n", "hosts.sign_in[0]", "is not an address the connection reaches")]
    [InlineData("hosts:\n  extra: [\"https://files.vendor-cdn.net/exports/*\"]\n  sign_in: [\"https://files.vendor-cdn.net\"]\n", "hosts.sign_in[0]", "is not an address the connection reaches")]
    [InlineData("hosts:\n  extra: [\"https://*.vendor-cdn.net\"]\n  sign_in: [\"https://eu.files.vendor-cdn.net/x/*\"]\n", "", "")]
    [InlineData("hosts:\n  sign_in: [\"https://api.vendor.com/v1/*\"]\n", "", "")]
    public void An_entry_that_is_not_a_full_address_pattern_is_refused_naming_the_entry_and_the_form(string hosts, string path, string expected)
    {
        var errors = Load(hosts).Diagnostics.Where(d => d.Severity == ConfigSeverity.Error).ToList();
        if (expected.Length == 0) Assert.Empty(errors);
        else Assert.Contains(errors, e => e.KeyPath == path && e.Message.Contains(expected, StringComparison.Ordinal));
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
    public void A_host_list_reaches_the_endpoint_and_the_addresses_its_patterns_cover_and_signs_in_to_the_marked_ones_only()
    {
        var list = new HttpHostList(new Uri("https://API.vendor.com/v1/"), new HttpHostsSpec
        {
            Extra = ["https://files.vendor-cdn.net/exports/*", "https://*.blob.core.windows.net", "http://legacy.vendor.com:8080/feed", "https://api.vendor.com/status"],
            Deny = ["https://backup.blob.core.windows.net"],
            SignIn = ["https://*.blob.core.windows.net"],
        });

        Assert.Equal(HttpHostVerdict.Allowed, list.Check(new Uri("https://api.vendor.com/v1/orders")));
        Assert.Equal(HttpHostVerdict.Allowed, list.Check(new Uri("https://api.vendor.com:8443/v1/orders")));
        Assert.Equal(HttpHostVerdict.Allowed, list.Check(new Uri("https://api.vendor.com/status?x=1")));
        Assert.Equal(HttpHostVerdict.OutsidePath, list.Check(new Uri("https://api.vendor.com/admin")));
        Assert.Equal(HttpHostVerdict.Scheme, list.Check(new Uri("http://api.vendor.com/v1/orders")));
        Assert.Equal(HttpHostVerdict.Allowed, list.Check(new Uri("https://files.vendor-cdn.net./exports/orders.csv")));
        Assert.Equal(HttpHostVerdict.NotListed, list.Check(new Uri("https://files.vendor-cdn.net/private/x")));
        Assert.Equal(HttpHostVerdict.NotListed, list.Check(new Uri("https://files.vendor-cdn.net:444/exports/orders.csv")));
        Assert.Equal(HttpHostVerdict.NotListed, list.Check(new Uri("http://files.vendor-cdn.net/exports/orders.csv")));
        Assert.Equal(HttpHostVerdict.Allowed, list.Check(new Uri("https://a.b.blob.core.windows.net/x")));
        Assert.Equal(HttpHostVerdict.NotListed, list.Check(new Uri("https://blob.core.windows.net/x")));
        Assert.Equal(HttpHostVerdict.NotListed, list.Check(new Uri("https://evilblob.core.windows.net/x")));
        Assert.Equal(HttpHostVerdict.Denied, list.Check(new Uri("https://backup.blob.core.windows.net/x")));
        Assert.Equal(HttpHostVerdict.Allowed, list.Check(new Uri("http://legacy.vendor.com:8080/feed")));
        Assert.Equal(HttpHostVerdict.NotListed, list.Check(new Uri("http://legacy.vendor.com:8080/feed/2")));
        Assert.Equal(HttpHostVerdict.NotListed, list.Check(new Uri("http://legacy.vendor.com/feed")));
        Assert.False(list.IsOpen);

        Assert.True(list.SignsIn(new Uri("https://api.vendor.com/v1/orders")));
        Assert.True(list.SignsIn(new Uri("orders", UriKind.Relative)));
        Assert.True(list.SignsIn(new Uri("https://acct.blob.core.windows.net/x")));
        Assert.False(list.SignsIn(new Uri("http://acct.blob.core.windows.net/x")));
        Assert.False(list.SignsIn(new Uri("https://files.vendor-cdn.net/exports/x")));
        Assert.True(list.SignsInHost("acct.blob.core.windows.net"));
        Assert.False(list.SignsInHost("files.vendor-cdn.net"));
    }

    [Fact]
    public void An_open_list_covers_any_https_address_but_a_denied_one()
    {
        var list = new HttpHostList(new Uri("https://api.example/v1/"), new HttpHostsSpec { Extra = ["*"], Deny = ["https://*.internal.example"] });
        Assert.True(list.IsOpen);
        Assert.Equal(HttpHostVerdict.Allowed, list.Check(new Uri("https://anywhere.example:8443/x")));
        Assert.Equal(HttpHostVerdict.NotListed, list.Check(new Uri("http://anywhere.example/x")));
        Assert.Equal(HttpHostVerdict.Denied, list.Check(new Uri("https://db.internal.example/x")));
    }
}
