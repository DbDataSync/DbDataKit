using System.Text.Json.Nodes;

namespace DbDataKit.Deploy.Tests;

public sealed class AppDeployTests
{
    private static readonly DeployTarget Gateway = new("edge", "https://edge:8443", "g1", DeployProducts.Gateway);
    private static readonly AppToDeploy App = new("orders-ui", new JsonObject { ["manifest"] = "name: orders-ui\n", ["files"] = new JsonObject(), ["note"] = "build 3" });

    [Fact]
    public void A_folder_without_a_built_app_is_refused_before_anything_is_sent()
    {
        var folder = Directory.CreateTempSubdirectory("deploy-app-").FullName;
        try
        {
            var steps = new List<string>();
            var refused = Assert.Throws<DeployException>(() => AppDeploy.Read(folder, null, steps.Add));
            Assert.Equal(409, refused.Status);
            Assert.StartsWith("The built app cannot be sent: ", refused.Message, StringComparison.Ordinal);
            Assert.Equal(["Read the built app."], steps);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task The_gateway_checks_the_app_then_the_version_is_published_through_the_link()
    {
        using var link = new FakeLink(Gateway.Url)
        {
            Answer = (method, path, _) => (method, path) switch
            {
                ("POST", "apps/check") => (200, new JsonObject { ["diagnostics"] = new JsonArray() }),
                ("PUT", "apps/orders-ui") => (200, new JsonObject { ["version"] = 4 }),
                _ => null,
            },
        };
        var steps = new List<string>();

        var answer = await AppDeploy.SendAsync(link, Gateway, App, steps.Add);

        Assert.Equal([("POST", "apps/check"), ("PUT", "apps/orders-ui")], link.Calls.Select(c => (c.Method, c.Path)));
        Assert.Equal("build 3", (string?)JsonNode.Parse(link.Calls[1].Body!)!["note"]);
        Assert.Equal((4, "orders-ui", "edge", "https://edge:8443"), ((int)answer["version"]!, (string?)answer["app"], (string?)answer["target"], (string?)answer["gateway"]));
        Assert.Equal(["Asked https://edge:8443 what publishing orders-ui would do.", "Published orders-ui to https://edge:8443."], steps);
    }

    [Fact]
    public async Task A_version_goes_to_the_channel_the_deploy_names_through_the_gateways_channel_route_and_a_channel_off_the_list_is_refused()
    {
        using var link = new FakeLink(Gateway.Url)
        {
            Answer = (method, path, _) => (method, path) switch
            {
                ("POST", "apps/check") => (200, new JsonObject { ["diagnostics"] = new JsonArray() }),
                ("PUT", "apps/orders-ui/channels/test") => (200, new JsonObject { ["version"] = 5 }),
                ("PUT", "apps/orders-ui") => (200, new JsonObject { ["version"] = 6 }),
                _ => null,
            },
        };
        var steps = new List<string>();

        var answer = await AppDeploy.SendAsync(link, Gateway, App, steps.Add, channel: "test");
        Assert.Equal([("POST", "apps/check"), ("PUT", "apps/orders-ui/channels/test")], link.Calls.Select(c => (c.Method, c.Path)));
        Assert.Equal((5, "test"), ((int)answer["version"]!, (string?)answer["channel"]));
        Assert.Contains("Published orders-ui to test on https://edge:8443 as version 5.", steps);

        // the channel a call that names none goes to is the Gateway's route without a channel
        await AppDeploy.SendAsync(link, Gateway, App, _ => { }, channel: "prod");
        Assert.Equal(("PUT", "apps/orders-ui"), (link.Calls[^1].Method, link.Calls[^1].Path));

        var refused = await Assert.ThrowsAsync<DeployException>(() => AppDeploy.SendAsync(link, Gateway, App, _ => { }, channel: "staging"));
        Assert.Equal(409, refused.Status);
        Assert.Contains("the channel 'staging' is not on the install's channels list", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_error_the_gateway_s_check_finds_stops_the_deploy_before_the_version()
    {
        using var link = new FakeLink(Gateway.Url)
        {
            Answer = (_, path, _) => path == "apps/check" ? (200, new JsonObject { ["diagnostics"] = new JsonArray(new JsonObject { ["severity"] = "error", ["message"] = "The view 'map' is not known." }) }) : null,
        };

        var refused = await Assert.ThrowsAsync<DeployException>(() => AppDeploy.SendAsync(link, Gateway, App, _ => { }));

        Assert.Equal("The Gateway's check of the app found errors: The view 'map' is not known.", refused.Message);
        Assert.Single(link.Calls);
    }

    [Fact]
    public async Task A_refusal_comes_back_in_the_gateway_s_words_and_a_forbidden_one_keeps_its_status()
    {
        using var link = new FakeLink(Gateway.Url)
        {
            Answer = (method, path, _) => (method, path) switch
            {
                ("POST", "apps/check") => (200, new JsonObject()),
                _ => (403, new JsonObject { ["error"] = "The app orders-ui is another client's." }),
            },
        };

        var refused = await Assert.ThrowsAsync<DeployException>(() => AppDeploy.SendAsync(link, Gateway, App, _ => { }));

        Assert.Equal(403, refused.Status);
        Assert.Equal("The Gateway refused the app orders-ui (403): The app orders-ui is another client's.", refused.Message);
    }

    [Fact]
    public async Task A_preview_is_published_to_its_channel_and_a_preview_instance_named_after_the_app_and_draft_runs_that_version()
    {
        using var link = new FakeLink(Gateway.Url)
        {
            Answer = (method, path, _) => (method, path) switch
            {
                ("POST", "apps/check") => (200, new JsonObject()),
                ("PUT", "apps/orders-ui/channels/dev") => (200, new JsonObject { ["version"] = 5, ["channel"] = "dev" }),
                ("PUT", "app-instances/orders-ui-fix-totals") => (200, new JsonObject { ["path"] = "/-/apps/orders-ui-fix-totals/", ["address"] = "https://edge:8443/-/apps/orders-ui-fix-totals/" }),
                _ => null,
            },
        };

        var answer = await AppDeploy.SendAsync(link, Gateway, App, _ => { }, preview: new AppPreview("sales", "fix-totals"));

        var instance = JsonNode.Parse(link.Calls[2].Body!)!;
        Assert.Equal(("orders-ui", "dev", "sales", 5), ((string?)instance["app"], (string?)instance["channel"], (string?)instance["previews"], (int?)instance["pin"]));
        Assert.Equal(("orders-ui-fix-totals", "sales", "dev", "/-/apps/orders-ui-fix-totals/", "https://edge:8443/-/apps/orders-ui-fix-totals/"),
            ((string?)answer["instance"], (string?)answer["previews"], (string?)answer["channel"], (string?)answer["preview_path"], (string?)answer["preview_address"]));
    }

    [Fact]
    public async Task A_preview_takes_the_name_and_channel_the_person_gives_and_is_refused_on_production()
    {
        using var link = new FakeLink(Gateway.Url)
        {
            Answer = (method, path, _) => (method, path) switch
            {
                ("POST", "apps/check") => (200, new JsonObject()),
                ("PUT", "apps/orders-ui/channels/test") => (200, new JsonObject { ["version"] = 6 }),
                ("PUT", "app-instances/billing-orders-fix") => (200, new JsonObject()),
                _ => null,
            },
        };

        var answer = await AppDeploy.SendAsync(link, Gateway, App, _ => { }, preview: new AppPreview("billing-eu", "d1", "billing-orders-fix", "test"));
        Assert.Equal("billing-orders-fix", (string?)answer["instance"]);

        var refused = await Assert.ThrowsAsync<DeployException>(() => AppDeploy.SendAsync(link, Gateway, App, _ => { }, preview: new AppPreview("billing-eu", "d1", Channel: "prod")));
        Assert.Equal(409, refused.Status);
        Assert.Contains("A preview goes to a channel that is not production", refused.Message);
    }

    [Fact]
    public async Task Retiring_a_preview_removes_its_instance_then_its_draft_layer_in_each_store_model_and_a_layer_already_gone_counts()
    {
        using var link = new FakeLink(Gateway.Url)
        {
            Answer = (method, path, _) => (method, path) switch
            {
                ("DELETE", "app-instances/billing-fix") => (200, new JsonObject()),
                ("GET", "store/models") => (200, new JsonObject { ["models"] = new JsonArray(new JsonObject { ["name"] = "ledger" }, new JsonObject { ["name"] = "territories" }) }),
                ("DELETE", "store/models/ledger/drafts/billing-fix") => (200, new JsonObject { ["discarded"] = 3 }),
                ("DELETE", "store/models/territories/drafts/billing-fix") => (404, new JsonObject { ["error"] = "There is no draft 'billing-fix'." }),
                _ => null,
            },
        };
        Assert.Equal(["ledger"], await AppDeploy.RetirePreviewAsync(link, Gateway, "billing-fix"));
        Assert.Equal([("DELETE", "app-instances/billing-fix"), ("GET", "store/models"), ("DELETE", "store/models/ledger/drafts/billing-fix"), ("DELETE", "store/models/territories/drafts/billing-fix")],
            link.Calls.Select(c => (c.Method, c.Path)));
    }

    [Fact]
    public async Task A_preview_the_person_may_not_remove_stays_with_its_draft_layer_and_the_refusal_is_in_the_gateways_words()
    {
        using var link = new FakeLink(Gateway.Url)
        {
            Answer = (method, path, _) => (method, path) == ("DELETE", "app-instances/billing-fix") ? (403, new JsonObject { ["error"] = "This needs the publisher role." }) : null,
        };
        var refused = await Assert.ThrowsAsync<DeployException>(() => AppDeploy.RetirePreviewAsync(link, Gateway, "billing-fix"));
        Assert.Equal(403, refused.Status);
        Assert.Equal("The Gateway refused to remove the preview billing-fix (403): This needs the publisher role.", refused.Message);
        Assert.Single(link.Calls);
    }

    [Fact]
    public async Task A_gateway_that_cannot_be_reached_is_a_502_naming_its_address()
    {
        using var link = new FakeLink(Gateway.Url) { Unreachable = true };

        var refused = await Assert.ThrowsAsync<DeployException>(() => AppDeploy.SendAsync(link, Gateway, App, _ => { }));

        Assert.Equal(502, refused.Status);
        Assert.Equal("https://edge:8443 could not be reached (Connection refused).", refused.Message);
    }
}
