using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DbDataKit.Runner;
using DbDataKit.Scheduling;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataKit.Server.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// An outside agent does a Runner's and a Gateway's own work through the console's MCP endpoint, as the person who connected it: the Runner's operations and the Gateway's data source operations
/// are tools named after each server (<c>package_publish_on_plant</c>, <c>data_source_write_on_edge_gateway</c>). The agent publishes a package to <c>dev</c>, runs its task, binds its slot, adds a data
/// source and publishes a semantic model and an app; each change waits in the person's inbox on the console and runs on the server as the person once they approve it, and the reads (the run and its log) run at once.
/// </summary>
public sealed class AgentOperatesRunnerAndGatewayTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ddk-agent-operates-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<IAsyncDisposable> started = [];
    private string gatewayDirectory = null!;
    private WebApplication console = null!;
    private HttpClient http = null!;
    private string session = null!;
    private string token = null!;
    private int ids;

    public async ValueTask InitializeAsync()
    {
        // a Gateway and a Runner, each with its management listener, joined to the console only
        gatewayDirectory = Path.Combine(root, "gateway");
        Directory.CreateDirectory(Path.Combine(gatewayDirectory, "config"));
        File.WriteAllText(Path.Combine(gatewayDirectory, "config", "server.yaml"), "schemaVersion: 2\ntls: { mode: selfSigned }\n");
        var runnerDirectory = Path.Combine(root, "runner");
        Directory.CreateDirectory(runnerDirectory);
        var consoleDirectory = Path.Combine(root, "console");
        // the external model connection the agent's MCP client is registered through
        Directory.CreateDirectory(Path.Combine(consoleDirectory, "connections"));
        File.WriteAllText(Path.Combine(consoleDirectory, "connections", "outside-agents.yml"),
            "schema: connection/2\nkind: model-provider\nname: outside-agents\nmodel_provider:\n  provider: external\n  locality: cloud\n");
        // the agent is kept from reading data: starting, pausing and cancelling runs hand it no row, so the rule leaves them to the person's approval
        File.WriteAllText(Path.Combine(consoleDirectory, "agent-policy.yml"),
            "agent-policy: 1\ndata-rules:\n  - { match: { model-provider: outside-agents }, actions: { reads-data: refuse } }\n");
        console = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"), configure: TestHome.In(consoleDirectory));
        await console.StartAsync();
        await Programs.PairAsync(console, Programs.Gateway, "gateway", gatewayDirectory, ServerRole.Admin);
        await Programs.PairAsync(console, Programs.Runner, "runner", runnerDirectory, ServerRole.Admin);
        var startingGateway = RealProcess.StartGatewayAsync(gatewayDirectory);
        RealProcess.RunnerChannels(runnerDirectory, "prod", "dev");
        var startingRunner = RealProcess.StartRunnerAsync(Programs.Runner, runnerDirectory);
        try { await Task.WhenAll(startingGateway, startingRunner); }
        finally
        {
            // a server that answered is ended with the test even when the other did not
            if (startingGateway.IsCompletedSuccessfully) started.Add(startingGateway.Result.Process);
            if (startingRunner.IsCompletedSuccessfully) started.Add(startingRunner.Result.Process);
        }
        var (_, gatewayUrl) = startingGateway.Result;
        var (_, runnerUrl) = startingRunner.Result;
        await Programs.JoinedAsync(console, gatewayUrl, startingGateway.Result.Process, "Edge gateway");
        await Programs.JoinedAsync(console, runnerUrl, startingRunner.Result.Process, "Plant");
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(console.Urls.First()) };

        var ana = TestPeople.Create(console.Services, "Ana", ConsoleRole.Admin, "ana@example.com", emailVerified: true);
        session = console.Services.GetRequiredService<ISessionStore>().Create(ana.Id).Id;
        var client = (string)(await Send(HttpMethod.Post, "/api/agents/clients", new McpClientBody("claude-code", Connection: "outside-agents"))).Body!["id"]!;
        token = (string)(await Send(HttpMethod.Post, $"/api/agents/clients/{client}/tokens", new McpClientTokenBody())).Body!["token"]!;
    }

    public async ValueTask DisposeAsync()
    {
        http?.Dispose();
        if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
        foreach (var program in started) await program.DisposeAsync();
        TestFolders.Delete(root);
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> Send(HttpMethod method, string path, object? body = null, string? bearer = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (bearer is null) request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        else request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 && text[0] is '{' or '[' ? JsonNode.Parse(text) : null);
    }

    private async Task<JsonNode> Mcp(string method, JsonObject? parameters = null)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++ids, ["method"] = method, ["params"] = parameters ?? [] };
        var (status, body) = await Send(HttpMethod.Post, "/mcp", message, token);
        Assert.Equal(HttpStatusCode.OK, status);
        return body!["result"]!;
    }

    private Task<JsonNode> Call(string tool, JsonObject arguments) => Mcp("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments });

    private static string Text(JsonNode result) => (string)result["content"]![0]!["text"]!;

    /// <summary>A change the agent asked for: it waits in Ana's inbox, and runs on the server once she approves it; the server's answer.</summary>
    private async Task<JsonNode> ApprovedAsync(string tool, JsonObject arguments)
    {
        var asked = await Call(tool, arguments);
        Assert.True((bool)asked["isError"]!, Text(asked));
        Assert.Contains("waits for", Text(asked));
        var waiting = Assert.Single((await Send(HttpMethod.Get, "/api/agents/approvals")).Body!.AsArray(), a => (string)a!["tool"]! == tool && (string?)a["state"] is null or "pending")!;
        Assert.Equal("claude-code", (string)waiting["agent"]!);
        var (answered, answer) = await Send(HttpMethod.Post, $"/api/agents/approvals/{(string)waiting["id"]!}", new AnswerBody(true));
        Assert.Equal(HttpStatusCode.OK, answered);
        Assert.True((bool)answer!["ran"]!, answer.ToJsonString());
        return answer;
    }

    private static async Task<T> WaitAsync<T>(Func<Task<T?>> probe, string what) where T : class
    {
        var until = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < until)
        {
            if (await probe() is { } found) return found;
            await Task.Delay(500);
        }
        throw new TimeoutException($"Waited 90 s for {what}.");
    }

    [Fact]
    public async Task An_agent_publishes_a_package_to_dev_runs_it_and_adds_a_data_source_each_change_approved_by_the_person()
    {
        var tools = (await Mcp("tools/list"))["tools"]!.AsArray().ToDictionary(t => (string)t!["name"]!, t => t!);
        foreach (var name in new[] { "package_list_on_plant", "package_publish_on_plant", "channel_list_on_plant", "task_list_on_plant", "task_run_on_plant", "run_show_on_plant", "run_cancel_on_plant",
                     "data_source_list_on_edge_gateway", "data_source_write_on_edge_gateway", "data_source_remove_on_edge_gateway" })
            Assert.True(tools.ContainsKey(name), $"{name} is not offered: {string.Join(", ", tools.Keys)}");
        foreach (var name in new[] { "task_run_on_plant", "task_pause_on_plant", "task_resume_on_plant", "run_cancel_on_plant" })
            Assert.Equal(["writes-data"], tools[name]["annotations"]!["traits"]!.AsArray().Select(t => (string)t!));

        // the rule refuses a read of data on the console, naming the rule, and the Gateway never sees the call
        var query = await Call("semantic_model_query_on_edge_gateway", new JsonObject { ["model"] = "sales", ["request"] = new JsonObject { ["kind"] = "query" } });
        Assert.True((bool)query["isError"]!);
        Assert.Contains("'semantic-model query on edge-gateway' is refused for", Text(query));

        // the package's files go to the Runner the way the Packages screen sends them, as Ana; the agent names them by hash and size
        var ana = console.Services.GetRequiredService<IUserAccounts>().FindByEmail("ana@example.com")!;
        var relay = console.Services.GetRequiredService<ConsoleRelay>();
        var plant = console.Services.GetRequiredService<ConsoleInstances>().Registry.All().Single(i => i.Name == "Plant");
        var files = new JsonArray();
        foreach (var file in Directory.EnumerateFiles(Programs.TestPackageBuildOutput).Where(f => f.EndsWith(".dll", StringComparison.Ordinal) || f.EndsWith(".json", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var bytes = await File.ReadAllBytesAsync(file);
            var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            using var uploaded = await relay.SendAsAsync(plant, ana.Id, ana.DisplayName, HttpMethod.Put, $"api/v1/artifacts/{sha}", new ByteArrayContent(bytes), default);
            Assert.True(uploaded.IsSuccessStatusCode, $"{file}: {uploaded.StatusCode} {await uploaded.Content.ReadAsStringAsync()}");
            files.Add(new JsonObject { ["path"] = Path.GetFileName(file), ["sha256"] = sha, ["size"] = bytes.LongLength });
        }
        var manifest = PackageManifestWriter.Write(new PackageManifest("sample", null, new PackageLaunch(LaunchKind.Assembly, Assembly: "DbDataKit.Runner.TestPackage.dll"),
            new BuiltAgainst("10.0", null, "dbdatakit.runner.v1"), [new PackageTask("ok", new TaskEntry("T"), new Schedule(), [], [], [], ProgressDeclaration.Empty, TaskLimits.None, [], []),
                // a task that changes table structure: it starts only with the console's signature of the statements the person approved
                new PackageTask("ddl", new TaskEntry("T"), new Schedule(), [TaskTrigger.ByHand()], [], [], ProgressDeclaration.Empty, TaskLimits.None, [], [TaskCapabilities.Ddl]),
                // a task with a connection slot, which the agent binds in a channel; it is not run
                new PackageTask("bound", new TaskEntry("T"), new Schedule(), [TaskTrigger.ByHand()], [], [new ConnectionSlot("warehouse", "sqlserver")], ProgressDeclaration.Empty, TaskLimits.None, [], [])]));

        // the slot of the package's third task is bound in dev before it is served there (a slot that writes must be bound); the bind waits for Ana
        await ApprovedAsync("binding_set_on_plant", new JsonObject { ["package"] = "sample", ["channel"] = "dev", ["slots"] = new JsonObject { ["warehouse"] = "sales-db" } });

        // the publish waits for Ana; approved, the Runner serves version 1 in dev
        await ApprovedAsync("package_publish_on_plant", new JsonObject { ["package"] = "sample", ["channel"] = "dev", ["manifest"] = manifest, ["files"] = files, ["mode"] = "serve" });
        var shown = await Call("package_show_on_plant", new JsonObject { ["package"] = "sample" });
        Assert.False((bool)shown["isError"]!, Text(shown));
        Assert.Contains(shown["structuredContent"]!["channels"]!.AsArray(), c => (string)c!["channel"]! == "dev" && (int?)c["active"] == 1);
        Assert.Contains("sales-db", shown["structuredContent"]!.ToJsonString());

        // the version runs outside the sandbox only once an administrator allows it: Ana does, on the Runner, as the Packages screen does
        var (allowed, why) = await relay.CallAsAsync(plant, ana.Id, ana.DisplayName, HttpMethod.Put, "/api/v1/run-without-sandbox",
            new JsonObject { ["package"] = "sample", ["channel"] = "dev", ["version"] = 1, ["confirm"] = true }, default);
        Assert.True(allowed == 200, $"{allowed} {why}");

        // the run waits for Ana too; approved, the Runner starts it as her, and the agent reads how it ended and its log at once
        await WaitAsync(async () => (await Call("task_list_on_plant", new JsonObject { ["package"] = "sample" }))["structuredContent"]?["tasks"]?.AsArray().FirstOrDefault(), "the task to be scheduled");
        await ApprovedAsync("task_run_on_plant", new JsonObject { ["package"] = "sample", ["channel"] = "dev", ["task"] = "ok" });
        var id = await WaitAsync(async () => (string?)(await Call("run_list_on_plant", new JsonObject { ["package"] = "sample", ["channel"] = "dev", ["task"] = "ok" }))["structuredContent"]?["runs"]?.AsArray().FirstOrDefault()?["id"], "the run to be listed");
        var ended = await WaitAsync(async () =>
        {
            var shown = await Call("run_show_on_plant", new JsonObject { ["run"] = id });
            return (bool)shown["isError"]! || (string)shown["structuredContent"]!["run"]!["outcome"]! is "running" or "queued" ? null : shown;
        }, "the run to end");
        Assert.True((string)ended["structuredContent"]!["run"]!["outcome"]! == "succeeded", ended.ToJsonString());
        Assert.Contains(ended["structuredContent"]!["log"]!.AsArray(), l => ((string?)l!["message"])?.Contains("hello from ok", StringComparison.Ordinal) == true);

        // a task that changes table structure: the agent's run with no statements is refused by the Runner once Ana approves it, since the console signs nothing
        const string statements = "CREATE TABLE sales.orders (id int);";
        var unsigned = await Call("task_run_on_plant", new JsonObject { ["package"] = "sample", ["channel"] = "dev", ["task"] = "ddl" });
        var waitingUnsigned = Assert.Single((await Send(HttpMethod.Get, "/api/agents/approvals")).Body!.AsArray(), a => (string)a!["tool"]! == "task_run_on_plant" && (string?)a["state"] is null or "pending")!;
        Assert.Contains("waits for", Text(unsigned));
        var (_, refused) = await Send(HttpMethod.Post, $"/api/agents/approvals/{(string)waitingUnsigned["id"]!}", new AnswerBody(true));
        Assert.False((bool)refused!["ran"]!, refused.ToJsonString());
        Assert.Contains("only from the console after a person approves its statements", (string?)refused["error"]);

        // with the statements, the run waits in Ana's inbox showing them; approved, the console signs them and the Runner starts it as hers
        var asked = await Call("task_run_on_plant", new JsonObject { ["package"] = "sample", ["channel"] = "dev", ["task"] = "ddl", ["statements"] = statements });
        Assert.Contains("waits for", Text(asked));
        var pending = Assert.Single((await Send(HttpMethod.Get, "/api/agents/approvals")).Body!.AsArray(), a => (string)a!["tool"]! == "task_run_on_plant" && (string?)a["state"] is null or "pending")!;
        Assert.Contains("CREATE TABLE sales.orders", pending.ToJsonString(), StringComparison.Ordinal);
        var (_, approved) = await Send(HttpMethod.Post, $"/api/agents/approvals/{(string)pending["id"]!}", new AnswerBody(true));
        Assert.True((bool)approved!["ran"]!, approved.ToJsonString());
        var ddlRun = await WaitAsync(async () => (string?)(await Call("run_list_on_plant", new JsonObject { ["package"] = "sample", ["channel"] = "dev", ["task"] = "ddl" }))["structuredContent"]?["runs"]?.AsArray().FirstOrDefault()?["id"], "the approved run to be listed");
        Assert.NotNull(ddlRun);

        // the data source waits for Ana; approved, the Gateway writes the file as hers
        var source = "schema: connection/1\nname: scratch\nengine: duckdb\nconnection_string: 'Data Source=:memory:'\n";
        await ApprovedAsync("data_source_write_on_edge_gateway", new JsonObject { ["name"] = "scratch", ["text"] = source });
        Assert.Equal(source, File.ReadAllText(Path.Combine(gatewayDirectory, "config", "connections", "scratch.yaml")));
        var listed = await Call("data_source_list_on_edge_gateway", []);
        Assert.False((bool)listed["isError"]!, Text(listed));
        Assert.Contains(listed["structuredContent"]!["data_sources"]!.AsArray(), d => (string)d!["name"]! == "scratch");

        // a semantic model over a data source that holds its table, then an app: each publish waits for Ana and is served once she approves it
        var sales = Path.Combine(gatewayDirectory, "sales.duckdb");
        using (var database = new DuckDB.NET.Data.DuckDBConnection("Data Source=" + sales))
        {
            database.Open();
            using var create = database.CreateCommand();
            create.CommandText = "CREATE TABLE fact_sales (order_id INTEGER)";
            create.ExecuteNonQuery();
        }
        await ApprovedAsync("data_source_write_on_edge_gateway", new JsonObject { ["name"] = "sales", ["text"] = $"schema: connection/1\nname: sales\nengine: duckdb\nconnection_string: 'Data Source={sales}'\n" });
        await ApprovedAsync("semantic_model_publish_on_edge_gateway", new JsonObject { ["name"] = "sales_catalog", ["catalog"] = SalesCatalog, ["sources"] = new JsonObject { ["sqlserver_sales"] = "sales" } });
        var models = await Call("semantic_model_definitions_on_edge_gateway", []);
        Assert.Contains(models["structuredContent"]!["models"]!.AsArray(), m => (string)m!["name"]! == "sales_catalog");
        await ApprovedAsync("app_publish_on_edge_gateway", new JsonObject
        {
            ["name"] = "notes",
            ["manifest"] = "schemaVersion: 1\nname: notes\nversion: 1.0.0\nentry: index.html\nroles: [viewer]\n",
            ["files"] = new JsonObject { ["index.html"] = Convert.ToBase64String("<p>notes</p>"u8.ToArray()) },
        });
        var apps = await Call("app_list_on_edge_gateway", []);
        Assert.Contains(apps["structuredContent"]!["apps"]!.AsArray(), a => (string)a!["name"]! == "notes");

    }

    // a semantic model of one table, as small as one gets
    private const string SalesCatalog = """
        version: "0.3"
        name: sales_catalog
        sources:
          sqlserver_sales: {kind: sqlserver, dialects: [TSQL, DUCKDB]}
        tables:
          - name: fact_sales
            x_source: sqlserver_sales
            source: fact_sales
            primary_key: [order_id]
            columns:
              - {name: order_id, datatype: Integer, expression: {dialects: [{dialect: ANSI_SQL, expression: order_id}]}}
        dimensions: {}
        measures: {}
        """;
}
