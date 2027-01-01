using DbDataKit.Testing.State;
using DbDataKit.State;

namespace DbDataKit.Apps.Tests;

/// <summary>An instance's name is its own and its channel a field: two instances run one app in one channel, a preview is an instance that names the instance it previews, and the old `name~channel` form is refused.</summary>
public sealed class InstanceNameTests : IDisposable
{
    private readonly TestStateDatabases states = new();
    private readonly AppInstanceStore store;

    public InstanceNameTests()
    {
        store = new AppInstanceStore(new DefinitionStore(states.Open("state.db", [DefinitionsModule.Module])));
        store.PublishApp(Manifest("1.0.0"), "ada");
        store.PublishApp(Manifest("2.0.0-fix"), "ada", "test");
    }

    public void Dispose() => states.Dispose();

    private static string Manifest(string version, string name = "billing") => $$"""
        schemaVersion: 1
        name: {{name}}
        version: {{version}}
        views: [views/home.yaml]
        models:
          - model: ledger
            entities: {invoice: [read, write]}
        """;

    private static Dictionary<string, string> Map(params (string, string)[] pairs) => pairs.ToDictionary(p => p.Item1, p => p.Item2);

    [Fact]
    public void Two_instances_run_one_app_in_production_and_a_preview_on_test_follows_the_instance_it_previews()
    {
        store.Save(new AppInstance("billing-eu", "billing", Settings: Map(("theme", "blue")), Bindings: Map(("ledger", "eu"))), "ada", create: true);
        store.Save(new AppInstance("billing-us", "billing", Settings: Map(("theme", "red")), Bindings: Map(("ledger", "us"))), "ada", create: true);
        store.Save(new AppInstance("billing-orders-fix", "billing", Channel: "test", Previews: "billing-eu"), "ada", create: true);

        Assert.Equal(["billing-eu", "billing-orders-fix", "billing-us"], store.List().Select(i => i.Name).Order());
        Assert.Equal(("eu", "us"), (store.Resolve("billing-eu")!.Instance.Bindings["ledger"], store.Resolve("billing-us")!.Instance.Bindings["ledger"]));
        var preview = store.Resolve("billing-orders-fix")!;
        Assert.Equal(("test", "2.0.0-fix", "billing-eu"), (preview.Instance.Channel, preview.Manifest.Version, preview.Instance.RolesFrom));
        Assert.Equal(("eu", "blue"), (preview.Instance.Bindings["ledger"], preview.Instance.Settings["theme"]));
        Assert.Equal("1.0.0", store.Resolve("billing-eu")!.Manifest.Version);

        // the preview follows the instance live: a change to billing-eu is the preview's at once, and its own setting stays its own
        store.Save(new AppInstance("billing-eu", "billing", Settings: Map(("theme", "green"), ("embed.allowed_origins", "https://portal.example.com")), Bindings: Map(("ledger", "eu2"))), "ada");
        store.Save(new AppInstance("billing-orders-fix", "billing", Settings: Map((AppInstanceStore.PreviewWritesSetting, "true")), Channel: "test", Previews: "billing-eu"), "ada");
        preview = store.Resolve("billing-orders-fix")!;
        Assert.Equal(("eu2", "green", "true"), (preview.Instance.Bindings["ledger"], preview.Instance.Settings["theme"], preview.Instance.Settings[AppInstanceStore.PreviewWritesSetting]));
        Assert.Empty(store.Get("billing-orders-fix")!.Bindings);   // stored, it holds only its own

        // the previewed instance stays while a preview names it
        var kept = Assert.Throws<AppInstanceException>(() => store.RetireInstance("billing-eu", "ada"));
        Assert.Contains("billing-orders-fix", kept.Message);
        Assert.True(store.RetireInstance("billing-orders-fix", "ada"));
        Assert.True(store.RetireInstance("billing-eu", "ada"));
    }

    [Fact]
    public void An_instance_outside_production_that_writes_what_production_uses_is_saved_and_warned_about_unless_the_binding_is_a_preview_binding()
    {
        store.Save(new AppInstance("billing-eu", "billing", Bindings: Map(("ledger", "eu"))), "ada");
        store.Save(new AppInstance("billing", "billing"), "ada");

        // a copy no production instance uses, the copy one binds, and the default taken by leaving the binding out
        Assert.Empty(Warnings(new AppInstance("t1", "billing", Channel: "test", Bindings: Map(("ledger", "scratch")))));
        var bound = Assert.Single(Warnings(new AppInstance("t2", "billing", Channel: "test", Bindings: Map(("ledger", "eu")))));
        Assert.Equal(("ledger", "eu", true), (bound.Model, bound.Copy, bound.Bound));
        Assert.Equal(["billing-eu"], bound.ProductionInstances);
        Assert.Equal("The binding of 'ledger' writes the copy 'eu' of the model's data, which production uses (the instance billing-eu): what is written here changes production's data. " +
            "Mark the binding as a preview binding to keep the writes in this instance's own draft instead.", bound.Message);
        var unbound = Assert.Single(Warnings(new AppInstance("t3", "billing", Channel: "test")));
        Assert.StartsWith("'ledger' has no binding, so this instance writes the copy 'default'", unbound.Message);
        Assert.Equal(["billing"], unbound.ProductionInstances);

        // a preview binding writes its own draft: no warning, and it is stored as one and read back
        Assert.Empty(Warnings(new AppInstance("t4", "billing", Channel: "test", Bindings: Map(("ledger", "eu"))) { PreviewBindings = ["ledger"] }));
        Assert.Equal(["ledger"], store.Get("t4")!.PreviewBindings);
        Assert.Equal("eu", store.Get("t4")!.Bindings["ledger"]);
        Assert.Equal("t4", store.Resolve("t4")!.Instance.StoreWrite("ledger").Draft);
        // a preview of it writes nothing while its writes are off
        store.Save(new AppInstance("t4-fix", "billing", Channel: "test", Previews: "t4"), "ada");
        Assert.NotNull(store.Resolve("t4-fix")!.Instance.StoreWrite("ledger").Refusal);

        // a production instance and a preview are not warned about
        Assert.Empty(store.ProductionWrites(store.Get("billing")!));
        Assert.Empty(store.ProductionWrites(store.Get("t4-fix")!));

        Assert.Contains("is marked as a preview binding and has no binding",
            Assert.Throws<AppInstanceException>(() => store.Save(new AppInstance("t5", "billing", Channel: "test") { PreviewBindings = ["ledger"] }, "ada")).Message);

        IReadOnlyList<AppDataWarning> Warnings(AppInstance instance)
        {
            store.Save(instance, "ada");
            return store.ProductionWrites(instance);
        }
    }

    [Fact]
    public void A_second_instance_with_a_taken_name_fails_naming_both()
    {
        store.Save(new AppInstance("billing-eu", "billing"), "ada", create: true);
        store.PublishApp(Manifest("1.0.0", name: "reports"), "ada");

        var again = Assert.Throws<AppInstanceException>(() => store.Save(new AppInstance("billing-eu", "billing", Channel: "test"), "ada", create: true));
        Assert.Equal("The name 'billing-eu' is taken: the instance billing-eu runs the app billing in prod. Choose another name for this instance of billing in test.", again.Message);
        var other = Assert.Throws<AppInstanceException>(() => store.Save(new AppInstance("billing-eu", "reports"), "ada", create: true));
        Assert.Contains("the instance billing-eu runs the app billing in prod", other.Message);
        Assert.Contains("this instance of reports in prod", other.Message);
        Assert.Single(store.List());
    }

    [Fact]
    public void A_reference_in_the_old_name_tilde_channel_form_fails_naming_it()
    {
        store.Save(new AppInstance("billing-eu", "billing"), "ada");
        const string expected = "'billing-eu~test' names an app instance in the old '<instance>~<channel>' form, which this program does not read";

        Assert.StartsWith(expected, Assert.Throws<AppInstanceException>(() => store.Save(new AppInstance("billing-eu~test", "billing"), "ada")).Message);
        Assert.StartsWith(expected, Assert.Throws<AppInstanceException>(() => store.Save(new AppInstance("fix", "billing", Channel: "test", Previews: "billing-eu~test"), "ada")).Message);
        Assert.StartsWith(expected, Assert.Throws<AppInstanceException>(() => store.SaveNavigation(new NavigationSet("main", "Main", [new NavigationEntry("billing-eu~test")]), "ada")).Message);
        Assert.StartsWith(expected, store.BindingProblem("billing-eu~test"));
        Assert.Null(store.Resolve("billing-eu~test"));
        Assert.StartsWith(expected, AppInstanceOldForm.NotFound("billing-eu~test"));
        Assert.Equal("No such app.", AppInstanceOldForm.NotFound("billing-asia"));
    }

    [Fact]
    public void A_preview_is_refused_on_production_of_a_preview_of_another_app_with_settings_of_its_own_and_preview_writes_belongs_to_a_preview()
    {
        store.Save(new AppInstance("billing-eu", "billing"), "ada");
        store.Save(new AppInstance("fix", "billing", Channel: "test", Previews: "billing-eu"), "ada");
        store.PublishApp(Manifest("1.0.0", name: "reports"), "ada", "test");

        string Refused(AppInstance instance) => Assert.Throws<AppInstanceException>(() => store.Save(instance, "ada")).Message;
        Assert.Contains("a channel that is not production", Refused(new AppInstance("p1", "billing", Previews: "billing-eu")));
        Assert.Contains("is itself a preview (of billing-eu)", Refused(new AppInstance("p2", "billing", Channel: "test", Previews: "fix")));
        Assert.Contains("There is no instance 'ghost' to preview", Refused(new AppInstance("p3", "billing", Channel: "test", Previews: "ghost")));
        Assert.Contains("a preview runs the app of the instance it previews", Refused(new AppInstance("p4", "reports", Channel: "test", Previews: "billing-eu")));
        Assert.Contains("its one setting of its own is 'preview.writes'", Refused(new AppInstance("p5", "billing", Settings: Map(("theme", "x")), Channel: "test", Previews: "billing-eu")));
        Assert.Contains("its one setting of its own is 'preview.writes'", Refused(new AppInstance("p6", "billing", Bindings: Map(("ledger", "x")), Channel: "test", Previews: "billing-eu")));
        Assert.Contains("is a setting of a preview only", Refused(new AppInstance("p7", "billing", Settings: Map((AppInstanceStore.PreviewWritesSetting, "true")))));
        Assert.Contains("is not a preview, so it cannot become one", Refused(new AppInstance("billing-eu", "billing", Channel: "test", Previews: "fix")));
        Assert.Contains("is not a channel name", Refused(new AppInstance("p8", "billing", Channel: "Test Channel")));
        Assert.Contains("has not been published to staging", Refused(new AppInstance("p9", "billing", Channel: "staging")));
    }

    [Fact]
    public void Only_an_instance_on_production_may_be_bound_to_a_host_name()
    {
        store.Save(new AppInstance("billing-eu", "billing"), "ada");
        store.Save(new AppInstance("billing-test", "billing", Channel: "test"), "ada");

        Assert.Null(store.BindingProblem("billing-eu"));
        Assert.Contains("runs the channel test", store.BindingProblem("billing-test"));
        Assert.Contains("not a published app instance", store.BindingProblem("billing-asia"));
    }

    [Theory]
    [InlineData("orders", "d1", "orders-d1")]
    [InlineData("orders", "Fix Totals", "orders-fix-totals")]
    [InlineData("orders", "draft.3", "orders-draft-3")]
    public void A_preview_is_named_after_its_app_and_draft_by_default(string app, string draft, string expected) =>
        Assert.Equal(expected, AppInstanceStore.PreviewNameOf(app, draft));

    [Fact]
    public void A_default_preview_name_is_cut_to_a_name_s_length()
    {
        var name = AppInstanceStore.PreviewNameOf(new string('a', 60), "draft-name");
        Assert.Equal(64, name.Length);
        Assert.Matches(AppManifestLoader.NameRule, name);
    }

    [Fact]
    public void In_an_install_whose_production_channels_are_live_eu_and_live_us_an_instance_runs_either_and_a_preview_is_refused_on_both()
    {
        var live = DbDataKit.Dialect.ReleaseChannelList.Create([("live-eu", DbDataKit.Dialect.ChannelKinds.Production, null), ("live-us", DbDataKit.Dialect.ChannelKinds.Production, null), ("prod", DbDataKit.Dialect.ChannelKinds.Test, ["live-eu"])]);
        var liveStore = new AppInstanceStore(new DefinitionStore(states.Open("live.db", [DefinitionsModule.Module])), live);
        liveStore.PublishApp(Manifest("1.0.0"), "ada", "live-us");
        liveStore.PublishApp(Manifest("1.0.1"), "ada", "prod");
        liveStore.PublishApp(Manifest("1.0.2"), "ada", "live-eu");
        liveStore.Save(new AppInstance("billing-us", "billing", Channel: "live-us"), "ada");
        Assert.Equal("live-us", liveStore.Get("billing-us")!.Channel);

        // prod is a channel like any other here: a preview may run in it, and not in a production channel
        liveStore.Save(new AppInstance("fix", "billing", Channel: "prod", Previews: "billing-us"), "ada");
        var refused = Assert.Throws<AppInstanceException>(() => liveStore.Save(new AppInstance("p1", "billing", Channel: "live-eu", Previews: "billing-us"), "ada"));
        Assert.Contains("names live-eu, a production channel", refused.Message, StringComparison.Ordinal);
        Assert.Null(liveStore.BindingProblem("billing-us"));
        // the warning about writing production's data reads the list too: an instance in prod (a test channel here) writing the copy billing-us uses is warned
        // about, naming it, and one in live-eu is a production instance and is not
        var trial = new AppInstance("trial", "billing", Channel: "prod");
        liveStore.Save(trial, "ada");
        Assert.Equal(["billing-us"], Assert.Single(liveStore.ProductionWrites(trial)).ProductionInstances);
        var eu = new AppInstance("billing-eu", "billing", Channel: "live-eu");
        liveStore.Save(eu, "ada");
        Assert.Empty(liveStore.ProductionWrites(eu));
        Assert.Contains("only an instance on a production channel", liveStore.BindingProblem("fix"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_instances_stay_where_they_are_kept_whatever_the_channels_list_says_and_each_checks_its_app_in_its_own_channel()
    {
        var definitions = new DefinitionStore(states.Open("kept.db", [DefinitionsModule.Module]));
        var list = DbDataKit.Dialect.ReleaseChannelList.Create([("live-eu", DbDataKit.Dialect.ChannelKinds.Production, null), ("live-us", DbDataKit.Dialect.ChannelKinds.Production, null), ("test-us", DbDataKit.Dialect.ChannelKinds.Test, ["live-us"])]);
        var store = new AppInstanceStore(definitions, () => list);
        store.PublishApp(Manifest("1.0.0"), "ada", "live-us");
        store.Save(new AppInstance("billing-us", "billing", Channel: "live-us"), "ada");
        // the app is published to live-us only: an instance on live-eu is refused naming that channel
        var notThere = Assert.Throws<AppInstanceException>(() => store.Save(new AppInstance("billing-eu", "billing", Channel: "live-eu"), "ada"));
        Assert.Contains("has not been published to live-eu", notThere.Message, StringComparison.Ordinal);

        // the administrator reorders the production channels, then takes live-eu off the list: the instance is still found, and saves again
        list = DbDataKit.Dialect.ReleaseChannelList.Create([("live-us", DbDataKit.Dialect.ChannelKinds.Production, null), ("test-us", DbDataKit.Dialect.ChannelKinds.Test, ["live-us"])]);
        Assert.Equal("live-us", store.Get("billing-us")!.Channel);
        Assert.Equal(["billing-us"], store.List().Select(i => i.Name));
        store.Save(new AppInstance("billing-us", "billing", Channel: "live-us", Settings: new Dictionary<string, string> { ["title"] = "Billing" }), "ada");
        Assert.NotNull(definitions.Current(AppInstanceStore.InstanceKind, "billing-us", AppInstanceStore.Kept));
        // a store made with no list, or a list read at another time (the apps module reads it once at start), finds the same instances
        Assert.Equal("live-us", new AppInstanceStore(definitions).Get("billing-us")!.Channel);
        // no channel name can be the place they are kept
        Assert.False(DbDataKit.Dialect.ReleaseChannelNames.IsChannelName(AppInstanceStore.Kept));
        Assert.DoesNotContain(definitions.ChannelsOfKind(AppInstanceStore.InstanceKind), DbDataKit.Dialect.ReleaseChannelNames.IsChannelName);
    }

    [Fact]
    public void Instances_an_earlier_release_kept_in_prod_are_not_read_and_named_with_how_to_make_them_again()
    {
        var definitions = new DefinitionStore(states.Open("left.db", [DefinitionsModule.Module]));
        var store = new AppInstanceStore(definitions);
        store.PublishApp(Manifest("1.0.0"), "ada", "prod");
        Assert.Null(store.LeftInOldPlace());
        definitions.Publish(AppInstanceStore.InstanceKind, "billing-eu", "{\"app\": \"billing\"}", "ada", channel: DefinitionStore.Production, format: AppInstanceStore.InstanceFormat);

        Assert.Null(store.Get("billing-eu"));
        Assert.Empty(store.List());
        var left = store.LeftInOldPlace();
        Assert.Equal("The app instance billing-eu (app billing) is stored where an earlier release kept instances (the channel prod), which this Gateway does not read, so it is not served. " +
            "Make each again under the same name on the Apps screen (New instance) or with `PUT /api/v1/app-instances/<name>`, with its app, channel, settings and bindings.", left);

        // made again under its name, it is served and no longer named
        store.Save(new AppInstance("billing-eu", "billing"), "ada", create: true);
        Assert.Equal("billing", store.Get("billing-eu")!.App);
        Assert.Null(store.LeftInOldPlace());
    }
}
