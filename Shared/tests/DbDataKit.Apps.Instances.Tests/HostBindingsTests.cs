using DbDataKit.Testing.State;
using DbDataKit.State;

namespace DbDataKit.Apps.Tests;

/// <summary>
/// The host bindings file (<c>gateway/host-bindings.yaml</c>, format <c>host-bindings/1</c>): it reads back what was written, a name bound twice, a name that is not a DNS name, an unknown field and a file of another format are refused naming the
/// file, and the Gateway's check refuses a name the host-name list does not cover and an instance that is not published. An instance stored with addresses of its own is refused, naming the instance and the bindings file.
/// </summary>
public sealed class HostBindingsTests : IDisposable
{
    private readonly TestStateDatabases states = new();
    private readonly string folder = Path.Combine(Path.GetTempPath(), "host-bindings-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        states.Dispose();
        try { Directory.Delete(folder, true); } catch (IOException) { }
    }

    [Fact]
    public void A_file_reads_back_what_was_written_and_no_file_is_no_bindings()
    {
        Assert.Same(HostBindingList.Empty, HostBindings.ReadFile(folder));
        var list = new HostBindingList([new HostBinding("sales.example.com", "sales"), new HostBinding("portal.example.com", "hub"), new HostBinding("hub.example.com", "hub")]);
        var path = Path.Combine(folder, HostBindings.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, HostBindings.ToFile(list));
        Assert.StartsWith("schema: host-bindings/1\n", File.ReadAllText(path));
        var read = HostBindings.ReadFile(folder);
        Assert.Equal(list.Bindings, read.Bindings);
        Assert.Equal(["portal.example.com", "hub.example.com"], read.NamesOf("hub"));
        Assert.Equal("sales", read.Find("Sales.Example.com.")?.Instance);
        Assert.Null(read.Find("other.example.com"));
        Assert.Equal("schema: host-bindings/1\nbindings: []\n", HostBindings.ToFile(HostBindingList.Empty));
    }

    [Theory]
    [InlineData("schema: host-bindings/1\nbindings:\n  - name: a.example.com\n    instance: sales\n  - name: A.example.com\n    instance: hub\n", "a.example.com is bound twice, to 'sales' and to 'hub'")]
    [InlineData("schema: host-bindings/1\nbindings:\n  - name: 10.0.0.1\n    instance: sales\n", "10.0.0.1 is an IP address")]
    [InlineData("schema: host-bindings/1\nbindings:\n  - name: \"*.apps.example.com\"\n    instance: sales\n", "is a wildcard")]
    [InlineData("schema: host-bindings/1\nbindings:\n  - name: localhost\n    instance: sales\n", "localhost is not a DNS name")]
    [InlineData("schema: host-bindings/1\nbindings:\n  - name: a.example.com\n", "a.example.com names no `instance`")]
    [InlineData("schema: host-bindings/1\nbindings:\n  - name: a.example.com\n    instance: Not An Instance\n", "not an instance name")]
    [InlineData("schema: host-bindings/1\nbindings:\n  - name: a.example.com\n    instance: sales\n    path: /x\n", "`path` of the binding of a.example.com is not a field")]
    [InlineData("schema: host-bindings/1\ndefault: a.example.com\n", "`default` is not a field of the host bindings")]
    [InlineData("schema: host-names/1\nbindings: []\n", "`schema: host-names/1` is not a format this program reads")]
    [InlineData("bindings: []\n", "has no `schema:` line")]
    public void A_file_that_does_not_hold_bindings_is_refused_naming_the_file_and_what_to_change(string text, string expected)
    {
        var (list, problem) = HostBindings.ParseFile(text, HostBindings.FileName);
        Assert.Null(list);
        Assert.StartsWith(HostBindings.FileName, problem);
        Assert.Contains(expected, problem);
    }

    [Fact]
    public void The_check_refuses_a_name_the_host_name_list_does_not_cover_and_an_instance_that_is_not_published()
    {
        var list = new HostBindingList([new HostBinding("sales.example.com", "sales"), new HostBinding("stray.example.org", "sales"), new HostBinding("ghost.example.com", "ghost")]);
        var problems = HostBindings.Check(list, name => name.EndsWith(".example.com", StringComparison.Ordinal), instance => instance == "sales" ? null : "it is not a published app instance.", "the host-name list");
        Assert.Equal(2, problems.Count);
        Assert.Contains("stray.example.org is not on the host-name list and no wildcard of it covers the name; add it to the host-name list first.", problems);
        Assert.Contains(problems, p => p.Contains("ghost.example.com is bound to 'ghost': it is not a published app instance"));
    }

    [Fact]
    public void An_instance_stored_with_addresses_of_its_own_is_refused_naming_the_instance_and_the_bindings_file_and_saving_it_again_clears_it()
    {
        var definitions = new DefinitionStore(states.Open("state.db", [DefinitionsModule.Module]));
        var store = new AppInstanceStore(definitions);
        store.PublishApp("schemaVersion: 1\nname: notes\nversion: 1.0.0\nviews: [views/home.yaml]\n", "ada");
        // what an earlier program stored for an instance with an address of its own
        definitions.Publish(AppInstanceStore.InstanceKind, "sales", """{"app":"notes","pin":null,"title":null,"settings":{},"bindings":{},"addresses":[{"host":"sales.example.com","kind":"custom","path":"/","certificate":"secret:c","primary":true}]}""", "ada", channel: AppInstanceStore.Kept, format: 2);
        var refused = Assert.Throws<AppInstanceException>(() => store.Get("sales"));
        Assert.Contains("'sales'", refused.Message);
        Assert.Contains(HostBindings.FileName, refused.Message);
        Assert.Throws<AppInstanceException>(() => store.List());

        var saved = store.Save(new AppInstance("sales", "notes"), "ada");
        Assert.Equal(AppInstanceStore.InstanceFormat, saved.Format);
        Assert.Equal("notes", store.Get("sales")!.App);
    }

    [Fact]
    public void An_instance_in_format_1_is_read_as_it_is()
    {
        var definitions = new DefinitionStore(states.Open("state.db", [DefinitionsModule.Module]));
        var store = new AppInstanceStore(definitions);
        store.PublishApp("schemaVersion: 1\nname: notes\nversion: 1.0.0\nviews: [views/home.yaml]\n", "ada");
        definitions.Publish(AppInstanceStore.InstanceKind, "acme", """{"app":"notes","pin":null,"title":"Acme","settings":{},"bindings":{}}""", "ada", channel: AppInstanceStore.Kept, format: 1);
        Assert.Equal("Acme", store.Get("acme")!.Title);
    }
}
