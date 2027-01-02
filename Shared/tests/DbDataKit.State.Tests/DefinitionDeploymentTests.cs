using DbDataKit.Testing.State;
namespace DbDataKit.State.Tests;

/// <summary>
/// The <c>definitions</c> module keyed by deployment, with a stable id for each channel, on every engine: named deployments on one group serve their own versions, a channel's own
/// publishes go to its implicit deployment, a rename changes only the channel's label, and a database at the layout keyed by channel gets the module's notice.
/// </summary>
public sealed class DefinitionDeploymentTests : IDisposable
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-20T09:00:00Z");

    private readonly TestStateDatabases _engines = new();

    public void Dispose() => _engines.Dispose();

    private static DefinitionKinds Kinds() => new DefinitionKinds()
        .Register(new DefinitionKind(DefinitionKindNames.Integration, ["runner"], PublishMode.Stage));

    private (DefinitionPublisher Publisher, StateDatabase Database) Open(string engine)
    {
        var database = _engines.Create(engine).Open([DefinitionsModule.Module, PayloadStore.Module], new StateScope(Group: "runners-internal"), time: new StateTestClock(Start));
        return (new DefinitionPublisher(database, Kinds(), new PayloadStore(database), "runner"), database);
    }

    private static PublishRequest Package(string manifest, string channel = "prod") => new("integration", "sales-dw", manifest, "ana", channel, PublishMode.Serve);

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void Two_deployments_on_one_group_each_serve_their_own_version(string engine)
    {
        var (publisher, database) = Open(engine);
        var deployments = new DefinitionDeployments(database);
        deployments.Register("sales-test", "test", "ana");
        deployments.Register("sales-eu", "prod", "ana");

        var test = publisher.Deployment("sales-test");
        var eu = publisher.Deployment("sales-eu");
        Assert.Equal(1, test.Publish(Package("sales-dw 1.0.0")).Version.Version);
        Assert.Equal(2, eu.Publish(Package("sales-dw 1.1.0")).Version.Version);

        Assert.Equal("sales-dw 1.0.0", test.Current("integration", "sales-dw")!.Content);
        Assert.Equal("sales-dw 1.1.0", eu.Current("integration", "sales-dw")!.Content);
        Assert.Equal(new DefinitionHead("integration", "sales-dw", "prod", 2, null, null) { Deployment = "sales-eu" }, eu.Head("integration", "sales-dw"));

        // a switch in one deployment leaves the other alone, and neither is the channel's own
        eu.Switch("integration", "sales-dw", 1, "ana");
        Assert.Equal(1, eu.Head("integration", "sales-dw")!.Active);
        Assert.Equal(1, test.Head("integration", "sales-dw")!.Active);
        Assert.Equal(2, eu.Rollback("integration", "sales-dw", "ana").Version);
        Assert.Null(publisher.Head("integration", "sales-dw", "prod"));
        Assert.Empty(publisher.AllHeads());

        Assert.Equal(["sales-eu", "sales-test"], deployments.List().Where(d => !d.Implicit).Select(d => d.Name));
        var events = publisher.EventsOf("integration", "sales-dw");
        Assert.All(events, e => Assert.NotNull(e.Deployment));
        Assert.Equal(["sales-eu", "sales-eu", "sales-eu", "sales-test"], events.Select(e => e.Deployment!));
        Assert.True(eu.Retire("integration", "sales-dw", "ana"));
        Assert.Null(eu.Head("integration", "sales-dw"));
        Assert.NotNull(test.Head("integration", "sales-dw"));

        Assert.Throws<DefinitionNotFoundException>(() => publisher.Deployment("sales-us").Publish(Package("sales-dw 1.0.0")));
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void A_publish_to_a_channel_lands_in_the_channels_implicit_deployment(string engine)
    {
        var (publisher, database) = Open(engine);
        var deployments = new DefinitionDeployments(database);
        deployments.Register("sales-eu", "prod", "ana");
        publisher.Deployment("sales-eu").Publish(Package("sales-dw 1.0.0"));

        var published = publisher.Publish(Package("sales-dw 1.1.0"));

        Assert.Equal(new DefinitionHead("integration", "sales-dw", "prod", published.Version.Version, null, null), publisher.Head("integration", "sales-dw"));
        var prod = Assert.Single(deployments.Channels());
        Assert.Equal(("default", "prod"), (prod.Lifecycle, prod.Name));
        var implicitDeployment = Assert.Single(deployments.List(), d => d.Implicit);
        Assert.Equal((prod.Id, "prod"), (implicitDeployment.ChannelId, implicitDeployment.Channel));
        // the named deployment in the same channel keeps its own version, and the channel's reads see only the channel's own
        Assert.Equal("sales-dw 1.0.0", publisher.Deployment("sales-eu").Current("integration", "sales-dw")!.Content);
        Assert.Equal("sales-dw 1.1.0", new DefinitionStore(database).Current("integration", "sales-dw")!.Content);
        Assert.Equal([("prod", (string?)null)], publisher.HeadsOf("integration", "sales-dw").Select(h => (h.Channel, h.Deployment)));
        Assert.Equal(["prod"], new DefinitionStore(database).ChannelsOfKind("integration"));
        var changes = new DefinitionStore(database).Changes();
        Assert.Equal([("sales-eu", "prod"), (null, "prod")], changes.Select(e => (e.Deployment, e.Channel)));
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void Renaming_a_channel_changes_its_label_and_keeps_its_versions_and_events(string engine)
    {
        var (publisher, database) = Open(engine);
        var deployments = new DefinitionDeployments(database);
        publisher.Publish(Package("sales-dw 1.0.0", "test"));
        publisher.Publish(Package("sales-dw 1.1.0", "test"));
        publisher.Status.Report("runner-1", "integration", "sales-dw", "test", 2, InstanceStates.Active);
        deployments.Register("sales-test", "test", "ana");
        var id = deployments.Channels().Single().Id;

        Assert.True(deployments.RenameChannel("test", "qa", "ana"));

        Assert.Equal(new DefinitionChannel(id, "default", "qa"), deployments.Channels().Single());
        Assert.Equal(new DefinitionHead("integration", "sales-dw", "qa", 2, 1, null), publisher.Head("integration", "sales-dw", "qa"));
        Assert.Null(publisher.Head("integration", "sales-dw", "test"));
        Assert.Equal(["qa", "qa"], publisher.EventsOf("integration", "sales-dw").Select(e => e.Channel));
        Assert.Equal("qa", Assert.Single(publisher.Status.List("integration", "sales-dw", "qa")).Channel);
        Assert.Equal("qa", deployments.Find("sales-test")!.Channel);

        // a later publish under the new name goes on under the same channel
        publisher.Publish(Package("sales-dw 1.2.0", "qa"));
        Assert.Equal(3, publisher.EventsOf("integration", "sales-dw").Count);
        Assert.Equal(id, deployments.Channels().Single().Id);

        // nothing held under the old name: nothing to rename; a name another channel holds is refused, naming it
        Assert.False(deployments.RenameChannel("test", "uat", "ana"));
        publisher.Publish(Package("sales-dw 1.0.0", "dev"));
        var refused = Assert.Throws<ChannelRenameRefusedException>(() => deployments.RenameChannel("dev", "qa", "ana"));
        Assert.Contains("'qa'", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void A_database_at_the_layout_keyed_by_channel_is_not_carried_over_and_names_the_module(string engine)
    {
        var target = _engines.Create(engine);
        var scope = new StateScope(Group: "runners-internal");
        var byChannel = new StateModule(DefinitionsModule.Name, StateScopeKind.Group, [.. DefinitionsModule.Module.Migrations.Take(9)]);
        var old = target.Open([byChannel], scope, time: new StateTestClock(Start));
        using (var connection = old.OpenConnection())
        {
            using var version = old.Command(DefinitionsModule.Name, connection,
                "INSERT INTO {table:definition_version} (kind, name, version, hash, content, depends_on, published_by, published_at) VALUES ('integration', 'sales-dw', 1, 'h', 'sales-dw 1.0.0', '[]', 'ana', $at);");
            version.Bind(old, "at", Start).ExecuteNonQuery();
            using var serving = old.Command(DefinitionsModule.Name, connection,
                "INSERT INTO {table:definition_serving} (kind, name, channel, version, switched_at, switched_by) VALUES ('integration', 'sales-dw', 'prod', 1, $at, 'ana');");
            serving.Bind(old, "at", Start).ExecuteNonQuery();
        }
        Assert.Empty(old.Notices);

        var database = target.Open([DefinitionsModule.Module], scope, time: new StateTestClock(Start));

        var notice = Assert.Single(database.Notices);
        Assert.Contains("'definitions", notice, StringComparison.Ordinal);
        Assert.Contains("publish each definition again", notice, StringComparison.Ordinal);
        var store = new DefinitionStore(database);
        Assert.Null(store.Current("integration", "sales-dw"));
        Assert.Equal("sales-dw 1.0.0", store.Get("integration", "sales-dw", 1)!.Content);
        // opening it again, and a new database, say nothing
        Assert.Empty(target.Open([DefinitionsModule.Module], scope, time: new StateTestClock(Start)).Notices);
        Assert.Empty(_engines.Create(engine).Open([DefinitionsModule.Module], scope).Notices);
    }
}
