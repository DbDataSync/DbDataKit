using DbDataKit.Testing.State;
using System.Net;
using DbDataKit.Hosting;
using DbDataKit.Identity;
using DbDataKit.Web.Trust;
using DbDataKit.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Apps.Tests;

/// <summary>
/// Routing by host binding: a request at a bound name is the bound instance's at the name's root, under the listener's base path when one is set; the module's own paths (<c>/apps/-/...</c>) answer on every name and every instance's on a name nothing is bound to; an
/// `origin: own` app is served only at the names bound to it; at a bound name the module's paths of any instance the bound one's page does not draw answer 404; a name from a listed proxy's X-Forwarded-Host and X-Forwarded-Prefix routes the request and one from anywhere else does not; a binding added or removed is routed at once;
/// the session cookie's path at a bound name is the path the instance is served at there.
/// </summary>
public sealed class AppAddressingTests : IAsyncLifetime
{
    private readonly TestStateDatabase state = TestStateDatabase.Create();
    private AppInstanceStore store = null!;
    private List<HostBinding> bound = null!;
    private AppBindings bindings = null!;
    private WebApplication app = null!;

    public async ValueTask InitializeAsync()
    {
        var definitions = new DefinitionStore(state.Open([DefinitionsModule.Module]));
        store = new AppInstanceStore(definitions);
        store.PublishApp("schemaVersion: 1\nname: notes\nversion: 1.0.0\nviews: [views/home.yaml]\n", "ada");
        store.PublishApp("schemaVersion: 1\nname: sovereign\nversion: 1.0.0\nentry: src/main.ts\norigin: own\n", "ada");
        store.Save(new AppInstance("acme", "notes"), "ada");
        store.Save(new AppInstance("contoso", "notes"), "ada");
        store.Save(new AppInstance("plain", "notes"), "ada");
        store.Save(new AppInstance("own", "sovereign"), "ada");
        store.Save(new AppInstance("lonely", "sovereign"), "ada");
        store.PublishApp("schemaVersion: 1\nname: sovereign\nversion: 1.0.1\nentry: src/main.ts\norigin: own\n", "ada", "test");
        store.Save(new AppInstance("own-fix", "sovereign", Channel: "test", Previews: "own"), "ada");
        store.PublishApp("schemaVersion: 1\nname: hub\nversion: 1.0.0\nkind: portal\nportal:\n  mounts: [{app: contoso, path: /reports/}, {app: plain, path: /side/}]\n  slots: {aside: plain}\n", "ada");
        store.Save(new AppInstance("hub", "hub"), "ada");
        store.Save(new AppInstance("framed", "notes", Settings: new Dictionary<string, string> { ["portal"] = "hub" }), "ada");
        bound = [new("acme.apps.test", "acme"), new("reports.contoso.test", "contoso"), new("own.apps.test", "own"), new("hub.apps.test", "hub"), new("framed.apps.test", "framed")];
        bindings = new AppBindings(() => new HostBindingList([.. bound]));
        app = await StartAsync(ForwardedHeadersPolicy.Parse(["127.0.0.1"]));
    }

    /// <summary>A listener on loopback with the trusted proxies in front of the routing, as a Gateway's listener has them.</summary>
    private async Task<WebApplication> StartAsync(ForwardedHeadersPolicy proxies, string basePath = "")
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        var started = builder.Build();
        started.UseTrustedProxies(proxies);
        started.UseAppAddresses(bindings, store, basePath);
        started.UseRouting();
        started.MapGet("/apps/-/shell.js", () => "shell");
        started.MapGet("/apps/{instance}/{**rest}", (HttpContext c, string instance, string? rest) =>
            $"instance={instance} rest={rest} path={c.Request.Path} public={AppAddressing.PublicPath(c)} bound={AppAddressing.Of(c)?.Binding?.Instance} cookie={AppAddressing.CookiePath(c)}");
        started.MapFallback((HttpContext c) => $"fallback path={c.Request.Path}");
        await started.StartAsync();
        return started;
    }

    public async ValueTask DisposeAsync()
    {
        await app.DisposeAsync();
        state.Dispose();
    }

    private static async Task<string> Get(WebApplication at, string host, string path, params (string, string)[] headers)
    {
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, at.Urls.First() + path);
        request.Headers.Host = host;
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        using var response = await client.SendAsync(request);
        return (int)response.StatusCode + " " + await response.Content.ReadAsStringAsync();
    }

    private Task<string> Get(string host, string path, params (string, string)[] headers) => Get(app, host, path, headers);

    [Fact]
    public async Task A_bound_name_serves_its_instance_at_its_root_and_every_other_path_outside_the_module_is_the_apps()
    {
        Assert.Equal("200 instance=acme rest= path=/apps/acme/ public=/ bound=acme cookie=/", await Get("acme.apps.test", "/"));
        Assert.Equal("200 instance=acme rest=_app/main.js path=/apps/acme/_app/main.js public=/_app/main.js bound=acme cookie=/", await Get("acme.apps.test", "/_app/main.js"));
        Assert.Equal("200 instance=contoso rest=planning/a path=/apps/contoso/planning/a public=/planning/a bound=contoso cookie=/", await Get("reports.contoso.test", "/planning/a"));
        // a name nothing is bound to is served as before: its module paths answer, the rest falls through
        Assert.Equal("200 instance=plain rest= path=/apps/plain/ public=/apps/plain/ bound= cookie=/apps/", await Get("apps.test", "/apps/plain/"));
        Assert.Equal("200 fallback path=/anything", await Get("apps.test", "/anything"));
    }

    [Fact]
    public async Task A_bound_name_serves_its_own_instance_and_the_modules_own_paths_under_the_module_and_no_other_instance()
    {
        Assert.StartsWith("200 instance=acme rest=_app/", await Get("acme.apps.test", "/apps/acme/_app/"));
        Assert.StartsWith("200 instance=acme rest=api/v1/token", await Get("acme.apps.test", "/apps/acme/api/v1/token"));
        Assert.Equal("200 shell", await Get("acme.apps.test", "/apps/-/shell.js"));
        // the session cookie at a bound name reaches every path there, so another instance's page, token and data answer 404, as do its bundle and about page
        foreach (var path in new[] { "/apps/contoso/", "/apps/contoso", "/apps/contoso/api/v1/token", "/apps/contoso/api/v1/storage", "/apps/contoso/api/v1/data/models/m/entities/e/rows", "/apps/contoso/_app/index.html", "/apps/contoso/about", "/apps/%63ontoso/" })
            Assert.Equal("404 No such page at this address.", await Get("acme.apps.test", path));
        // the preview of an instance is served at the names nothing is bound to, never at a bound name
        Assert.StartsWith("404", await Get("own.apps.test", "/apps/own-fix/"));
        // a name nothing is bound to serves every instance under the module
        Assert.StartsWith("200 instance=contoso rest=api/v1/token", await Get("apps.test", "/apps/contoso/api/v1/token"));
        Assert.StartsWith("200 instance=acme", await Get("apps.test", "/apps/acme/"));
    }

    [Fact]
    public async Task A_portal_at_a_bound_name_serves_the_instances_it_mounts_and_puts_in_slots_and_an_instance_it_frames_gets_its_slots_and_its_bundle()
    {
        Assert.StartsWith("200 instance=hub rest=reports/", await Get("hub.apps.test", "/reports/"));
        Assert.StartsWith("200 instance=contoso rest=api/v1/token", await Get("hub.apps.test", "/apps/contoso/api/v1/token"));
        Assert.StartsWith("200 instance=plain rest=_app/", await Get("hub.apps.test", "/apps/plain/_app/"));
        Assert.StartsWith("404", await Get("hub.apps.test", "/apps/acme/"));
        // an instance whose `portal` setting names the hub draws the hub's logo from its bundle and the hub's slots, and nothing else of the hub's or its mounts'
        Assert.StartsWith("200 instance=hub rest=_app/logo.png", await Get("framed.apps.test", "/apps/hub/_app/logo.png"));
        Assert.StartsWith("200 instance=plain rest=api/v1/token", await Get("framed.apps.test", "/apps/plain/api/v1/token"));
        Assert.StartsWith("404", await Get("framed.apps.test", "/apps/hub/api/v1/token"));
        Assert.StartsWith("404", await Get("framed.apps.test", "/apps/hub/"));
        Assert.StartsWith("404", await Get("framed.apps.test", "/apps/contoso/"));
    }

    [Fact]
    public async Task An_instance_a_portal_frames_has_no_menu_links_into_the_portal_at_its_bound_name()
    {
        store.PublishApp("schemaVersion: 1\nname: hub\nversion: 1.0.1\nkind: portal\nportal:\n  mounts: [{app: contoso, path: /reports/}, {app: plain, path: /side/}]\n  navigation: [{app: contoso, label: Reports}, {link: \"https://example.com/help\", label: Help}]\n", "ada");
        var sessions = new AppSessions();
        var identity = new HomeIdentity("u1", "Ada", null, [], new[] { "framed", "contoso", "hub" }.ToDictionary(i => AppInstanceAudience.Of(i), i => (IReadOnlyList<string>)["viewer"]));
        var cookie = AppsEndpoints.SessionCookie + "=" + sessions.Create(identity).Id;

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        await using var served = builder.Build();
        served.UseAppAddresses(bindings, store);
        served.UseRouting();
        var client = new OpenIdClient(new OpenIdClientOptions("https://home.example.invalid", "apps", null, "https://apps.test/apps/-/callback"), new HttpClient());
        served.MapApps(store, new AppSite(store), client, sessions);
        await served.StartAsync();

        var bound = await Get(served, "framed.apps.test", "/", ("Cookie", cookie));
        Assert.StartsWith("200", bound);
        Assert.Contains(">Help</a>", bound);
        Assert.DoesNotContain("/apps/hub/reports/", bound);
        Assert.Contains("href=\"/apps/hub/reports/\"", await Get(served, "apps.test", "/apps/framed/", ("Cookie", cookie)));
    }

    [Fact]
    public async Task Under_a_base_path_a_bound_names_app_is_under_it_and_its_cookie_is_limited_to_it()
    {
        await using var based = await StartAsync(ForwardedHeadersPolicy.Parse(["127.0.0.1"]), "/data");
        Assert.Equal("200 instance=acme rest=x path=/apps/acme/x public=/data/x bound=acme cookie=/data/", await Get(based, "acme.apps.test", "/data/x"));
        Assert.StartsWith("200 instance=acme rest= path=/apps/acme/ public=/data/", await Get(based, "acme.apps.test", "/data/"));
        Assert.StartsWith("404", await Get(based, "acme.apps.test", "/x"));
    }

    [Fact]
    public async Task An_app_of_origin_own_is_served_at_its_names_and_never_at_another_name()
    {
        Assert.StartsWith("200 instance=own", await Get("own.apps.test", "/"));
        Assert.StartsWith("200 instance=own", await Get("own.apps.test", "/apps/own/_app/"));
        var refused = await Get("apps.test", "/apps/own/_app/");
        Assert.StartsWith("404", refused);
        Assert.Contains("https://own.apps.test/", refused);
        Assert.StartsWith("404", await Get("acme.apps.test", "/apps/own/"));
        var unbound = await Get("apps.test", "/apps/lonely/");
        Assert.StartsWith("404", unbound);
        Assert.Contains("none is bound to it", unbound);
        // its preview has no names and is served at its address under the module
        Assert.StartsWith("200 instance=own-fix", await Get("apps.test", "/apps/own-fix/"));
    }

    [Fact]
    public async Task A_forwarded_host_and_prefix_from_a_listed_proxy_route_the_request()
    {
        // the loopback client is the listed proxy: the name and prefix it forwards are the browser's
        Assert.Equal("200 instance=acme rest=x path=/apps/acme/x public=/x bound=acme cookie=/", await Get("apps.test", "/x", ("X-Forwarded-Host", "acme.apps.test")));
        Assert.Equal("200 instance=contoso rest=a path=/apps/contoso/a public=/planning/a bound=contoso cookie=/planning/", await Get("apps.test", "/a", ("X-Forwarded-Host", "reports.contoso.test"), ("X-Forwarded-Prefix", "/planning")));
    }

    [Fact]
    public async Task A_forwarded_host_and_prefix_from_an_address_that_is_not_listed_are_ignored()
    {
        await using var other = await StartAsync(ForwardedHeadersPolicy.Parse(["10.0.0.0/8"]));
        Assert.Equal("200 fallback path=/x", await Get(other, "apps.test", "/x", ("X-Forwarded-Host", "acme.apps.test")));
        Assert.Equal("200 fallback path=/a", await Get(other, "apps.test", "/a", ("X-Forwarded-Host", "reports.contoso.test"), ("X-Forwarded-Prefix", "/planning")));
    }

    [Fact]
    public async Task A_binding_added_or_removed_is_routed_at_the_next_request()
    {
        Assert.Equal("200 fallback path=/", await Get("late.apps.test", "/"));
        bound.Add(new HostBinding("late.apps.test", "plain"));
        Assert.StartsWith("200 instance=plain", await Get("late.apps.test", "/"));
        bound.RemoveAt(bound.Count - 1);
        Assert.Equal("200 fallback path=/", await Get("late.apps.test", "/"));
    }
}
