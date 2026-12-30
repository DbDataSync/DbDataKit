using System.Text.Json.Nodes;
using DbDataKit.Apps;
using DbDataKit.Identity;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Management;
using DbDataGateway.Server.Serving;
using DbDataGateway.Server.Tls;
using DbDataGateway.Tests.Support;

namespace DbDataGateway.Tests.Config;

/// <summary>
/// The host bindings at the Gateway: the management call saves only bindings whose name is on the host-name list and whose instance is published, a binding whose name leaves the list is not served, a folder the console sends is
/// checked against the list beside it, an instance a name is bound to is not removed, and each bound name is a redirect URI of its instance's OpenID client while it is bound.
/// </summary>
public sealed class HostBindingsManagementTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "gw-bindings-" + Guid.NewGuid().ToString("N")[..8]);
    private HostNameList names = new([new HostNameEntry("sales.example.com"), new HostNameEntry("*.apps.example.com")]);
    private readonly HashSet<string> instances = ["acme", "globex"];
    private readonly ListAudit audit = new();
    private readonly GatewayHostNames hostNames;
    private readonly GatewayHostBindings bindings;
    private readonly List<string> changed = [];

    public HostBindingsManagementTests()
    {
        Directory.CreateDirectory(Path.Combine(folder, "gateway"));
        hostNames = new GatewayHostNames(folder);
        bindings = new GatewayHostBindings(folder, hostNames);
    }

    public void Dispose()
    {
        try { Directory.Delete(folder, true); } catch (IOException) { }
    }

    private sealed class ListAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];
        public void Append(AuditEntry entry) => Entries.Add(entry);
        public IReadOnlyList<AuditEntry> Read(int limit = 100) => Entries;
    }

    private GatewayHostBindingsManagement Management() => new(bindings, () => names, name => instances.Contains(name) ? null : "it is not a published app instance; save the instance first, or bind the name to another.", audit, changed: touched => changed.AddRange(touched));

    [Fact]
    public void With_the_identity_home_elsewhere_GET_lists_the_callback_of_each_served_name_and_the_client_to_add_it_to()
    {
        var elsewhere = new SignInElsewhere("https://identity.example.com/-/identity", "apps-host", new Uri("https://localhost:7820/-/apps/"));
        GatewayHostBindingsManagement Served(SignInElsewhere? sign) => new(bindings, () => names, _ => null, audit, elsewhere: () => sign);
        Served(elsewhere).Handle("PUT", Body(("sales.example.com", "acme"), ("north.apps.example.com", "globex")), ManagementCaller.Local("ada"));

        var sign = Served(elsewhere).Handle("GET", null, ManagementCaller.Local("ada")).Body["sign_in"]!;
        Assert.Equal("https://identity.example.com/-/identity", (string)sign["home"]!);
        Assert.Equal("apps-host", (string)sign["client_id"]!);
        Assert.False((bool)sign["other_group"]!);
        Assert.True((bool)Served(elsewhere with { OtherGroup = true }).Handle("GET", null, ManagementCaller.Local("ada")).Body["sign_in"]!["other_group"]!);
        Assert.Equal(["sales.example.com https://sales.example.com:7820/-/apps/-/callback", "north.apps.example.com https://north.apps.example.com:7820/-/apps/-/callback"],
            sign["callbacks"]!.AsArray().Select(c => $"{c!["name"]} {c["url"]}"));

        // a name that left the host-name list is not served, so it needs no callback; at this Gateway's own home there is nothing to add
        names = new([new HostNameEntry("sales.example.com")]);
        Assert.Equal(["sales.example.com"], Served(elsewhere).Handle("GET", null, ManagementCaller.Local("ada")).Body["sign_in"]!["callbacks"]!.AsArray().Select(c => (string)c!["name"]!));
        Assert.Null(Served(null).Handle("GET", null, ManagementCaller.Local("ada")).Body["sign_in"]);
    }

    private static string Body(params (string Name, string Instance)[] list) =>
        new JsonObject { ["bindings"] = new JsonArray([.. list.Select(b => (JsonNode)new JsonObject { ["name"] = b.Name, ["instance"] = b.Instance })]) }.ToJsonString();

    [Fact]
    public void A_save_is_stored_in_the_file_answered_by_GET_and_tells_whose_names_changed()
    {
        var put = Management().Handle("PUT", Body(("Sales.Example.com", "acme"), ("north.apps.example.com", "globex")), ManagementCaller.Local("ada"));
        Assert.True(put.Status == 200, put.Body.ToJsonString());
        Assert.Equal(["acme", "globex"], changed.Order());
        Assert.Contains("name: \"sales.example.com\"", File.ReadAllText(Path.Combine(folder, HostBindings.FileName)));

        var get = Management().Handle("GET", null, ManagementCaller.Local("ada"));
        var rows = get.Body["bindings"]!.AsArray();
        Assert.Equal(["sales.example.com=acme", "north.apps.example.com=globex"], rows.Select(r => $"{r!["name"]}={r["instance"]}"));
        Assert.All(rows, r => Assert.Null(r!["problem"]));
        Assert.Equal(["sales.example.com", "*.apps.example.com"], get.Body["names"]!.AsArray().Select(n => (string)n!));
        Assert.True((bool)get.Body["can_edit"]!);
        Assert.Contains(audit.Entries, e => e.Command == "host-bindings set" && e.Outcome == "saved");

        // only the instance whose name changed is named the next time
        changed.Clear();
        Management().Handle("PUT", Body(("sales.example.com", "acme")), ManagementCaller.Local("ada"));
        Assert.Equal(["globex"], changed);
    }

    [Theory]
    [InlineData("intranet.example.org", "acme", "intranet.example.org is not on the host-name list")]
    [InlineData("sales.example.com", "nobody", "'nobody'")]
    [InlineData("*.apps.example.com", "acme", "wildcard")]
    public void A_binding_the_gateway_cannot_serve_is_refused_naming_it_and_nothing_is_saved(string name, string instance, string expected)
    {
        var put = Management().Handle("PUT", Body((name, instance)), ManagementCaller.Local("ada"));
        Assert.Equal(400, put.Status);
        Assert.Contains(expected, (string)put.Body["error"]!);
        Assert.False(File.Exists(Path.Combine(folder, HostBindings.FileName)));
        Assert.Contains(audit.Entries, e => e.Command == "host-bindings set" && e.Outcome == "refused");
    }

    [Fact]
    public void A_name_bound_twice_and_a_body_that_is_not_json_are_refused()
    {
        var twice = Management().Handle("PUT", Body(("sales.example.com", "acme"), ("SALES.example.com", "globex")), ManagementCaller.Local("ada"));
        Assert.Equal(400, twice.Status);
        Assert.Contains("bound twice", (string)twice.Body["error"]!);
        Assert.Equal(400, Management().Handle("PUT", "{not json", ManagementCaller.Local("ada")).Status);
        Assert.Equal(405, Management().Handle("DELETE", null, ManagementCaller.Local("ada")).Status);
    }

    [Fact]
    public void A_binding_whose_name_left_the_list_is_kept_in_the_file_shown_with_its_problem_and_not_served()
    {
        File.WriteAllText(Path.Combine(folder, HostNames.FileName), "schema: host-names/1\nnames:\n  - name: sales.example.com\n");
        Management().Handle("PUT", Body(("sales.example.com", "acme")), ManagementCaller.Local("ada"));
        Assert.Equal("acme", bindings.Served().Find("sales.example.com")?.Instance);

        // the list changes under it (a file edited by hand): the binding stays in the file and is not served
        File.WriteAllText(Path.Combine(folder, HostNames.FileName), "schema: host-names/1\nnames:\n  - name: other.example.com\n");
        File.SetLastWriteTimeUtc(Path.Combine(folder, HostNames.FileName), DateTime.UtcNow.AddSeconds(5));
        Assert.Single(bindings.Current().Bindings);
        Assert.Null(bindings.Served().Find("sales.example.com"));
        names = hostNames.Current();
        var row = Management().Handle("GET", null, ManagementCaller.Local("ada")).Body["bindings"]![0]!;
        Assert.Contains("not on the host-name list", (string)row["problem"]!);
    }

    [Fact]
    public void A_file_that_does_not_read_keeps_the_last_bindings_and_says_why()
    {
        Management().Handle("PUT", Body(("sales.example.com", "acme")), ManagementCaller.Local("ada"));
        Assert.Single(bindings.Current().Bindings);
        var path = Path.Combine(folder, HostBindings.FileName);
        File.WriteAllText(path, "schema: host-bindings/1\nbindings:\n  - name: sales.example.com\n    app: acme\n");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        Assert.Single(bindings.Current().Bindings);
        Assert.Contains("app", bindings.LastProblem);
        Assert.Contains(HostBindings.FileName, (string)Management().Handle("GET", null, ManagementCaller.Local("ada")).Body["fileProblem"]!);
    }

    [Fact]
    public void A_folder_the_console_sends_is_checked_against_the_host_name_list_beside_it()
    {
        const string list = "schema: host-names/1\nnames:\n  - name: sales.example.com\n";
        Assert.Null(GatewayHostBindingsManagement.CheckFile("schema: host-bindings/1\nbindings: []\n", null));
        Assert.Null(GatewayHostBindingsManagement.CheckFile("schema: host-bindings/1\nbindings:\n  - name: sales.example.com\n    instance: acme\n", list));
        Assert.Contains("intranet.example.org", GatewayHostBindingsManagement.CheckFile("schema: host-bindings/1\nbindings:\n  - name: intranet.example.org\n    instance: acme\n", list));
        Assert.Contains(HostNames.FileName, GatewayHostBindingsManagement.CheckFile("schema: host-bindings/1\nbindings:\n  - name: sales.example.com\n    instance: acme\n", null));
        Assert.Contains("schema", GatewayHostBindingsManagement.CheckFile("bindings: []\n", list));
    }

    [Fact]
    public async Task An_instance_a_name_is_bound_to_is_not_removed_until_the_binding_is()
    {
        var database = TestGateway.StateOf(folder);
        var definitions = new DefinitionStore(database);
        var store = new AppInstanceStore(definitions);
        store.PublishApp("schemaVersion: 1\nname: notes\nversion: 1.0.0\nviews: [views/home.yaml]\n", "ada");
        store.Save(new AppInstance("acme", "notes"), "ada");
        var bound = new HostBindingList([new HostBinding("sales.example.com", "acme")]);
        using var routes = new GatewayApps(definitions, () => new InMemoryApprovers(), audit, appsAddress: () => new Uri("https://apps.example.com:8443/data/-/apps/"), hostBindings: () => bound);

        var listed = await routes.HandleAsync("GET", "app-instances", [], null, ManagementCaller.Local("ada"), CancellationToken.None);
        var acme = listed.Body["instances"]!.AsArray().Single(i => (string?)i!["name"] == "acme")!;
        Assert.Equal("https://sales.example.com:8443/data/", (string?)acme["host_names"]![0]!["url"]);

        var refused = await routes.HandleAsync("DELETE", "app-instances", ["acme"], null, ManagementCaller.Local("ada"), CancellationToken.None);
        Assert.Equal(409, refused.Status);
        Assert.Contains("sales.example.com", (string)refused.Body["error"]!);
        Assert.NotNull(store.Get("acme"));

        bound = HostBindingList.Empty;
        Assert.Equal(200, (await routes.HandleAsync("DELETE", "app-instances", ["acme"], null, ManagementCaller.Local("ada"), CancellationToken.None)).Status);
    }

    [Fact]
    public void A_bound_name_is_a_redirect_uri_of_the_instances_client_and_of_the_hosts_while_it_is_bound()
    {
        var database = TestGateway.StateOf(folder);
        var clients = new OidcClients(database);
        var apps = new Uri("https://apps.example.com:8818/-/apps/");
        var primary = AppInstanceClients.CallbackOf(apps);
        var (host, _) = clients.Register("Apps", [primary, "https://manual.test/callback"], confidential: false);
        var store = new AppInstanceStore(new DefinitionStore(database));
        store.PublishApp("schemaVersion: 1\nname: notes\nversion: 1.0.0\nviews: [views/home.yaml]\n", "ada");
        store.Save(new AppInstance("acme", "notes"), "ada");
        store.Save(new AppInstance("globex", "notes"), "ada");
        var sales = AppInstanceClients.CallbackOfName("sales.example.com", apps);
        var north = AppInstanceClients.CallbackOfName("north.apps.example.com", apps);
        Assert.Equal("https://sales.example.com:8818/-/apps/-/callback", sales);
        string[] all = ["acme", "globex"];

        var list = new HostBindingList([new HostBinding("sales.example.com", "acme"), new HostBinding("north.apps.example.com", "acme")]);
        Assert.Equal([primary, sales, north], AppInstanceClients.SyncRedirects(clients, "acme", list.NamesOf, apps, host.ClientId, all));
        Assert.Equal([primary, sales, north], clients.AppClientOf("acme")!.RedirectUris);
        Assert.Equal([primary, "https://manual.test/callback", sales, north], clients.Find(host.ClientId)!.RedirectUris);          // the administrator's own are kept

        // a binding removed takes its redirect URI from both; the other stays
        list = new HostBindingList([new HostBinding("sales.example.com", "acme")]);
        AppInstanceClients.SyncRedirects(clients, "acme", list.NamesOf, apps, host.ClientId, all);
        Assert.Equal([primary, sales], clients.AppClientOf("acme")!.RedirectUris);
        Assert.Equal([primary, "https://manual.test/callback", sales], clients.Find(host.ClientId)!.RedirectUris);

        // a name moved to another instance stays on the host's client
        list = new HostBindingList([new HostBinding("sales.example.com", "globex")]);
        AppInstanceClients.SyncRedirects(clients, "acme", list.NamesOf, apps, host.ClientId, all);
        Assert.Equal([primary], clients.AppClientOf("acme")!.RedirectUris);
        Assert.Contains(sales, clients.Find(host.ClientId)!.RedirectUris);

        // starting the module gives each bound instance its names
        AppInstanceClients.Reconcile(database, store, list.NamesOf, apps, host.ClientId);
        Assert.Equal([primary, sales], clients.AppClientOf("globex")!.RedirectUris);
    }
}
