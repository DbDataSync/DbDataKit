using DbDataKit.Serving.Conformance;
using DbDataGateway.Server.Serving;
using DbDataGateway.Tests.Config;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Tests.Serving;

/// <summary>
/// Plan 22a GP14 for the Store half, on SQL Server and PostgreSQL: the rows of an entity of a published Store model, with row rules from two rules tables and column rules on an attribute, are the same through the Store API, the <c>store</c> module's listener, an
/// app's data call and the <c>mcp</c> read tool, and each equals what the rules give the person (written out in <see cref="StoreOracle"/>, because the Store has no serving core to ask). The rules change between runs: a row in the rules table and the producer's
/// <c>data.changed</c>, a column rule published.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class StoreAccessConformanceTests
{
    public static IEnumerable<object[]> Engines => [[EngineNames.SqlServer], [EngineNames.Postgres]];

    private static readonly string[] People = ["ada", "bea", "cy", "dee"];

    [Theory, MemberData(nameof(Engines))]
    public async Task Every_module_that_reads_an_entity_gives_each_person_the_rows_and_columns_the_rules_give_them_before_and_after_the_rules_change(string engine)
    {
        await using var rig = await ModuleAccessRig.StartAsync(engine, "off");
        var oracle = new StoreOracle(rig);
        await rig.PublishEntitiesAsync("{ subject: east, dataset: territory, column: region, treatment: mask }", "{ subject: nullers, dataset: territory, column: region, treatment: hide }");
        var suite = new ModuleAccessSuite(oracle, [new StoreApiModule(rig), new StoreHttpModule(rig), new AppsDataModule(rig), new McpEntityModule(rig)], People, [StoreOracle.Territory]);

        Assert.Equal(["E1|********", "E2|********"], (await oracle.AskAsync("ada", StoreOracle.Territory)).Rows);
        Assert.Equal(["X1"], (await oracle.AskAsync("cy", StoreOracle.Territory)).Rows);
        var report = await suite.RunAsync("initial");

        // the producer refreshed the rules table: east also reads West
        rig.Execute("INSERT INTO rules.region_access VALUES ('east', 'West')");
        oracle.RegionAccess.Add(("east", "West"));
        rig.RefreshEntityRules("rules.region_access");
        await suite.RunAsync("rules table changed", report);

        // a new version of the model: east does not see the region at all
        await rig.PublishEntitiesOnlyAsync("{ subject: east, dataset: territory, column: region, treatment: hide }", "{ subject: nullers, dataset: territory, column: region, treatment: hide }");
        oracle.Treatments["east"] = "hide";
        Assert.Equal(["E1", "E2", "W1"], (await oracle.AskAsync("ada", StoreOracle.Territory)).Rows);
        await suite.RunAsync("column rule published", report);

        Assert.True(report.Passed, report.Describe());
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_get_and_the_schema_apply_the_column_rules_and_a_hash_mask_is_the_groups_keyed_hash(string engine)
    {
        await using var rig = await ModuleAccessRig.StartAsync(engine, "off");
        await rig.PublishEntitiesAsync("{ subject: east, dataset: territory, column: region, treatment: \"null\" }", "{ subject: emea, dataset: territory, column: region, treatment: mask, mask: hash }", "{ subject: nullers, dataset: territory, column: region, treatment: hide }");
        var api = DbDataGateway.Server.Hosting.GatewayStoreModule.ApiOf(rig.Get<Microsoft.Extensions.Options.IOptionsMonitor<DbDataGateway.Server.Configuration.GatewayOptions>>(), rig.Get<DbDataKit.State.StateDatabase>(), rig.Get<DbDataGateway.Server.Secrets.SecretsRuntime>(), rig.Get<PublishedEntityModels>());
        StoreCaller Who(string person) => new(rig.People[person].UserId, rig.People[person].Name, false, DbDataKit.Web.Trust.ServerRole.Viewer);
        static IReadOnlyDictionary<string, string> Key(string code, params (string, string)[] more) => new Dictionary<string, string>(more.ToDictionary(m => m.Item1, m => m.Item2)) { ["key.code"] = code };
        static System.Text.Json.Nodes.JsonObject Values(StoreAnswer answer) => (System.Text.Json.Nodes.JsonObject)answer.Body["values"]!;

        // east: the attribute is there as NULL; cy: not there at all; bea: a hash of the value, the same for the same value and another for another
        var asEast = Values(await api.RowAsync(Who("ada"), "sales", "territory", Key("E1"), CancellationToken.None));
        Assert.True(asEast.ContainsKey("region") && asEast["region"] is null);
        Assert.False(Values(await api.RowAsync(Who("cy"), "sales", "territory", Key("X1"), CancellationToken.None)).ContainsKey("region"));
        var e1 = (string)Values(await api.RowAsync(Who("bea"), "sales", "territory", Key("E1"), CancellationToken.None))["region"]!;
        var e2 = (string)Values(await api.RowAsync(Who("bea"), "sales", "territory", Key("E2"), CancellationToken.None))["region"]!;
        var w1 = (string)Values(await api.RowAsync(Who("bea"), "sales", "territory", Key("W1"), CancellationToken.None))["region"]!;
        Assert.Matches("^#[0-9a-f]{16}$", e1);
        Assert.Equal(e1, e2);
        Assert.NotEqual(e1, w1);
        Assert.DoesNotContain("East", e1);

        // the schema a person reads does not list an attribute their rules hide, and says what a treated one is
        var schema = api.Schema(Who("cy"), "sales").Body["entities"]!.AsArray().Single()!["attributes"]!.AsArray().Select(a => (string)a!["name"]!).ToArray();
        Assert.Equal(["code"], schema);
        var masked = api.Schema(Who("bea"), "sales").Body["entities"]!.AsArray().Single()!["attributes"]!.AsArray().Single(a => (string?)a!["name"] == "region")!;
        Assert.Equal("mask:hash", (string)masked["access"]!);
        Assert.Equal(["code", "region"], api.Schema(Who("dee"), "sales").Body["entities"]!.AsArray().Single()!["attributes"]!.AsArray().Select(a => (string)a!["name"]!).ToArray());
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task An_agent_reads_one_row_and_a_change_request_through_the_mcp_module_as_the_persons_row_and_column_rules_leave_them(string engine)
    {
        await using var rig = await ModuleAccessRig.StartAsync(engine, "off");
        await rig.PublishEntitiesAsync("{ subject: east, dataset: territory, column: region, treatment: mask }", "{ subject: nullers, dataset: territory, column: region, treatment: hide }");
        async Task<System.Text.Json.Nodes.JsonNode> Call(string person, string tool, System.Text.Json.Nodes.JsonObject arguments)
        {
            using var http = ModuleAccessRig.Trusting();
            var call = new System.Text.Json.Nodes.JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new System.Text.Json.Nodes.JsonObject { ["name"] = tool, ["arguments"] = arguments } };
            using var request = new HttpRequestMessage(HttpMethod.Post, $"https://127.0.0.1:{rig.McpPort}/mcp") { Content = new StringContent(call.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", rig.People[person].Token);
            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync())!["result"]!;
        }
        System.Text.Json.Nodes.JsonObject Row(string code) => new() { ["model"] = "sales", ["entity"] = "territory", ["key"] = new System.Text.Json.Nodes.JsonObject { ["code"] = code } };

        // one row: Ada (east) reads E1 with its region masked and does not find W1, which her rules leave out; Cy (nullers) reads X1 without its region; Dee, whom no rule names, finds nothing
        var e1 = await Call("ada", "entity_row_show", Row("E1"));
        Assert.False((bool)e1["isError"]!, e1.ToJsonString());
        Assert.Equal("********", (string)e1["structuredContent"]!["values"]!["region"]!);
        var w1 = await Call("ada", "entity_row_show", Row("W1"));
        Assert.True((bool)w1["isError"]!);
        Assert.Contains("`territory` has no such row.", (string)w1["content"]![0]!["text"]!);
        var x1 = await Call("cy", "entity_row_show", Row("X1"));
        Assert.False((bool)x1["isError"]!, x1.ToJsonString());
        Assert.False(x1["structuredContent"]!["values"]!.AsObject().ContainsKey("region"));
        Assert.True((bool)(await Call("dee", "entity_row_show", Row("E1")))["isError"]!);

        // a change request proposes three changes: an update of E1, an update of W1 and a new row Z1
        var proposed = new GroupChangeRequests(rig.Get<DbDataKit.State.StateDatabase>()).Propose("sales", new StoreCaller("u-bea", "Bea", false, DbDataKit.Web.Trust.ServerRole.Author), "regions", new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["action"] = "update", ["entity"] = "territory", ["key"] = new System.Text.Json.Nodes.JsonObject { ["code"] = "E1" }, ["expected_version"] = 1, ["values"] = new System.Text.Json.Nodes.JsonObject { ["region"] = "Eastern" } },
            new System.Text.Json.Nodes.JsonObject { ["action"] = "update", ["entity"] = "territory", ["key"] = new System.Text.Json.Nodes.JsonObject { ["code"] = "W1" }, ["expected_version"] = 1, ["values"] = new System.Text.Json.Nodes.JsonObject { ["region"] = "Western" } },
            new System.Text.Json.Nodes.JsonObject { ["action"] = "insert", ["entity"] = "territory", ["values"] = new System.Text.Json.Nodes.JsonObject { ["code"] = "Z1", ["region"] = "East" } }));
        System.Text.Json.Nodes.JsonObject Request() => new() { ["model"] = "sales", ["id"] = proposed.Id };

        // Ada sees the change of E1, its region masked, and is told two are left out; Dee, who reads no row, sees none of them; no reader sees the new row, which has no row to read yet
        var asAda = (await Call("ada", "change_request_show", Request()))["structuredContent"]!;
        var change = Assert.Single(asAda["changes"]!.AsArray())!;
        Assert.Equal(("E1", "********"), ((string)change["key"]!["code"]!, (string)change["values"]!["region"]!));
        Assert.Equal(2, (int)asAda["withheld"]!);
        var asDee = (await Call("dee", "change_request_show", Request()))["structuredContent"]!;
        Assert.Empty(asDee["changes"]!.AsArray());
        Assert.Equal(3, (int)asDee["withheld"]!);
        var asBea = (await Call("bea", "change_request_show", Request()))["structuredContent"]!;
        Assert.Equal([("E1", "Eastern"), ("W1", "Western")], asBea["changes"]!.AsArray().Select(c => ((string)c!["key"]!["code"]!, (string)c["values"]!["region"]!)));
        Assert.Equal(1, (int)asBea["withheld"]!);
    }
}
