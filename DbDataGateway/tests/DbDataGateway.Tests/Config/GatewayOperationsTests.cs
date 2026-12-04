using System.Text.Json.Nodes;
using DbDataKit.Identity;
using DbDataKit.Operations;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.Serving;
using DbDataGateway.Tests.Support;
using DuckDB.NET.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataGateway.Tests.Config;

/// <summary>
/// The Gateway's own operations through the real host: each answers with an output that fits the closed schema it lists (the console refuses one that does not), as the person, with their home
/// groups deciding the data sources; the role is the pipeline's, so a person without it is refused before anything runs, naming the role.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class GatewayOperationsTests : IAsyncLifetime
{
    private const string Request = """
        {"spec_version": "0.3", "kind": "query",
         "query": {"measures": ["orders.net_revenue"], "limit": 100, "attributes": ["customers.region"]}}
        """;

    private readonly string dataDirectory = Path.Combine(Path.GetTempPath(), "dbgateway-ops-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication? app;

    public ValueTask InitializeAsync()
    {
        var config = GatewayConfigFile.DirectoryIn(dataDirectory);
        Directory.CreateDirectory(config);
        File.WriteAllText(Path.Combine(config, "server.yaml"), "schemaVersion: 2\ntls: { mode: selfSigned }\n");
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (app is not null) { await app.StopAsync(); await app.DisposeAsync(); }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        TestFolder.Delete(dataDirectory);
    }

    private async Task<(McpServices Mcp, Func<string, ServerRole, OperationCaller> Person)> StartAsync()
    {
        var warehouse = Path.Combine(dataDirectory, "warehouse.duckdb");
        using (var c = new DuckDBConnection($"Data Source={warehouse}"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "semantic", "seed.sql"));
            cmd.ExecuteNonQuery();
        }
        var settings = new Dictionary<string, string?>
        {
            ["Gateway:DataDirectory"] = dataDirectory, ["Gateway:Management:Enabled"] = "false", ["Gateway:Modules:0"] = "mcp", ["Gateway:FlightSql:Listen"] = "https://127.0.0.1:0",
            ["Gateway:DataSources:warehouse:Provider"] = "duckdb", ["Gateway:DataSources:warehouse:ConnectionString"] = $"Data Source={warehouse}",
            ["Gateway:Semantic:Models:0:Catalog"] = Path.Combine(AppContext.BaseDirectory, "semantic", "catalog.yaml"),
            ["Gateway:Semantic:Models:0:Sources:sqlserver_sales"] = "warehouse",
        };
        HomeSeed.Open(settings, ["warehouse"], group: "analysts");
        app = await TestPorts.StartAsync(() =>
        {
            settings["Gateway:Mcp:Listen"] = $"https://127.0.0.1:{TestPorts.Free()}";
            return GatewayHost.Build([], b => b.Configuration.AddInMemoryCollection(settings));
        });
        var state = app.Services.GetRequiredService<StateDatabase>();
        var serverId = GatewayStoreModule.ServerIdOf(app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue, state);
        OperationCaller Person(string name, ServerRole roles)
        {
            var (user, _) = HomeSeed.Person(state, name, $"{name.ToLowerInvariant()}@example.invalid", "analysts");
            new HomeDirectory(state).Assign(AssignmentSubject.User(user.Id), serverId, roles);
            return McpTools.CallerOf(new StoreCaller(user.Id, name, false, roles, Groups: ["analysts"])) with { Connection = OperationConnection.Web, Via = null };
        }
        return (app.Services.GetRequiredService<McpServices>(), Person);
    }

    /// <summary>Checks every output against the operation's closed schema, as the console does with a server's answer.</summary>
    private sealed class SchemaCheck : IOperationResultStage
    {
        public ValueTask<JsonObject> ShapeAsync(Operation operation, OperationCaller caller, JsonObject output, CancellationToken cancellation) => ValueTask.FromResult(output);
    }

    [Fact]
    public async Task Each_read_answers_as_the_person_with_an_output_that_fits_its_schema()
    {
        var (mcp, person) = await StartAsync();
        var ada = person("Ada", ServerRole.Viewer);
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Results = [new SchemaCheck()] });
        var operations = mcp.Operations;

        async Task<JsonObject> Run(Operation operation, JsonObject input)
        {
            var result = await pipeline.InvokeAsync(operation, ada, input);
            Assert.True(result.Ok, result.Error?.Message);
            Assert.Empty(operation.CheckOutput(result.Output!));
            return result.Output!;
        }

        Assert.Contains("sales_catalog", (await Run(operations.SemanticModelListing, [])).ToJsonString());
        Assert.NotEmpty((await Run(operations.SemanticModelDescribe, new() { ["model"] = "sales_catalog" }))["measures"]!.AsArray());
        Assert.NotEmpty((await Run(operations.SemanticModelQuery, new() { ["model"] = "sales_catalog", ["request"] = JsonNode.Parse(Request) }))["rows"]!.AsArray());
        Assert.Empty((await Run(operations.ViewListing, []))["views"]!.AsArray());
        Assert.Empty((await Run(operations.EntityModelListing, []))["models"]!.AsArray());

        // a model the group does not serve is the operation's failure in the store's words
        var missing = await pipeline.InvokeAsync(operations.EntityModelDescribe, ada, new JsonObject { ["model"] = "nowhere" });
        Assert.Equal((OperationErrorKinds.Failed, OperationFailures.NotFound), (missing.Error!.Kind, missing.Error.Reason));
    }

    [Fact]
    public async Task A_person_without_the_role_is_refused_before_anything_runs_naming_the_role()
    {
        var (mcp, person) = await StartAsync();
        var nobody = person("Nobody", ServerRole.None);

        var refused = await new OperationPipeline().InvokeAsync(mcp.Operations.SemanticModelQuery, nobody, new JsonObject { ["model"] = "sales_catalog", ["request"] = JsonNode.Parse(Request) });

        Assert.Equal(OperationErrorKinds.Role, refused.Error!.Kind);
        Assert.Contains("needs the role 'viewer'", refused.Error.Message);
    }

    [Fact]
    public async Task Writing_master_data_needs_author_which_an_administrator_holds()
    {
        var (mcp, person) = await StartAsync();
        var input = new JsonObject { ["model"] = "nowhere", ["changes"] = new JsonArray() };

        var operating = await new OperationPipeline().InvokeAsync(mcp.Operations.EntityRowWrite, person("Olly", ServerRole.Operator), input);
        // an administrator holds every role, author too: the call passes the decision point and reaches the store, which serves no such model
        var administering = await new OperationPipeline().InvokeAsync(mcp.Operations.EntityRowWrite, person("Ada", ServerRole.Admin), (JsonObject)input.DeepClone());

        Assert.Equal(OperationErrorKinds.Role, operating.Error!.Kind);
        Assert.StartsWith("'entity-row write' needs the role 'author', and ", operating.Error.Message);
        Assert.EndsWith(" holds operator, viewer here. Nothing ran.", operating.Error.Message);
        Assert.Equal(OperationErrorKinds.Failed, administering.Error!.Kind);
    }
}
