using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Lineage;
using DbDataKit.Runner;
using DbDataKit.Runner.Api;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataRunner.Tests;

/// <summary>
/// The compatibility check on a real runner: the example of docs/lineage.md, the Sync package <c>erp-copy</c> that fills <c>staging.orders</c> and the Build package <c>sales-dw</c> whose model <c>fct_orders</c> reads it, both with the slot
/// <c>warehouse</c> bound to one connection.
/// </summary>
public sealed class CompatibilityTests
{
    private const string Channel = "dev";

    private static readonly string[] AllColumns = ["order_id", "customer_id", "amount", "updated_at"];

    // the package-lineage file of a package with one node that reads one table and writes another, both named by their slot
    private static byte[] Lineage(string project, string kind, string name, (string Slot, string Engine, string Table) from, IReadOnlyList<string> reads, (string Slot, string Engine, string Table) to, IReadOnlyList<(string Column, string Type)> writes)
    {
        string Id((string Slot, string Engine, string Table) t) => LineageIdentity.Dataset(PackageLineage.SlotConnection(t.Slot, t.Engine), t.Table.Split('.')[0], t.Table.Split('.')[1]).ToString();
        var key = new PackageNodeKey(project, kind, name);
        var graph = new LineageGraph([new LineageNode(Id(from), NodeKind.Dataset, from.Table), new LineageNode(Id(to), NodeKind.Dataset, to.Table)],
            [new LineageEdge(Id(from), Id(to), EdgeKind.Derives, Granularity.Table, Confidence.Derived, Node: key.Reference)]);
        var node = new PackageNode(key, [new TableRead(Id(from), reads)], [new TableWrite(Id(to), [.. writes.Select(w => new WrittenColumn(w.Column, w.Type))], ["order_id"])], NodeReports.None);
        return PackageLineage.Bytes(PackageLineage.Write(graph, [node]));
    }

    private static byte[] Copy(params (string Column, string Type)[] columns) =>
        Lineage("erp-copy", "sync-mapping", "erp/orders", ("erp", EngineNames.SqlServer, "dbo.orders"), AllColumns, ("warehouse", EngineNames.Postgres, "staging.orders"), columns);

    private static readonly (string, string)[] Orders = [("order_id", "bigint"), ("customer_id", "bigint"), ("amount", "numeric(18,2)"), ("updated_at", "timestamptz")];

    private static FakePackage Package(string name, string version, byte[] lineage, params string[] slots)
    {
        var package = FakePackage.Make(name, version, SamplePackage.Task("load") with { Connections = [.. slots.Select(s => new ConnectionSlot(s, s == "erp" ? EngineNames.SqlServer : EngineNames.Postgres))] });
        package.Files[PackageLineage.Path] = lineage;
        return package;
    }

    private static void WriteConnection(RunnerHarness h, string name, string engine)
    {
        Directory.CreateDirectory(Path.Combine(h.Directory, "connections"));
        File.WriteAllText(Path.Combine(h.Directory, "connections", name + ".yaml"),
            $"schema: connection/1\nname: {name}\nengine: {engine}\naddress: {{ host: {name}.example, database: {name} }}\nauth: {{ mode: integrated }}\n");
    }

    private static async Task<(HttpStatusCode Status, JsonNode? Body)> PublishAsync(PublisherClient client, FakePackage package, string mode, bool confirm = false)
    {
        await package.UploadAllAsync(client);
        var body = JsonSerializerBody(package.Body(Channel, mode));
        if (confirm) body["confirm_compatibility"] = true;
        return await client.SendAsync(HttpMethod.Put, $"/api/v1/definitions/integration/{package.Name}", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ServerRole.Admin);
    }

    private static JsonObject JsonSerializerBody(object body) => (JsonObject)JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(body))!;

    [Fact]
    public async Task A_version_of_erp_copy_that_stops_copying_amount_is_held_naming_sales_dw_and_fct_orders_and_is_served_once_confirmed()
    {
        await using var h = new RunnerHarness();
        WriteConnection(h, "erp", EngineNames.SqlServer);
        WriteConnection(h, "dw", EngineNames.Postgres);
        await h.StartAsync();
        using var client = await PublisherClient.PairAsync(h, "ci", ServerRole.Admin | ServerRole.Publisher);
        async Task Bind(string package, object slots)
        {
            var (status, body) = await client.JsonAsync(HttpMethod.Put, $"/api/v1/bindings/{Channel}/integration/{package}", new { slots }, ServerRole.Admin);
            Assert.True(status == HttpStatusCode.OK, body?.ToJsonString());
        }
        await Bind("erp-copy", new { erp = "erp", warehouse = "dw" });
        await Bind("sales-dw", new { warehouse = "dw" });

        var (first, answer) = await PublishAsync(client, Package("erp-copy", "1", Copy(Orders), "erp", "warehouse"), "serve");
        Assert.True(first == HttpStatusCode.OK, answer?.ToJsonString());
        var model = Lineage("sales-dw", "build-model", "fct_orders", ("warehouse", EngineNames.Postgres, "staging.orders"), ["order_id", "customer_id", "amount"],
            ("warehouse", EngineNames.Postgres, "mart.fct_orders"), [("order_id", "bigint"), ("customer_id", "bigint"), ("amount", "numeric(18,2)")]);
        (first, answer) = await PublishAsync(client, Package("sales-dw", "1", model, "warehouse"), "serve");
        Assert.True(first == HttpStatusCode.OK, answer?.ToJsonString());

        // a version that stops copying amount is held, naming the reader, its project and the column; nothing moves
        var withoutAmount = Package("erp-copy", "2", Copy([.. Orders.Where(c => c.Item1 != "amount")]), "erp", "warehouse");
        var (held, warning) = await PublishAsync(client, withoutAmount, "serve");
        Assert.Equal(HttpStatusCode.Conflict, held);
        Assert.Equal(RunnerRefusalCodes.Compatibility, (string?)warning!["code"]);
        var finding = Assert.Single(CompatibilityJson.Read(warning["findings"]));
        Assert.Equal(("sales-dw", "build-model", "fct_orders", "amount", ColumnChanges.Removed), (finding.Project, finding.Kind, finding.Name, finding.Column, finding.Change));
        Assert.Contains("'fct_orders' of 'sales-dw'", (string)warning["error"]!);
        Assert.Contains("confirm_compatibility", (string)warning["error"]!);
        var publisher = new RunnerPublishing(h.State).Publisher;
        Assert.Equal(1, publisher.Head(RunnerPublishing.Kind, "erp-copy", Channel)!.Active);

        // confirmed, it serves, and the confirmation is in the audit and the version's note
        var (served, done) = await PublishAsync(client, withoutAmount, "serve", confirm: true);
        Assert.True(served == HttpStatusCode.OK, done?.ToJsonString());
        Assert.Equal(2, publisher.Head(RunnerPublishing.Kind, "erp-copy", Channel)!.Active);
        var audited = Assert.Single(h.Audit.Read(new AuditQuery(Verb: RunnerPublishing.CompatibilityConfirmedVerb, Limit: 10)));
        Assert.Contains("fct_orders", audited.Entry.Detail);
        Assert.Contains("compatibility warning confirmed by", new DefinitionStore(h.State).Get(RunnerPublishing.Kind, "erp-copy", 2)!.Note);

        // a version that removes a column no node reads serves without a warning
        var (quiet, plain) = await PublishAsync(client, Package("erp-copy", "3", Copy([.. Orders.Where(c => c.Item1 is not ("amount" or "updated_at"))]), "erp", "warehouse"), "serve");
        Assert.True(quiet == HttpStatusCode.OK, plain?.ToJsonString());
        Assert.Null(plain!["compatibility"]);
        Assert.Equal(3, publisher.Head(RunnerPublishing.Kind, "erp-copy", Channel)!.Active);

        // a staged version that retypes a column sales-dw reads waits for an administrator with the warning as its hold; the activation is held too, and goes ahead confirmed
        var retyped = Package("erp-copy", "4", Copy([("order_id", "bigint"), ("customer_id", "text")]), "erp", "warehouse");
        var (staged, stage) = await PublishAsync(client, retyped, "stage");
        Assert.True(staged == HttpStatusCode.OK, stage?.ToJsonString());
        Assert.True((bool)stage!["compatibility"]!["held"]!);
        Assert.Equal(ColumnChanges.Retyped, Assert.Single(CompatibilityJson.Read(stage["compatibility"]!["findings"])).Change);
        var (refused, why) = await client.JsonAsync(HttpMethod.Post, "/api/v1/definitions/integration/erp-copy/activate", new { channel = Channel, anyway = true }, ServerRole.Admin);
        Assert.Equal(HttpStatusCode.Conflict, refused);
        Assert.Equal(RunnerRefusalCodes.Compatibility, (string?)why!["code"]);
        var (activated, moved) = await client.JsonAsync(HttpMethod.Post, "/api/v1/definitions/integration/erp-copy/activate", new { channel = Channel, anyway = true, confirm_compatibility = true }, ServerRole.Admin);
        Assert.True(activated == HttpStatusCode.OK, moved?.ToJsonString());
        Assert.Equal(4, publisher.Head(RunnerPublishing.Kind, "erp-copy", Channel)!.Active);
        Assert.Contains(publisher.EventsOf(RunnerPublishing.Kind, "erp-copy"), e => e.Action == "activate" && e.Note?.Contains("compatibility warning confirmed by", StringComparison.Ordinal) == true);

        // the console's question: the same check of a move, without the move
        var (asked, check) = await h.CallAsync(HttpMethod.Post, "/api/v1/definitions/integration/erp-copy/compatibility", ServerRole.Viewer, new { act = "rollback", channel = Channel });
        Assert.True(asked == HttpStatusCode.OK, check?.ToJsonString());
        Assert.True((bool)check!["described"]!);
        Assert.Single(LineageJson.ReadDefinitions(new JsonObject { ["definitions"] = check["before"]!.DeepClone() }));
        var back = Assert.Single(CompatibilityJson.Read(check["findings"]));
        Assert.Equal(("customer_id", ColumnChanges.Retyped, "text", "bigint"), (back.Column, back.Change, back.TypeBefore, back.TypeAfter));
    }
}
