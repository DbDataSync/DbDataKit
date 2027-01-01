using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Server;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The console and a runner (plan 28a R19), against a fake runner: the product kind, the roles a signed-in person holds there (the runner's own check decides, from the token the relay signs), and the relay's allowlist, which passes the documented management
/// calls and nothing else of a runner's API (not the publisher's uploads and publishes, not a webhook, not a setting).
/// </summary>
public sealed class ConsoleRunnerTests : IAsyncLifetime
{
    private readonly ConsoleRunnerRelay rig = new();

    public ValueTask InitializeAsync() => rig.InitializeAsync();

    public ValueTask DisposeAsync() => rig.DisposeAsync();

    private string directory => rig.Directory;
    private WebApplication app => rig.App;
    private HttpClient http => rig.Http;
    private PairableServer runner => rig.Runner;
    private string admin => rig.Admin;
    private string viewer => rig.Viewer;
    private ConcurrentQueue<string> reached => rig.Reached;
    private const string Id = ConsoleRunnerRelay.Id;

    private string Session(ConsoleRole role) => rig.Session(role);

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, string session, string? body = null) => rig.Send(method, path, session, body);

    private static string Relay(string path) => ConsoleRunnerRelay.Relay(path);

    private static string Sample(ServerProducts.RunnerRoute route) => ConsoleRunnerRelay.Sample(route);

    private static ServerProducts.RunnerRoute RouteOf(string row) => ConsoleRunnerRelay.RouteOf(row);

    private Task HoldOnly(ServerRole ceiling) => rig.HoldOnly(ceiling);

    [Fact]
    public async Task A_runner_is_listed_with_its_product_and_its_health_like_any_server()
    {
        var list = JsonNode.Parse(await (await Send(HttpMethod.Get, "/api/instances", admin)).Content.ReadAsStringAsync())!.AsArray();
        var row = Assert.Single(list)!;
        Assert.Equal("dbdatakit-runner", (string)row["product"]!);
        Assert.Equal("Runner", (string)row["name"]!);
        Assert.True((bool)row["reachable"]!);
        Assert.True((bool)row["ready"]!);
    }

    [Fact]
    public async Task The_status_runs_instances_and_packages_are_relayed_and_the_query_goes_through_untouched()
    {
        Assert.Equal("sample", (string)JsonNode.Parse(await (await Send(HttpMethod.Get, Relay("api/v1/status"), viewer)).Content.ReadAsStringAsync())!["tasks"]![0]!["package"]!);
        Assert.Equal("true", (string)JsonNode.Parse(await (await Send(HttpMethod.Get, Relay("api/v1/instances?all=true"), viewer)).Content.ReadAsStringAsync())!["all"]!);
        Assert.Equal("?package=sample&channel=dev&outcome=failed", (string)JsonNode.Parse(await (await Send(HttpMethod.Get, Relay("api/v1/runs?package=sample&channel=dev&outcome=failed"), viewer)).Content.ReadAsStringAsync())!["query"]!);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, Relay("api/v1/definitions/integration"), viewer)).StatusCode);
        Assert.Equal("sample", (string)JsonNode.Parse(await (await Send(HttpMethod.Get, Relay("api/v1/definitions/integration/sample"), viewer)).Content.ReadAsStringAsync())!["name"]!);
    }

    [Fact]
    public async Task An_administrator_holds_the_operator_and_admin_roles_on_the_runner_and_is_named_there()
    {
        var run = await Send(HttpMethod.Post, Relay("api/v1/tasks/sample/dev/ok/run"), admin, "{}");
        Assert.Equal(HttpStatusCode.Accepted, run.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, Relay("api/v1/tasks/sample/dev/ok/pause"), admin)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, Relay("api/v1/tasks/sample/dev/ok/resume"), admin)).StatusCode);

        var activate = await Send(HttpMethod.Post, Relay("api/v1/definitions/integration/sample/activate"), admin, """{"channel":"dev","expected_version":1,"confirm_losses":true,"losses":["tally: seen"]}""");
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);
        Assert.Contains("tally: seen", (string)JsonNode.Parse(await activate.Content.ReadAsStringAsync())!["body"]!);
        foreach (var act in new[] { "switch", "rollback", "retire" })
            Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, Relay($"api/v1/definitions/integration/sample/{act}"), admin, """{"channel":"dev"}""")).StatusCode);

        Assert.Contains(reached, r => r.StartsWith("POST /api/v1/tasks/sample/dev/ok/run as ") && r.Contains("admin") && r.Contains("operator") && r.EndsWith("by Admin person"));
    }

    [Fact]
    public async Task A_ddl_run_is_started_by_the_console_with_its_signature_after_the_person_approved_the_statements()
    {
        const string statements = "CREATE TABLE t (id int);";
        var path = $"/api/runner-runs/{Id}/sample/dev/ddl";

        // nothing is signed until the person has approved the exact statements
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, path, admin, """{"approved":false,"statements":"CREATE TABLE t (id int);"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, path, admin, """{"approved":true}""")).StatusCode);
        Assert.DoesNotContain(reached, r => r.StartsWith("approval ", StringComparison.Ordinal));

        var run = await Send(HttpMethod.Post, path, admin, JsonSerializerBody(statements));
        Assert.Equal(HttpStatusCode.Accepted, run.StatusCode);
        var sent = Assert.Single(reached, r => r.StartsWith("approval ", StringComparison.Ordinal))["approval ".Length..];

        var parts = sent.Split('.');
        var identity = await app.Services.GetRequiredService<IConsoleKeys>().IdentityAsync();
        var claims = JsonNode.Parse(Convert.FromBase64String(parts[1].Replace('-', '+').Replace('_', '/') + new string('=', (4 - parts[1].Length % 4) % 4)))!;
        Assert.True(ConsoleSigningKey.Verify(identity.Key.PublicKey, Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), Convert.FromBase64String(parts[2].Replace('-', '+').Replace('_', '/') + new string('=', (4 - parts[2].Length % 4) % 4))));
        Assert.Equal("sample/dev/ddl", (string)claims["task"]!);
        Assert.Equal(DbDataKit.Runner.Api.ControlRunApprovals.StatementsDigest(statements), (string)claims["statements"]!);
        Assert.Equal(Id, (string)claims["aud"]!);

        // the browser's own relayed run carries no signature
        Assert.Equal(HttpStatusCode.Accepted, (await Send(HttpMethod.Post, Relay("api/v1/tasks/sample/dev/ddl/run"), admin, "{}")).StatusCode);
        Assert.Single(reached, r => r.StartsWith("approval ", StringComparison.Ordinal));

        // a viewer cannot have a run signed
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Post, path, viewer, JsonSerializerBody(statements))).StatusCode);
    }

    [Fact]
    public async Task An_operation_the_console_passes_to_a_runner_that_does_not_answer_is_a_502_and_recorded_as_failed()
    {
        const string statements = "CREATE TABLE t (id int);";
        var path = $"/api/runner-runs/{Id}/sample/dev/ddl";
        // the console lists the runner's operations while it answers, then the runner stops
        Assert.Equal(HttpStatusCode.Accepted, (await Send(HttpMethod.Post, path, admin, JsonSerializerBody(statements))).StatusCode);
        await runner.StopAsync();

        var refused = await Send(HttpMethod.Post, path, admin, JsonSerializerBody(statements));
        Assert.Equal(HttpStatusCode.BadGateway, refused.StatusCode);
        Assert.StartsWith("Runner did not answer.", (string)JsonNode.Parse(await refused.Content.ReadAsStringAsync())!["error"]!, StringComparison.Ordinal);
        var entries = app.Services.GetRequiredService<AuditLog>().Read(new AuditQuery(Verb: "task.run.on.runner", Limit: 10)).Select(e => e.Entry).ToList();
        Assert.Equal([AuditEvent.Failed, AuditEvent.Ok], entries.Select(e => e.Outcome));
        Assert.Equal("sample", entries[0].TargetId);
    }

    private static string JsonSerializerBody(string statements) => System.Text.Json.JsonSerializer.Serialize(new { approved = true, statements, inputs = new Dictionary<string, string> { ["plan"] = "p1" } });

    [Fact]
    public async Task A_viewer_reads_and_the_relays_refusal_of_an_act_names_the_role_it_needs()
    {
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, Relay("api/v1/status"), viewer)).StatusCode);
        foreach (var path in new[] { "api/v1/tasks/sample/dev/ok/run", "api/v1/tasks/sample/dev/ok/pause", "api/v1/tasks/sample/dev/ok/resume" })
        {
            var refused = await Send(HttpMethod.Post, Relay(path), viewer, "{}");
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("This needs the operator role on Runner, and you hold viewer there.", (string)JsonNode.Parse(await refused.Content.ReadAsStringAsync())!["error"]!);
        }

        var activate = await Send(HttpMethod.Post, Relay("api/v1/definitions/integration/sample/activate"), viewer, """{"channel":"dev"}""");
        Assert.Equal(HttpStatusCode.Forbidden, activate.StatusCode);
        Assert.Contains("admin role on Runner", await activate.Content.ReadAsStringAsync());
        Assert.DoesNotContain(reached, r => r.Contains("tasks") || r.Contains("activate"));   // the relay refused them: the runner was never asked
    }

    [Fact]
    public async Task What_the_runner_lets_the_console_grant_limits_an_administrator_there()
    {
        await runner.JoinAsync(app, ServerRole.Viewer, "Runner");
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Post, Relay("api/v1/tasks/sample/dev/ok/run"), admin, "{}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, Relay("api/v1/status"), admin)).StatusCode);
    }

    [Fact]
    public void The_allowlist_is_for_a_runner_alone_and_is_a_table_of_method_and_route()
    {
        Assert.True(ServerProducts.Relayable("dbdatabuild", "PUT", "api/v1/anything"));
        Assert.True(ServerProducts.Relayable(null, "DELETE", "api/anything"));
        Assert.True(ServerProducts.Relayable("dbdatakit-runner", "GET", "api/v1/runs"));
        Assert.True(ServerProducts.Relayable("dbdatakit-runner", "GET", "api/v1/connections"));   // plan 28c E23: the inventory is read, never written
        Assert.False(ServerProducts.Relayable("dbdatakit-runner", "DELETE", "api/v1/connections"));
        Assert.True(ServerProducts.Relayable("dbdatakit-runner", "POST", "api/v1/tasks/orders-sync/prod/extract/run"));
        Assert.False(ServerProducts.Relayable("dbdatakit-runner", "GET", "api/v1/tasks/orders-sync/prod/extract/run"));
        Assert.False(ServerProducts.Relayable("dbdatakit-runner", "POST", "api/v1/runs"));
        Assert.False(ServerProducts.Relayable("dbdatakit-runner", "GET", "api/v1/tasks/orders/prod/extract/decisions"));   // the runner schedules every task: no decisions of another scheduler to read
        Assert.False(ServerProducts.Relayable("dbdatakit-runner", "PUT", "api/v1/tasks/orders/prod/extract/owner"));
        Assert.False(ServerProducts.Relayable("dbdatakit-runner", "PUT", "api/v1/tasks/orders/prod/extract/schedule"));
        Assert.False(ServerProducts.Relayable("dbdatakit-runner", "PUT", "api/v1/artifacts/abc"));                           // a hash is 64 digits
        Assert.False(ServerProducts.Relayable("dbdatakit-runner", "GET", "api/v1/runs/../artifacts/x"));
        Assert.False(ServerProducts.Relayable("dbdatakit-runner", "HEAD", "api/v1/status"));                                   // HEAD is the one artifact route, not a pass for every read
        Assert.False(ServerProducts.Relayable("dbdatakit-runner", "PUT", "api/v1/settings/max_artifact_bytes"));
        // the call that sends a group's key is the console's own, for every product: the key never reaches a browser
        Assert.False(ServerProducts.Relayable("dbdatakit-gateway", "POST", "api/v1/group/key/send"));
        Assert.False(ServerProducts.Relayable("dbdatakit-runner", "POST", "api/v1/group/key/send"));
        Assert.True(ServerProducts.Relayable("dbdatakit-gateway", "GET", "api/v1/group/key"));
    }

    /// <summary>The table, as the owner decision of 2026-11-08 fixed it: the routes UE06 and the screens before it use, and what UE08, UE10 and UE11 add, with the runner's own role for each. A route added or a role changed fails here until this list says so.</summary>
    public static readonly (string Method, string Pattern, ServerRole Role, ServerRole Or)[] Expected =
    [
        ("GET", "api/v1/status", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/instances", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/connections", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/connection-copies", ServerRole.Viewer, ServerRole.None), ("PUT", "api/v1/connection-copies/{name}", ServerRole.Admin, ServerRole.None),
        ("GET", "api/v1/runs", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/runs/{id}", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/runs/{id}/logs", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/settings", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/lineage", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/tracking", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/quality", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/quality/history", ServerRole.Viewer, ServerRole.None),
        ("GET", "api/v1/state", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/state/maintenance", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/state/move", ServerRole.Viewer, ServerRole.None),
        ("GET", "api/v1/upgrade", ServerRole.Viewer, ServerRole.None),
        ("GET", "api/v1/certificate", ServerRole.Viewer, ServerRole.None),
        ("GET", "api/v1/links", ServerRole.Viewer, ServerRole.None),
        ("GET", "api/v1/failures/{name}", ServerRole.Admin, ServerRole.None),
        ("GET", "api/v1/secrets/overview", ServerRole.Admin, ServerRole.None),
        ("PUT", "api/v1/secrets/{secret}", ServerRole.Admin, ServerRole.None), ("GET", "api/v1/group/key", ServerRole.Viewer, ServerRole.None),
        ("GET", "api/v1/definitions", ServerRole.Viewer, ServerRole.None),
        ("GET", "api/v1/definitions/integration", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/definitions/integration/{name}", ServerRole.Viewer, ServerRole.None),
        ("GET", "api/v1/instances/{id}/labels", ServerRole.Viewer, ServerRole.None),
        ("GET", "api/v1/tasks/{name}/{name}/{name}/schedule", ServerRole.Viewer, ServerRole.None),
        ("HEAD", "api/v1/artifacts/{sha}", ServerRole.Viewer, ServerRole.Publisher),
        ("GET", "api/v1/artifacts/{sha}", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/definitions/integration/{name}/versions/{name}", ServerRole.Viewer, ServerRole.None),
        ("POST", "api/v1/definitions/integration/{name}/compatibility", ServerRole.Viewer, ServerRole.None),
        ("GET", "api/v1/trust/integration", ServerRole.Viewer, ServerRole.None),
        ("GET", "api/v1/definitions/agent", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/definitions/agent/{name}", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/definitions/agent/{name}/versions/{name}", ServerRole.Viewer, ServerRole.None),
        ("GET", "api/v1/definitions/skill", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/definitions/skill/{name}", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/definitions/skill/{name}/versions/{name}", ServerRole.Viewer, ServerRole.None),
        ("GET", "api/v1/agents/{name}/evaluations", ServerRole.Viewer, ServerRole.None), ("POST", "api/v1/agents/{name}/evaluate", ServerRole.Operator, ServerRole.None),
        ("GET", "api/v1/runs/{id}/units", ServerRole.Viewer, ServerRole.None), ("GET", "api/v1/runs/{id}/steps", ServerRole.Viewer, ServerRole.None),
        ("GET", "api/v1/runs/{id}/http-recordings", ServerRole.Viewer, ServerRole.None),
        ("GET", "api/v1/tasks/{name}/{name}/{name}/steps/{name}", ServerRole.Viewer, ServerRole.None),
        ("GET", "api/v1/tasks/{name}/{name}/{name}/in-doubt", ServerRole.Operator, ServerRole.None), ("GET", "api/v1/tasks/{name}/{name}/{name}/dead-letters", ServerRole.Operator, ServerRole.None),
        ("GET", "api/v1/tasks/{name}/{name}/{name}/checkpoints", ServerRole.Operator, ServerRole.None), ("GET", "api/v1/tasks/{name}/{name}/{name}/checkpoints/{name}/history", ServerRole.Operator, ServerRole.None),
        ("POST", "api/v1/tasks/{name}/{name}/{name}/run", ServerRole.Operator, ServerRole.None), ("GET", "api/v1/runs/{id}/answer", ServerRole.Operator, ServerRole.None), ("GET", "api/v1/runs/{id}/http-recordings/{name}", ServerRole.Operator, ServerRole.None), ("POST", "api/v1/quality/run", ServerRole.Operator, ServerRole.None), ("POST", "api/v1/tasks/{name}/{name}/{name}/pause", ServerRole.Operator, ServerRole.None),
        ("POST", "api/v1/tasks/{name}/{name}/{name}/resume", ServerRole.Operator, ServerRole.None),
        ("POST", "api/v1/tasks/{name}/{name}/{name}/steps/{name}/resolve", ServerRole.Operator, ServerRole.None), ("POST", "api/v1/tasks/{name}/{name}/{name}/dead-letters/{name}/replay", ServerRole.Operator, ServerRole.None),
        ("POST", "api/v1/tasks/{name}/{name}/{name}/dead-letters/{name}/discard", ServerRole.Operator, ServerRole.None), ("POST", "api/v1/tasks/{name}/{name}/{name}/checkpoints/{name}/rewind", ServerRole.Operator, ServerRole.None),
        ("POST", "api/v1/definitions/integration/{name}/activate", ServerRole.Admin, ServerRole.None), ("POST", "api/v1/definitions/integration/{name}/switch", ServerRole.Admin, ServerRole.None),
        ("POST", "api/v1/definitions/integration/{name}/rollback", ServerRole.Admin, ServerRole.None), ("POST", "api/v1/definitions/integration/{name}/retire", ServerRole.Admin, ServerRole.None),
        ("POST", "api/v1/definitions/agent/{name}/activate", ServerRole.Admin, ServerRole.None), ("POST", "api/v1/definitions/agent/{name}/switch", ServerRole.Admin, ServerRole.None),
        ("POST", "api/v1/definitions/agent/{name}/rollback", ServerRole.Admin, ServerRole.None), ("POST", "api/v1/definitions/agent/{name}/retire", ServerRole.Admin, ServerRole.None),
        ("POST", "api/v1/definitions/skill/{name}/activate", ServerRole.Admin, ServerRole.None), ("POST", "api/v1/definitions/skill/{name}/switch", ServerRole.Admin, ServerRole.None),
        ("POST", "api/v1/definitions/skill/{name}/rollback", ServerRole.Admin, ServerRole.None), ("POST", "api/v1/definitions/skill/{name}/retire", ServerRole.Admin, ServerRole.None),
        ("PUT", "api/v1/artifacts/{sha}", ServerRole.Admin, ServerRole.Publisher), ("PUT", "api/v1/definitions/integration/{name}", ServerRole.Admin, ServerRole.Publisher),
        ("PUT", "api/v1/bindings/{name}/integration/{name}", ServerRole.Admin, ServerRole.Publisher), ("DELETE", "api/v1/bindings/{name}/integration/{name}/{name}", ServerRole.Admin, ServerRole.Publisher),
        ("PUT", "api/v1/definitions/agent/{name}", ServerRole.Admin, ServerRole.Publisher), ("PUT", "api/v1/definitions/skill/{name}", ServerRole.Admin, ServerRole.Publisher),
        ("PUT", "api/v1/bindings/{name}/agent/{name}", ServerRole.Admin, ServerRole.Publisher), ("DELETE", "api/v1/bindings/{name}/agent/{name}/{name}", ServerRole.Admin, ServerRole.Publisher),
        ("PUT", "api/v1/bindings/{name}/skill/{name}", ServerRole.Admin, ServerRole.Publisher), ("DELETE", "api/v1/bindings/{name}/skill/{name}/{name}", ServerRole.Admin, ServerRole.Publisher),
        ("POST", "api/v1/bindings/{name}/integration/{name}/test", ServerRole.Admin, ServerRole.None), ("PUT", "api/v1/settings/require_signatures", ServerRole.Admin, ServerRole.None), ("PUT", "api/v1/settings/require_trial_run", ServerRole.Admin, ServerRole.None), ("PUT", "api/v1/settings/channels", ServerRole.Admin, ServerRole.None), ("PUT", "api/v1/settings/limits", ServerRole.Admin, ServerRole.None),
        ("GET", "api/v1/outbound", ServerRole.Viewer, ServerRole.None), ("POST", "api/v1/outbound/check", ServerRole.Admin, ServerRole.None), ("PUT", "api/v1/outbound", ServerRole.Admin, ServerRole.None),
        ("GET", "api/v1/kerberos/accounts", ServerRole.Admin, ServerRole.None), ("GET", "api/v1/kerberos/accounts/{name}", ServerRole.Admin, ServerRole.None), ("PUT", "api/v1/kerberos/accounts/{name}", ServerRole.Admin, ServerRole.None),
        ("DELETE", "api/v1/kerberos/accounts/{name}", ServerRole.Admin, ServerRole.None), ("POST", "api/v1/kerberos/accounts/{name}/check", ServerRole.Admin, ServerRole.None),
        ("PUT", "api/v1/run-without-sandbox", ServerRole.Admin, ServerRole.None),
        ("PUT", "api/v1/instances/{id}/labels", ServerRole.Admin, ServerRole.None), ("POST", "api/v1/tracking/divergences/{id}/resolve", ServerRole.Admin, ServerRole.None), ("POST", "api/v1/quality/release", ServerRole.Admin, ServerRole.None),
        ("POST", "api/v1/state/maintenance", ServerRole.Admin, ServerRole.None), ("POST", "api/v1/state/move", ServerRole.Admin, ServerRole.None), ("POST", "api/v1/upgrade", ServerRole.Admin, ServerRole.None),
    ];

    [Fact]
    public async Task A_registered_runners_slot_is_changed_through_the_relay_the_definition_goes_first_an_empty_channel_is_unbound_and_only_an_administrator_does_it()
    {
        // plan 27a IX23: the console hands a registered (not embedded) runner the definition with secret references, then binds, as the signed-in person
        Directory.CreateDirectory(Path.Combine(directory, "connections"));
        File.WriteAllText(Path.Combine(directory, "connections", "crm.yml"), "schema: connection/2\nname: crm\nkind: http\nendpoint: https://crm.example/api\nsign_in:\n  method: api_key\n  key_secret: 'env:DBDATAKIT_TEST_IX23_RELAYED'\n");
        var path = $"/api/bindings/runner/{Id}/orders/api";

        var refused = await Send(HttpMethod.Put, path, viewer, """{"channels":{"prod":"crm"}}""");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Empty(reached);

        var response = await Send(HttpMethod.Put, path, admin, """{"channels":{"prod":"crm","dev":""}}""");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var calls = reached.ToArray();
        int At(string prefix) => Array.FindIndex(calls, c => c.StartsWith(prefix, StringComparison.Ordinal));
        var (unbind, send, bind) = (At("DELETE /api/v1/bindings/dev/integration/orders/api as"), At("PUT /api/v1/connection-copies/crm as"), At("PUT /api/v1/bindings/prod/integration/orders as"));
        Assert.True(unbind >= 0 && send >= 0 && bind >= 0, string.Join('\n', calls));
        Assert.True(send < bind, "the definition goes before the bind");
        Assert.All(new[] { unbind, send, bind }, i => Assert.EndsWith("by Admin person", calls[i]));
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, $"/api/bindings/runner/{Id}/connections/crm/send", admin, "{}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Post, $"/api/bindings/runner/{Id}/connections/nothing/send", admin, "{}")).StatusCode);
    }

    [Fact]
    public void The_table_is_exactly_the_routes_of_the_owner_decision_with_the_runners_own_roles() =>
        Assert.Equal(Expected, ServerProducts.RunnerRoutes.Select(r => (r.Method, r.Pattern, r.Role, r.Or)).ToArray());

    [Fact]
    public void Every_route_of_the_table_matches_its_own_sample_and_no_other_row_with_the_same_method()
    {
        foreach (var route in ServerProducts.RunnerRoutes)
            Assert.Same(route, ServerProducts.RunnerRouteOf(route.Method, Sample(route)));
    }
}

/// <summary>
/// The relay's table, row by row, and the calls that are not rows: each test asks the one console and fake runner of the class
/// (<see cref="ConsoleRunnerRelay"/>), paired again with the ceiling it needs, and reads only what the runner recorded during the test.
/// </summary>
public sealed class ConsoleRunnerRouteTests : IClassFixture<ConsoleRunnerRelay>
{
    private readonly ConsoleRunnerRelay rig;

    public ConsoleRunnerRouteTests(ConsoleRunnerRelay rig)
    {
        this.rig = rig;
        rig.Reached.Clear();
    }

    private string directory => rig.Directory;
    private WebApplication app => rig.App;
    private HttpClient http => rig.Http;
    private PairableServer runner => rig.Runner;
    private string admin => rig.Admin;
    private string viewer => rig.Viewer;
    private ConcurrentQueue<string> reached => rig.Reached;
    private const string Id = ConsoleRunnerRelay.Id;

    private string Session(ConsoleRole role) => rig.Session(role);

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, string session, string? body = null) => rig.Send(method, path, session, body);

    private static string Relay(string path) => ConsoleRunnerRelay.Relay(path);

    private static string Sample(ServerProducts.RunnerRoute route) => ConsoleRunnerRelay.Sample(route);

    private static ServerProducts.RunnerRoute RouteOf(string row) => ConsoleRunnerRelay.RouteOf(row);

    private Task HoldOnly(ServerRole ceiling) => rig.HoldOnly(ceiling);

    [Theory]
    [InlineData("PUT", "api/v1/artifacts/0123456789abcdef")]            // a hash is 64 digits
    [InlineData("PUT", "api/v1/settings/max_artifact_bytes")]
    [InlineData("PUT", "api/v1/definitions/integration/sample/activate")]
    [InlineData("DELETE", "api/v1/bindings/dev/integration/sample")]
    [InlineData("PUT", "api/v1/tasks/sample/dev/ok/owner")]            // the runner schedules every task it serves
    [InlineData("POST", "api/v1/webhooks/sample/dev/shop")]
    [InlineData("POST", "api/v1/definitions/integration/sample/publish")]
    [InlineData("POST", "api/v1/tasks/sample/dev/ok/delete")]
    [InlineData("DELETE", "api/v1/tasks/sample/dev/ok/run")]
    [InlineData("GET", "api/v1/artifacts/0123456789abcdef")]
    [InlineData("GET", "hubs/echo")]
    public async Task Only_the_documented_management_calls_of_a_runner_are_relayed_even_for_an_administrator(string method, string path)
    {
        var response = await Send(new HttpMethod(method), Relay(path), admin, method is "PUT" or "POST" ? "{}" : null);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        if (method != "HEAD") Assert.Contains("relays only its management calls", await response.Content.ReadAsStringAsync());
        Assert.Empty(reached);   // the runner was never asked
    }

    [Theory]
    [MemberData(nameof(ConsoleRunnerRelay.Rows), MemberType = typeof(ConsoleRunnerRelay))]
    public async Task A_person_who_holds_the_role_of_a_route_passes_as_themselves(string row)
    {
        var route = RouteOf(row);
        await HoldOnly(route.Role);
        var response = await Send(new HttpMethod(route.Method), Relay(Sample(route)), admin, route.Method is "PUT" or "POST" ? "{}" : null);
        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
        // the runner was asked, and the token named the signed-in person with the roles they hold there (never the console)
        var call = reached.Last(r => r.StartsWith($"{route.Method} /{Sample(route)} as ", StringComparison.Ordinal));
        Assert.EndsWith("by Admin person", call);
        Assert.Contains(route.Role.ToString().ToLowerInvariant(), call);
    }

    [Theory]
    [MemberData(nameof(ConsoleRunnerRelay.Rows), MemberType = typeof(ConsoleRunnerRelay))]
    public async Task A_person_without_the_role_of_a_route_is_refused_at_the_relay_naming_the_role_and_the_runner_is_not_asked(string row)
    {
        var route = RouteOf(row);
        if (route.Role == ServerRole.Viewer) return;   // a person signed in to the console always reads (the ceiling of a server is at least viewer)
        var below = route.Role == ServerRole.Admin ? ServerRole.Operator : ServerRole.Viewer;
        await HoldOnly(below);
        var response = await Send(new HttpMethod(route.Method), Relay(Sample(route)), admin, route.Method is "PUT" or "POST" ? "{}" : null);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var error = (string)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["error"]!;
        Assert.Contains($"This needs the {route.Needs} role on Runner", error);
        Assert.Contains($"you hold {string.Join(" and ", ServerRoles.Names(ServerRoles.Close(below)))} there", error);
        Assert.Empty(reached);
    }

    [Theory]
    [MemberData(nameof(ConsoleRunnerRelay.Rows), MemberType = typeof(ConsoleRunnerRelay))]
    public async Task A_viewer_of_the_console_is_refused_by_the_relay_on_every_route_above_reading(string row)
    {
        var route = RouteOf(row);
        var response = await Send(new HttpMethod(route.Method), Relay(Sample(route)), viewer, route.Method is "PUT" or "POST" ? "{}" : null);
        if (route.Role == ServerRole.Viewer) { Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode); return; }
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains($"This needs the {route.Needs} role on Runner, and you hold viewer there.", await response.Content.ReadAsStringAsync());
        Assert.Empty(reached);
    }

    [Theory]
    [InlineData("PUT", "api/v1/artifacts/0123456789abcdef")]            // a hash is 64 digits
    [InlineData("PUT", "api/v1/settings/max_artifact_bytes")]
    [InlineData("PUT", "api/v1/definitions/integration/sample/activate")]
    [InlineData("PUT", "api/v1/tasks/sample/dev/ok/schedule")]
    [InlineData("PUT", "api/v1/runs")]
    [InlineData("PUT", "api/v1/status")]
    [InlineData("PUT", "api/v1/bindings/dev/integration/sample/extra")]
    [InlineData("DELETE", "api/v1/instances/6f1c0f1e-1111-4222-8333-444455556666/labels")]
    [InlineData("DELETE", "api/v1/bindings/dev/integration/sample")]
    [InlineData("POST", "api/v1/instances/6f1c0f1e-1111-4222-8333-444455556666/labels")]
    [InlineData("PATCH", "api/v1/bindings/dev/integration/sample")]
    [InlineData("HEAD", "api/v1/status")]                                 // HEAD is only the artifact route
    [InlineData("HEAD", "api/v1/artifacts/0123456789abcdef")]
    [InlineData("HEAD", "api/v1/definitions/integration/sample")]
    [InlineData("GET", "api/v1/artifacts/0123456789abcdef")]   // only a whole hash is a row (PB06: a promotion reads a file by its 64 digits)
    public async Task A_call_that_is_not_a_row_of_the_table_is_refused_for_an_administrator_as_a_console_is_not_their_client(string method, string path)
    {
        var response = await Send(new HttpMethod(method), Relay(path), admin, method is "PUT" or "POST" or "PATCH" ? "{}" : null);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        if (method != "HEAD") Assert.Contains("relays only its management calls", await response.Content.ReadAsStringAsync());
        Assert.Empty(reached);
    }
}

/// <summary>A console and a fake runner paired with it: the runner records each call it is asked, with the roles of the token and the person named.</summary>
public sealed class ConsoleRunnerRelay : IAsyncLifetime
{
    public const string Id = "runner-1";
    public string Directory { get; } = Path.Combine(Path.GetTempPath(), "ddk-console-" + Guid.NewGuid().ToString("N")[..8]);
    public ConcurrentQueue<string> Reached { get; } = new();
    public WebApplication App { get; private set; } = null!;
    public HttpClient Http { get; private set; } = null!;
    internal PairableServer Runner { get; private set; } = null!;
    public string Admin { get; private set; } = null!;
    public string Viewer { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        Runner = await PairableServer.StartAsync(product: ServerProducts.Runner, instanceId: Id, map: Map);
        App = TestConsole.Build(new ConsoleSettings(Directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(Directory), _ => { }, webRoot: Path.Combine(Directory, "none"));
        await App.StartAsync();
        Http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(App.Urls.First()) };
        Admin = Session(ConsoleRole.Admin);
        // the runner lets this console grant what its administrators hold (what `server pair --max-role viewer,operator,admin` makes)
        await Runner.JoinAsync(App, ServerRole.Admin | ServerRole.Operator, "Runner");
        Viewer = Session(ConsoleRole.Viewer);
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await App.StopAsync();
        await App.DisposeAsync();
        await Runner.DisposeAsync();
        TestFolders.Delete(Directory);
    }

    /// <summary>The management calls of a runner as the screens use them, with its role rules, and the calls a console must never reach (they record that they were reached).</summary>
    private void Map(WebApplication server)
    {
        string[] kinds = ["integration", "agent", "skill"];   // the kinds a runner publishes, each under its own routes
        IResult Needs(HttpContext context, ServerRole role, Func<IResult> then)
        {
            Reached.Enqueue($"{context.Request.Method} {context.Request.Path} as {string.Join('+', ServerRoles.Names(context.ManagementToken().Roles))} by {context.ManagementToken().SubjectName}");
            return ManagementAuthorization.Authorize(context.ManagementToken(), role).Allowed ? then() : Results.Json(new { error = $"This needs the {role.ToString().ToLowerInvariant()} role." }, statusCode: 403);
        }

        server.MapGet("/api/v1/links", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { links = Array.Empty<object>() })));
        server.MapGet("/api/v1/status", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { product = "dbdatakit-runner", group = "main", tasks = new[] { new { package = "sample", channel = "dev", task = "ok", paused = false } } })));
        server.MapGet("/api/v1/instances", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { all = c.Request.Query["all"].ToString(), instances = Array.Empty<object>() })));
        server.MapGet("/api/v1/runs", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { query = c.Request.QueryString.Value, runs = Array.Empty<object>() })));
        server.MapGet("/api/v1/runs/{id}", (HttpContext c, string id) => Needs(c, ServerRole.Viewer, () => Results.Json(new { id })));
        server.MapPut("/api/v1/run-without-sandbox", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Ok()));
        server.MapGet("/api/v1/runs/{id}/units", (HttpContext c, string id) => Needs(c, ServerRole.Viewer, () => Results.Json(new { run_id = id, units = Array.Empty<object>() })));
        server.MapGet("/api/v1/runs/{id}/steps", (HttpContext c, string id) => Needs(c, ServerRole.Viewer, () => Results.Json(new { run_id = id, steps = Array.Empty<object>() })));
        server.MapGet("/api/v1/runs/{id}/http-recordings", (HttpContext c, string id) => Needs(c, ServerRole.Viewer, () => Results.Json(new { run = id, recordings = Array.Empty<object>() })));
        server.MapGet("/api/v1/runs/{id}/http-recordings/{slot}", (HttpContext c, string slot) => Needs(c, ServerRole.Operator, () => Results.Json(new { schema = "http-recording/1", entries = Array.Empty<object>() })));
        server.MapGet("/api/v1/runs/{id}/answer", (HttpContext c, string id) => Needs(c, ServerRole.Operator, () => Results.Json(new { state = "gone", run = new { id } }, statusCode: 410)));
        server.MapGet("/api/v1/tasks/{package}/{channel}/{task}/steps/{name}", (HttpContext c, string name) => Needs(c, ServerRole.Viewer, () => Results.Json(new { step = name, steps = Array.Empty<object>() })));
        server.MapGet("/api/v1/tasks/{package}/{channel}/{task}/in-doubt", (HttpContext c) => Needs(c, ServerRole.Operator, () => Results.Json(new { steps = Array.Empty<object>() })));
        server.MapGet("/api/v1/tasks/{package}/{channel}/{task}/dead-letters", (HttpContext c) => Needs(c, ServerRole.Operator, () => Results.Json(new { dead_letters = Array.Empty<object>() })));
        server.MapGet("/api/v1/tasks/{package}/{channel}/{task}/checkpoints", (HttpContext c) => Needs(c, ServerRole.Operator, () => Results.Json(new { checkpoints = Array.Empty<object>() })));
        server.MapGet("/api/v1/tasks/{package}/{channel}/{task}/checkpoints/{name}/history", (HttpContext c) => Needs(c, ServerRole.Operator, () => Results.Json(new { changes = Array.Empty<object>() })));
        server.MapPost("/api/v1/tasks/{package}/{channel}/{task}/steps/{name}/resolve", (HttpContext c) => Needs(c, ServerRole.Operator, () => Results.Json(new { resolved = true })));
        server.MapPost("/api/v1/tasks/{package}/{channel}/{task}/dead-letters/{id}/{act}", (HttpContext c) => Needs(c, ServerRole.Operator, () => Results.Json(new { done = true })));
        server.MapPost("/api/v1/tasks/{package}/{channel}/{task}/checkpoints/{name}/rewind", (HttpContext c) => Needs(c, ServerRole.Operator, () => Results.Json(new { version = 1 })));
        server.MapGet("/api/v1/runs/{id}/logs", (HttpContext c, string id) => Needs(c, ServerRole.Viewer, () => Results.Json(new { run = id, lines = Array.Empty<object>() })));
        server.MapGet("/api/v1/definitions", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { channels = Array.Empty<object>() })));
        foreach (var kind in kinds) server.MapGet($"/api/v1/definitions/{kind}", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { kind, definitions = Array.Empty<object>() })));
        server.MapGet("/api/v1/agents/{name}/evaluations", (HttpContext c, string name) => Needs(c, ServerRole.Viewer, () => Results.Json(new { agent = name, runs = Array.Empty<object>() })));
        server.MapPost("/api/v1/agents/{name}/evaluate", (HttpContext c, string name) => Needs(c, ServerRole.Operator, () => Results.Json(new { agent = name, run_id = Guid.NewGuid().ToString() }, statusCode: 202)));
        foreach (var kind in kinds) server.MapGet($"/api/v1/definitions/{kind}/{{name}}", (HttpContext c, string name) => Needs(c, ServerRole.Viewer, () => Results.Json(new { name })));
        // the Runner's operation task run, the one way a DDL task starts: the console lists it, and its call carries the console's signature of the statements a person approved
        // the listing is the console's own upkeep, asked whenever the console starts or wants it, so it is not one of the calls a test counts
        server.MapGet(ServerOperations.Route, () => Results.Json(DbDataKit.Operations.OperationDescriptions.Listing(
            [new DbDataKit.Runner.Api.RunnerOperations(null!, null!, null!, DbDataKit.Runner.Api.RunnerOperationCallers.FromToken(() => null)).TaskRun])));
        server.MapPost(ServerOperations.RouteOf("task", "run"), (HttpContext c) =>
        {
            if (c.Request.Headers.TryGetValue(DbDataKit.Runner.Api.ControlRunApprovals.Header, out var approval)) Reached.Enqueue("approval " + approval);
            return Needs(c, ServerRole.Operator, () => Results.Json(new { task = "sample/dev/ddl", run = Guid.NewGuid().ToString() }));
        });
        server.MapPost("/api/v1/tasks/{package}/{channel}/{task}/{act}", (HttpContext c, string act) =>
        {
            if (c.Request.Headers.TryGetValue(DbDataKit.Runner.Api.ControlRunApprovals.Header, out var approval)) Reached.Enqueue("approval " + approval);
            return Needs(c, ServerRole.Operator, () => Results.Json(new { act }, statusCode: act == "run" ? 202 : 200));
        });
        foreach (var kind in kinds) server.MapPost($"/api/v1/definitions/{kind}/{{name}}/{{act}}", async (HttpContext c, string act) =>
        {
            var body = await new StreamReader(c.Request.Body).ReadToEndAsync();
            return Needs(c, ServerRole.Admin, () => Results.Json(new { act, body }));
        });
        // the rest of the table (RunnerRoutes), each with the role the real runner asks for (RunnerRoleTests pins them to the real runner)
        server.MapGet("/api/v1/connections", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { connections = Array.Empty<object>() })));
        foreach (var kind in kinds) server.MapDelete($"/api/v1/bindings/{{channel}}/{kind}/{{name}}/{{slot}}", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { unbound = true })));
        server.MapGet("/api/v1/connection-copies", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { copies = Array.Empty<object>() })));
        server.MapPut("/api/v1/connection-copies/{name}", (HttpContext c, string name) => Needs(c, ServerRole.Admin, () => Results.Json(new { name })));
        server.MapGet("/api/v1/settings", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { require_signatures = false })));
        server.MapGet("/api/v1/lineage", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { edges = Array.Empty<object>() })));
        server.MapGet("/api/v1/tracking", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { holder = "runner", copies = Array.Empty<object>(), divergences = Array.Empty<object>() })));
        // the state endpoints every server has (plan 29b C05, C06)
        server.MapGet("/api/v1/state", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { product = "dbdatakit-runner" })));
        server.MapGet("/api/v1/state/maintenance", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { enabled = false })));
        server.MapGet("/api/v1/state/move", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { state = "none" })));
        server.MapPost("/api/v1/state/maintenance", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { enabled = true })));
        server.MapPost("/api/v1/state/move", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { state = "running" })));
        server.MapPost("/api/v1/tracking/divergences/{id}/resolve", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { resolved = true })));
        server.MapGet("/api/v1/quality", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { datasets = Array.Empty<object>(), can_run = false, can_release = true })));
        server.MapGet("/api/v1/quality/history", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { results = Array.Empty<object>() })));
        server.MapPost("/api/v1/quality/release", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { released = true })));
        server.MapPost("/api/v1/quality/run", (HttpContext c) => Needs(c, ServerRole.Operator, () => Results.Json(new { queued = true })));
        server.MapGet("/api/v1/secrets/overview", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { secrets = Array.Empty<object>() })));
        server.MapGet("/api/v1/failures/{id}", (HttpContext c, string id) => Needs(c, ServerRole.Admin, () => Results.Json(new { id, where = "the run of sample/dev/ok" })));
        server.MapGet("/api/v1/certificate", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { present = true })));
        server.MapPut("/api/v1/secrets/{name}", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { name = "set" })));
        server.MapGet("/api/v1/group/key", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { held = true })));
        // a server upgrades itself when the console says so (plan 24a UC09): the status is a viewer's, prepare and apply an administrator's
        server.MapGet("/api/v1/upgrade", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { state = "none" })));
        server.MapPost("/api/v1/upgrade", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { state = "prepared" })));
        server.MapGet("/api/v1/instances/{id}/labels", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { labels = Array.Empty<object>() })));
        server.MapGet("/api/v1/tasks/{package}/{channel}/{task}/schedule", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { paused = false })));
        server.MapMethods("/api/v1/artifacts/{sha}", ["HEAD"], (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.NotFound()));
        server.MapGet("/api/v1/artifacts/{sha}", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Bytes([1, 2, 3], "application/octet-stream")));
        server.MapGet("/api/v1/trust/integration", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { kind = "integration", required = false, keys = Array.Empty<object>() })));
        // the outbound list of the runner's group (the Outbound list card of the Packages page)
        server.MapGet("/api/v1/outbound", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { restricted = false, entries = (string[]?)null })));
        server.MapPost("/api/v1/outbound/check", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { cut_off = Array.Empty<object>() })));
        server.MapPut("/api/v1/outbound", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { restricted = false, entries = (string[]?)null })));
        // the Kerberos accounts card of the Packages page
        server.MapGet("/api/v1/kerberos/accounts", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { accounts = Array.Empty<object>() })));
        server.MapGet("/api/v1/kerberos/accounts/{name}", (HttpContext c, string name) => Needs(c, ServerRole.Admin, () => Results.Json(new { name })));
        server.MapPut("/api/v1/kerberos/accounts/{name}", (HttpContext c, string name) => Needs(c, ServerRole.Admin, () => Results.Json(new { name })));
        server.MapDelete("/api/v1/kerberos/accounts/{name}", (HttpContext c, string name) => Needs(c, ServerRole.Admin, () => Results.Json(new { name, removed = true })));
        server.MapPost("/api/v1/kerberos/accounts/{name}/check", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { ok = true })));
        foreach (var kind in kinds) server.MapGet($"/api/v1/definitions/{kind}/{{name}}/versions/{{n}}", (HttpContext c, string name, string n) => Needs(c, ServerRole.Viewer, () => Results.Json(new { name, version = n })));
        // the compatibility check of a move, asked by the console before it relays a move to a Runner linked with Gateway groups
        server.MapPost("/api/v1/definitions/integration/{name}/compatibility", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { described = false, findings = Array.Empty<object>() })));
        server.MapPut("/api/v1/instances/{id}/labels", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { added = Array.Empty<string>() })));
        server.MapPut("/api/v1/artifacts/{sha}", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Ok()));
        foreach (var kind in kinds) server.MapPut($"/api/v1/definitions/{kind}/{{name}}", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Ok()));
        server.MapPost("/api/v1/bindings/{channel}/integration/{name}/test", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { ok = true })));
        foreach (var kind in kinds) server.MapPut($"/api/v1/bindings/{{channel}}/{kind}/{{name}}", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Ok()));
        server.MapPut("/api/v1/settings/require_signatures", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Ok()));
        server.MapPut("/api/v1/settings/require_trial_run", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Ok()));
        server.MapPut("/api/v1/settings/channels", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Ok()));
        server.MapPut("/api/v1/settings/limits", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Ok()));
        // what a product reports and the serving layer calls: a console never reaches these, whoever is signed in
        server.MapPut("/api/v1/settings/max_artifact_bytes", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Ok()));
        server.MapPost("/api/v1/webhooks/{package}/{channel}/{source}", (HttpContext c) => Needs(c, ServerRole.Operator, () => Results.Ok()));
    }

    public string Session(ConsoleRole role) =>
        TestPeople.Session(App.Services, role + " person", role);

    public Task<HttpResponseMessage> Send(HttpMethod method, string path, string session, string? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return Http.SendAsync(request);
    }

    public static string Relay(string path) => $"/relay/{Id}/{path}";

    public static TheoryData<string> Rows => [.. ServerProducts.RunnerRoutes.Select(r => $"{r.Method} {r.Pattern}")];

    /// <summary>A path the route's pattern matches (the fake runner answers any name).</summary>
    public static string Sample(ServerProducts.RunnerRoute route) =>
        route.Pattern.Replace("{name}", "sample").Replace("{secret}", "dbdatakit:sync:connection:sample:run").Replace("{sha}", new string('a', 64)).Replace("{id}", "6f1c0f1e-1111-4222-8333-444455556666");

    public static ServerProducts.RunnerRoute RouteOf(string row) => ServerProducts.RunnerRoutes.Single(r => $"{r.Method} {r.Pattern}" == row);

    /// <summary>Pairs the runner again so that this console may grant at most <paramref name="ceiling"/>; the administrator then holds what both allow, so it stands for a person with exactly that role.</summary>
    public Task HoldOnly(ServerRole ceiling) =>
        Runner.JoinAsync(App, ceiling, "Runner");
}
