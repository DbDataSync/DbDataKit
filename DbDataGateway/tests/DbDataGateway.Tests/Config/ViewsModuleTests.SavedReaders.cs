using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataGateway.Tests.Support;

namespace DbDataGateway.Tests.Config;

/// <summary>The compatibility check of a change to a served model counts the dashboards and queries people saved, on the real host: the warning, the confirmation, its audit, and what each saved item says afterwards.</summary>
public sealed partial class ViewsModuleTests
{
    [Fact]
    public async Task A_publish_that_drops_a_measure_people_saved_warns_once_goes_ahead_confirmed_and_each_saved_item_then_says_it_is_gone()
    {
        await StartAsync();
        var state = Get<StateDatabase>();
        var (ada, _) = HomeSeed.Person(state, "Ada", "ada@example.invalid", Analysts);
        var (cy, _) = HomeSeed.Person(state, "Cy", "cy@example.invalid", Analysts);
        PublishModel();
        foreach (var (who, page) in new[] { (ada, "board"), (cy, "overview") })
            Assert.Equal(HttpStatusCode.OK, (await ManagementAsync(HttpMethod.Put, $"/api/v1/my/pages/{page}", who.Id, ServerRole.Viewer, new JsonObject { ["text"] = Dashboard() })).Status);
        var query = $"/api/v1/my/queries/{Model}/regions";
        Assert.Equal(HttpStatusCode.OK, (await ManagementAsync(HttpMethod.Put, query, ada.Id, ServerRole.Viewer, new JsonObject { ["request"] = JsonNode.Parse(Request()) })).Status);

        var without = CatalogText.Replace("orders.net_revenue", "orders.revenue_net", StringComparison.Ordinal);
        var publish = new JsonObject { ["catalog"] = without, ["sources"] = new JsonObject { ["sqlserver_sales"] = Source }, ["expected_version"] = 1 };
        var model = $"/api/v1/semantic-models/{Model}";
        var held = await ManagementAsync(HttpMethod.Put, model, "admin", ServerRole.Admin, publish.DeepClone());

        Assert.Equal((HttpStatusCode.Conflict, "compatibility"), (held.Status, (string)held.Body!["code"]!));
        Assert.Empty(held.Body["findings"]!.AsArray());
        var saved = Assert.Single(held.Body["saved_readers"]!.AsArray())!;
        Assert.Equal(("orders.net_revenue", "removed", 2, 0, 1), ((string)saved["member"]!, (string)saved["change"]!, (int)saved["dashboards"]!, (int)saved["reports"]!, (int)saved["queries"]!));
        Assert.Contains("'orders.net_revenue' is used by 2 saved user dashboards and 1 saved query, and the change removes it from the semantic model 'sales_catalog': dashboard 'board'", (string)saved["text"]!);
        Assert.Contains("query 'regions' (ada@example.invalid)", (string)held.Body["error"]!);
        Assert.Equal(1, (int)(await ManagementAsync(HttpMethod.Get, model, "admin", ServerRole.Admin)).Body!["current_version"]!);

        // a publisher who is not an administrator is not told who saved what
        var publisher = await ManagementAsync(HttpMethod.Delete, model, "publisher", ServerRole.Publisher);
        if (publisher.Status == HttpStatusCode.Conflict) Assert.DoesNotContain("ada@example.invalid", publisher.Body!.ToJsonString());

        publish["confirm_compatibility"] = true;
        var published = await ManagementAsync(HttpMethod.Put, model, "admin", ServerRole.Admin, publish);
        Assert.Equal((HttpStatusCode.OK, 2), (published.Status, (int)published.Body!["version"]!));
        var audited = new AuditLog(state, DbDataGateway.Server.State.GatewayState.ServiceId).Read(new AuditQuery(VerbPrefix: "management.compatibility_confirm", Limit: 10));
        Assert.Contains("removed orders.net_revenue", Assert.Single(audited).Entry.ToString());

        var opened = await ManagementAsync(HttpMethod.Get, "/api/v1/my/pages/board", ada.Id, ServerRole.Viewer);
        Assert.Equal("'orders.net_revenue' of the semantic model 'sales_catalog' is gone.", (string)opened.Body!["problem"]!);
        var render = await ManagementAsync(HttpMethod.Post, "/api/v1/my/pages/board/render", ada.Id, ServerRole.Viewer, new JsonObject { ["parameters"] = new JsonObject(), ["layout"] = "desk" });
        Assert.Contains("'orders.net_revenue' of the semantic model 'sales_catalog' is gone.", (string)render.Body!["message"]!);
        var reopened = await ManagementAsync(HttpMethod.Get, query, ada.Id, ServerRole.Viewer);
        Assert.Equal("'orders.net_revenue' of the semantic model 'sales_catalog' is gone.", (string)reopened.Body!["problem"]!);

        // serving the first version again drops the renamed measure, which nothing saved uses: nothing to warn of
        Assert.Equal(HttpStatusCode.OK, (await ManagementAsync(HttpMethod.Post, model + "/rollback", "admin", ServerRole.Admin, new JsonObject())).Status);
    }
}
