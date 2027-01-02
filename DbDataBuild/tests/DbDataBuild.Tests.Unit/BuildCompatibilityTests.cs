using System.Net;
using DbDataBuild.Cli;
using DbDataKit.Build.Core;
using DbDataKit.Build.Models;
using DbDataKit.Build.Planning;
using DbDataKit.Lineage;
using DbDataKit.Schema.Planning;
using DbDataKit.Serving.Notify;
using DbDataKit.Web.Trust;
using static DbDataBuild.Tests.Unit.TestSupport;
using DbDataKit.Build.Commands;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataBuild.Tests.Unit;

/// <summary>
/// Build's apply: a plan that drops, renames away or retypes a column another node reads is held (DDB-444) naming the reader and its channel, whatever channel it is served in, until the reader is published without the
/// column or the person confirms it; the confirmation is recorded. The Gateway's nodes are a fake here (the real Gateway's <c>definitions</c> are tested in <c>DbDataGateway.Tests</c>): what is under test is which columns Build asks about, how
/// a table is named, and what is done with the answer.
/// </summary>
public sealed class BuildCompatibilityTests
{
    private static PlanStep Ddl(string id, string obj, string description, params string[] reasons) =>
        new(id, StepType.Ddl, obj, description, "ALTER TABLE x", reasons.Contains("col.removed") || reasons.Contains("col.type.other") ? RiskClass.Destructive : RiskClass.Safe, reasons, null, []);

    private static Plan PlanWith(params PlanStep[] steps) => new("2026-11-12-abcd1234", EngineNames.SqlServer, null, false, "0.1.0", [], [], steps, []);

    private static readonly Dictionary<string, string?> Env = new()
    {
        ["DBDATAKIT_BUILD_SQLSERVER_READ"] = "Server=db.example;Database=Sales;User Id=r;Password=hunter2",
        ["DBDATAKIT_BUILD_SQLSERVER_WRITE"] = "Server=db.example;Database=Sales;User Id=w;Password=hunter2",
    };

    private static ProjectConfig Config()
    {
        var diagnostics = new List<Diagnostic>();
        return ProjectConfigLoader.LoadFromProject(NewProjectDir(), diagnostics);
    }

    [Fact]
    public void Only_the_steps_that_take_a_column_away_are_asked_about()
    {
        var plan = PlanWith(
            Ddl("1", "marts.fct", "drop column price", "col.removed"),
            Ddl("2", "marts.fct", "rename column qty to quantity", "col.renamed"),
            Ddl("3", "marts.fct", "alter column note", "col.type.other"),
            Ddl("4", "marts.fct", "alter column wide", "col.type.widen"),
            Ddl("5", "marts.fct", "alter column opt", "col.null.relax"),
            Ddl("6", "marts.fct", "add column extra", "col.added"));
        Assert.Equal([("1", "drop", "price"), ("2", "rename", "qty"), ("3", "retype", "note")], BuildCompatibility.Steps(plan).Select(s => (s.Step.Id, s.Verb, s.Column)));
    }

    [Fact]
    public void The_columns_a_plan_takes_away_are_named_as_the_lineage_graph_names_them_and_read_back_from_what_a_dry_run_records()
    {
        // what apply_plan's dry run records, for the control service that asks the Gateways linked with the Runner before the approved run is queued
        var config = Config();
        var plan = PlanWith(Ddl("1", "marts.fct", "drop column price", "col.removed"), Ddl("6", "marts.fct", "add column extra", "col.added"));
        var changes = BuildCompatibility.Changes(plan, config, name => Env.GetValueOrDefault(name));
        var definition = BuildLineage.IdentityOf(config, name => Env.GetValueOrDefault(name))(EngineNames.SqlServer);
        var dataset = LineageIdentity.Dataset(definition, "marts", "fct");
        var change = Assert.Single(changes);
        Assert.Equal((LineageIdentity.Column(definition, dataset, "price"), dataset.ToString()), (change.ColumnId, change.DatasetId));
        Assert.StartsWith("drop the column 'price' of 'marts.fct' (step 1", change.Description, StringComparison.Ordinal);

        var report = new ApplyPlanContractReport(true, DbDataKit.Runner.RunnerProtocol.StatementsDigest("plan text"), changes);
        var read = ApplyPlanContract.Read(System.Text.Json.Nodes.JsonNode.Parse(ApplyPlanContract.Write(report).ToJsonString()));
        Assert.Equal((true, report.PlanDigest), (read!.DryRun, read.PlanDigest));
        Assert.Equal(changes, read.Dropped);
        Assert.Null(ApplyPlanContract.Read(new System.Text.Json.Nodes.JsonObject { ["dropped"] = new System.Text.Json.Nodes.JsonArray() }));
    }

    private sealed class Links(params GatewayLink[] all) : IGatewayLinks
    {
        public IReadOnlyList<GatewayLink> All() => all;
    }

    private sealed class Fake(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(answer());
        }
    }

    private static GatewayLineageClient Client(Fake gateway) =>
        new(new Links(new GatewayLink("edge", new Uri("https://127.0.0.1:1"), "edge")), (_, _) => Task.FromResult<HttpMessageHandler>(gateway));

    private const string ProdModel = "dbdatakit://g~prod/semantic-model/sales-dw/sales";
    private const string TestModel = "dbdatakit://g~test/semantic-model/sales-dw/sales";
    private const string ProdPage = "dbdatakit://g~prod/page/sales-dw/sales";
    private const string TestPage = "dbdatakit://g~test/page/sales-dw/sales";

    private static Fake Serving(IEnumerable<DependencyNode> nodes)
    {
        var document = LineageJson.Write(LineageGraph.Empty);
        document["definitions"] = LineageJson.WriteDefinitions(nodes);
        return new Fake(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(document.ToJsonString(), System.Text.Encoding.UTF8, "application/json") });
    }

    /// <summary>The Gateway's nodes as they name the table the plan changes: the semantic model `sales` reads the price in production and in test, and the dashboard `sales` of each channel reads the model.</summary>
    private static Fake GatewayWith(ProjectConfig config)
    {
        var definition = BuildLineage.IdentityOf(config, name => Env.GetValueOrDefault(name))(EngineNames.SqlServer);
        var dataset = LineageIdentity.Dataset(definition, "marts", "fct").ToString();
        DependencyNode Node(string id, string kind, IReadOnlyList<TableRead> reads, IReadOnlyList<EntityModelRead>? models = null) =>
            new(id, new PackageNode(new PackageNodeKey("sales-dw", kind, "sales"), reads, [], NodeReports.None, models));
        return Serving(
        [
            Node(ProdModel, NodeKinds.SemanticModel, [new TableRead(dataset, ["price"])]), Node(TestModel, NodeKinds.SemanticModel, [new TableRead(dataset, ["price"])]),
            Node(ProdPage, NodeKinds.Page, [], [new EntityModelRead(ProdModel, ["orders.revenue"])]), Node(TestPage, NodeKinds.Page, [], [new EntityModelRead(TestModel, ["orders.revenue"])]),
        ]);
    }

    [Fact]
    public async Task A_dropped_column_a_dashboard_reads_is_held_naming_the_dashboard_and_each_channel()
    {
        var config = Config();
        var gateway = GatewayWith(config);
        var plan = PlanWith(Ddl("1", "marts.fct", "drop column price", "col.removed"));

        var (held, used, note) = await BuildCompatibility.CheckAsync(plan, config, name => Env.GetValueOrDefault(name), [], _ => Client(gateway));

        Assert.Null(note);
        var warning = Assert.Single(held);
        Assert.Equal("DDB-444", warning.Code);
        Assert.Contains($"the page 'sales' of 'sales-dw' ({TestPage}) reads the semantic-model 'sales'", warning.Found);
        Assert.Contains($"the page 'sales' of 'sales-dw' ({ProdPage})", warning.Found);
        Assert.Contains("reads 'price' of '", warning.Found);
        Assert.Contains("--allow-consumer " + TestPage, warning.Found);
        Assert.Empty(used);
    }

    [Fact]
    public async Task A_retyped_column_is_named_as_retyped()
    {
        var config = Config();
        var plan = PlanWith(Ddl("3", "marts.fct", "alter column price", "col.type.other"));
        var (held, _, _) = await BuildCompatibility.CheckAsync(plan, config, name => Env.GetValueOrDefault(name), [], _ => Client(GatewayWith(config)));
        Assert.Contains("which the change retypes", Assert.Single(held).Found);
    }

    [Fact]
    public async Task A_column_nobody_reads_and_a_plan_that_drops_nothing_pass()
    {
        var config = Config();
        var gateway = GatewayWith(config);
        var other = PlanWith(Ddl("1", "marts.fct", "drop column discount", "col.removed"));
        Assert.Empty((await BuildCompatibility.CheckAsync(other, config, name => Env.GetValueOrDefault(name), [], _ => Client(gateway))).Held);
        var adds = PlanWith(Ddl("1", "marts.fct", "add column extra", "col.added"));
        var before = gateway.Calls;
        Assert.Empty((await BuildCompatibility.CheckAsync(adds, config, name => Env.GetValueOrDefault(name), [], _ => Client(gateway))).Held);
        Assert.Equal(before, gateway.Calls);                       // a plan that takes nothing away asks nothing
    }

    [Fact]
    public async Task After_the_readers_are_republished_without_the_column_the_plan_goes_through()
    {
        var config = Config();
        var republished = Serving([]);
        var plan = PlanWith(Ddl("1", "marts.fct", "drop column price", "col.removed"));
        var (held, _, _) = await BuildCompatibility.CheckAsync(plan, config, name => Env.GetValueOrDefault(name), [], _ => Client(republished));
        Assert.Empty(held);
        Assert.Equal(1, republished.Calls);
    }

    [Fact]
    public async Task Each_reader_is_confirmed_by_name_and_channel_or_node_and_the_confirmations_used_are_returned_for_the_record()
    {
        var config = Config();
        var plan = PlanWith(Ddl("1", "marts.fct", "drop column price", "col.removed"));
        Func<string, string?> env = name => Env.GetValueOrDefault(name);

        var partial = await BuildCompatibility.CheckAsync(plan, config, env, ["sales@prod"], _ => Client(GatewayWith(config)));
        var warning = Assert.Single(partial.Held).Found;
        Assert.Contains(TestPage, warning);
        Assert.DoesNotContain(ProdPage, warning);

        var all = await BuildCompatibility.CheckAsync(plan, config, env, ["sales@prod", TestModel, TestPage], _ => Client(GatewayWith(config)));
        Assert.Empty(all.Held);
        Assert.Equal([TestPage, TestModel, "sales@prod"], all.ConfirmationsUsed);

        var byName = await BuildCompatibility.CheckAsync(plan, config, env, ["sales"], _ => Client(GatewayWith(config)));
        Assert.Empty(byName.Held);
        Assert.Equal(["sales"], byName.ConfirmationsUsed);
    }

    [Fact]
    public async Task A_run_given_no_nodes_says_it_asked_nobody()
    {
        var plan = PlanWith(Ddl("1", "marts.fct", "drop column price", "col.removed"));
        var (held, _, note) = await BuildCompatibility.CheckAsync(plan, Config(), name => Env.GetValueOrDefault(name), []);
        Assert.Empty(held);
        Assert.Contains("no serving group's nodes to ask", note);
    }
}
