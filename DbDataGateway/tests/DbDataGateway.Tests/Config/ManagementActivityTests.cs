using DbDataGateway.Tests.Support;
using System.Net;
using System.Text.Json.Nodes;
using Apache.Arrow;
using DbDataKit.Web.Trust;
using DbDataGateway.Data;
using DbDataGateway.Server.Auth;
using DbDataGateway.Server.Data;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Tests.Config;

/// <summary>What the gateway is doing now (plan 13, P06): the sessions, the running queries and their cancellation, the limits with the slots in use, and the login throttle.</summary>
public sealed partial class ManagementTests
{
    private async Task<JsonNode> GetJson(AdmittedGateway server, string path) =>
        JsonNode.Parse(await (await CallAsync(server, HttpMethod.Get, path, ServerRole.Admin)).Content.ReadAsStringAsync())!;

    [Fact]
    public async Task A_running_query_is_listed_with_its_user_source_and_statement_and_cancelling_it_cancels_the_token_it_runs_under()
    {
        await StartAsync();
        var server = await PairAsync();
        var queries = app.Services.GetRequiredService<ActiveQueries>();
        using var running = queries.Begin("alice", "erp", "query", "SELECT * FROM big_table", CancellationToken.None);

        var listed = (await GetJson(server, "/api/v1/queries"))["queries"]!.AsArray();
        var query = Assert.Single(listed)!;
        Assert.Equal("alice", (string)query["user"]!);
        Assert.Equal("erp", (string)query["data_source"]!);
        Assert.Equal("SELECT * FROM big_table", (string)query["sql"]!);
        var id = (string)query["id"]!;

        Assert.False(running.Token.IsCancellationRequested);
        var cancelled = await CallAsync(server, HttpMethod.Post, $"/api/v1/queries/{id}/cancel", ServerRole.Admin);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.True(running.Token.IsCancellationRequested);
        Assert.Equal(HttpStatusCode.NotFound, (await CallAsync(server, HttpMethod.Post, "/api/v1/queries/nothing/cancel", ServerRole.Admin)).StatusCode);

        running.Dispose();
        Assert.Empty((await GetJson(server, "/api/v1/queries"))["queries"]!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, (await CallAsync(server, HttpMethod.Post, $"/api/v1/queries/{id}/cancel", ServerRole.Admin)).StatusCode);   // it has ended
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(server, HttpMethod.Get, "/api/v1/queries", ServerRole.Viewer)).StatusCode);
    }

    /// <summary>A query that does not end until it is told to, and says when it has started.</summary>
    private sealed class BlockedExecutor : IQueryExecutor
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IQueryResult> ExecuteQueryAsync(QueryRequest request, CancellationToken cancellationToken)
        {
            Started.SetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }

        public Task<long> ExecuteNonQueryAsync(QueryRequest request, CancellationToken cancellationToken) => Task.FromResult(0L);
    }

    [Fact]
    public async Task A_query_that_is_cancelled_by_an_administrator_ends_as_cancelled_and_leaves_the_list_and_one_that_the_caller_abandons_is_not_reported_as_cancelled_by_an_administrator()
    {
        var queries = new ActiveQueries();
        var inner = new BlockedExecutor();
        var executor = new TrackedExecutor(inner, queries, "alice", "erp", includeSql: true);

        var call = executor.ExecuteQueryAsync(new QueryRequest("SELECT slow"), CancellationToken.None);
        await inner.Started.Task;                                   // it is running: no waiting, no timing
        var running = Assert.Single(queries.List());
        Assert.Equal("SELECT slow", running.Sql);

        Assert.True(queries.Cancel(running.Id));
        var ex = await Assert.ThrowsAsync<RpcException>(() => call);
        Assert.Equal(StatusCode.Cancelled, ex.StatusCode);
        Assert.Empty(queries.List());

        // the caller going away is the caller's cancellation, not an administrator's
        var abandoned = new CancellationTokenSource();
        var inner2 = new BlockedExecutor();
        var call2 = new TrackedExecutor(inner2, queries, "alice", "erp", includeSql: true).ExecuteQueryAsync(new QueryRequest("SELECT slow"), abandoned.Token);
        await inner2.Started.Task;
        abandoned.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call2);
        Assert.Empty(queries.List());
    }

    [Fact]
    public async Task The_statement_is_shown_only_when_the_gateway_logs_sql_and_is_cut_to_a_length()
    {
        var queries = new ActiveQueries();
        var quiet = new TrackedExecutor(new BlockedExecutor(), queries, "alice", "erp", includeSql: false);
        var inner = new BlockedExecutor();
        var loud = new TrackedExecutor(inner, queries, "bob", "erp", includeSql: true);
        using var stop = new CancellationTokenSource();
        var a = quiet.ExecuteQueryAsync(new QueryRequest("SELECT secret_literal"), stop.Token);
        var b = loud.ExecuteQueryAsync(new QueryRequest("SELECT '" + new string('x', 2000) + "'"), stop.Token);
        await inner.Started.Task;
        await Task.Yield();
        var list = queries.List();
        Assert.Null(list.Single(q => q.User == "alice").Sql);
        var shown = list.Single(q => q.User == "bob").Sql!;
        Assert.Equal(ActiveQueries.MaxSqlChars + 1, shown.Length);
        Assert.EndsWith("…", shown);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => b);
    }

    [Fact]
    public async Task Sessions_are_listed_by_an_id_that_is_not_a_token_and_a_session_can_be_ended()
    {
        await StartAsync();
        var server = await PairAsync();
        var store = app.Services.GetRequiredService<SessionStore>();
        var token = store.Issue(new GatewayPrincipal("alice", "password", ["erp"]));

        var sessions = (await GetJson(server, "/api/v1/sessions"))["sessions"]!.AsArray();
        var session = Assert.Single(sessions)!;
        Assert.Equal("alice", (string)session["user"]!);
        Assert.Equal("password", (string)session["method"]!);
        Assert.DoesNotContain(token, session.ToJsonString());
        var id = (string)session["id"]!;
        Assert.Equal(16, id.Length);

        Assert.NotNull(store.TryGet(token));
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(server, HttpMethod.Delete, $"/api/v1/sessions/{id}", ServerRole.Admin)).StatusCode);
        Assert.Null(store.TryGet(token));
        Assert.Equal(HttpStatusCode.NotFound, (await CallAsync(server, HttpMethod.Delete, $"/api/v1/sessions/{id}", ServerRole.Admin)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CallAsync(server, HttpMethod.Delete, "/api/v1/sessions/ab", ServerRole.Admin)).StatusCode);   // a short prefix names nothing
    }

    [Fact]
    public async Task The_limits_of_each_data_source_are_reported_with_the_slots_in_use_and_the_throttle_with_who_it_holds_and_a_lockout_can_be_lifted()
    {
        await StartAsync();
        var server = await PairAsync();
        Write("connections/capped.yaml", Conn.Yaml("capped", EngineNames.DuckDb, "Data Source=:memory:", gateway: ["max_concurrent_queries: 2", "max_concurrent_queries_per_user: 1", "acquire_timeout_seconds: 5"]));
        Write("connections/open.yaml", Conn.Yaml("open", EngineNames.DuckDb, "Data Source=:memory:"));
        ((Microsoft.Extensions.Configuration.IConfigurationRoot)app.Configuration).Providers.OfType<DbDataGateway.Server.Configuration.GatewayConfigDirectoryProvider>().Single().ReloadNow();   // read now: the files were written by the test, not by an API call

        var gate = app.Services.GetRequiredService<QueryLimits>().For("capped", Options.CurrentValue.DataSources["capped"])!;
        using var slot = await gate.EnterAsync("alice");

        var limits = await GetJson(server, "/api/v1/limits");
        var capped = limits["data_sources"]!.AsArray().Single(d => (string)d!["data_source"]! == "capped")!;
        Assert.True((bool)capped["limited"]!);
        Assert.Equal(2, (int)capped["max_concurrent_queries"]!);
        Assert.Equal(1, (int)capped["max_concurrent_queries_per_user"]!);
        Assert.Equal(1, (int)capped["active"]!);
        Assert.False((bool)limits["data_sources"]!.AsArray().Single(d => (string)d!["data_source"]! == "open")!["limited"]!);

        var throttle = app.Services.GetRequiredService<LoginThrottle>();
        for (var i = 0; i < Options.CurrentValue.Auth.MaxFailedLogins; i++) throttle.RecordFailure("10.0.0.7", "mallory");
        Assert.True(throttle.IsLockedOut("10.0.0.7", "mallory"));
        var held = (await GetJson(server, "/api/v1/limits"))["login_throttle"]!["held"]!.AsArray();
        var entry = Assert.Single(held)!;
        Assert.Equal("mallory", (string)entry["user"]!);
        Assert.NotNull(entry["locked_until"]);

        Assert.Equal(HttpStatusCode.BadRequest, (await CallAsync(server, HttpMethod.Delete, "/api/v1/throttle", ServerRole.Admin)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(server, HttpMethod.Delete, "/api/v1/throttle?client=10.0.0.7&user=mallory", ServerRole.Admin)).StatusCode);
        Assert.False(throttle.IsLockedOut("10.0.0.7", "mallory"));
        Assert.Equal(HttpStatusCode.NotFound, (await CallAsync(server, HttpMethod.Delete, "/api/v1/throttle?client=10.0.0.7&user=mallory", ServerRole.Admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(server, HttpMethod.Get, "/api/v1/limits", ServerRole.Viewer)).StatusCode);

        // the audit says what was done, to what, and by whom
        var audit = ConfigTestSupport.AuditEntries(dataDirectory);
        Assert.Contains(audit, a => (string)a["command"]! == "throttle clear" && (string)a["outcome"]! == "cleared" && (string)a["userId"]! == "ada");
    }
}

/// <summary>The server certificate and the recent failures (plan 13, P07).</summary>
public sealed partial class ManagementTests
{
    [Fact]
    public async Task The_certificate_is_described_without_its_key_and_the_recent_failures_are_the_words_a_client_was_told_with_the_detail_by_id_for_an_administrator()
    {
        await StartAsync();
        var server = await PairAsync();

        // the management listener presents the Gateway's suite certificate, which names its group and instance
        var certificate = await GetJson(server, "/api/v1/certificate");
        Assert.Equal("suite", (string)certificate["mode"]!);
        Assert.True((bool)certificate["present"]!);
        Assert.False((bool)certificate["self_signed"]!);
        Assert.Equal($"spiffe://{DbDataKit.Trust.LocalSuiteIssuer.TestDomain}/gateway/{server.Group}/{server.InstanceId}", (string)certificate["peer"]!);
        Assert.False((bool)certificate["needs_renewal"]!);
        Assert.DoesNotContain("PRIVATE", certificate.ToJsonString());

        // a driver's failure on a data source, as the data layer meets it: the client is told the words and the id, and the detail is kept
        var details = app.Services.GetRequiredService<DbDataKit.Failures.IFailureDetails>();
        var translator = new FailureTranslator(null, new DbDataKit.Dialect.EngineId(EngineNames.Postgres), "erp", details: details);
        var told = (DbDataKit.Connections.ConnectionFailureException)translator.Translate(new FakeDbException($"column \"regoin\" does not exist {Sentinel}", "42703"));
        var id = told.Failure.FailureId!;
        Assert.Equal($"The statement was not accepted by the server. [postgres 42703] (failure {id})", told.Message);

        var failures = (await GetJson(server, "/api/v1/failures"))["failures"]!.AsArray();
        var listed = Assert.Single(failures, f => (string)f!["id"]! == id)!;
        Assert.Equal("the data source 'erp'", (string)listed["where"]!);
        Assert.Equal("Syntax", (string)listed["kind"]!);
        Assert.Equal("The statement was not accepted by the server. [postgres 42703]", (string)listed["message"]!);
        Assert.DoesNotContain("regoin", failures.ToJsonString());                                      // the list holds what the client was told

        // an administrator reads the engine's message under the id, by the operation and by the screens' route; a viewer is refused
        var shown = await CallAsync(server, HttpMethod.Post, "/api/v1/operations/failure/show", ServerRole.Admin, JsonSerializer(new { failure = id }));
        Assert.Equal(HttpStatusCode.OK, shown.StatusCode);
        var detail = JsonNode.Parse(await shown.Content.ReadAsStringAsync())!;
        Assert.Contains("regoin", (string)detail["engine_message"]!, StringComparison.Ordinal);
        Assert.Equal("42703", (string)detail["engine_code"]!);
        Assert.Contains("regoin", (string)(await GetJson(server, $"/api/v1/failures/{id}"))["engine_message"]!, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(server, HttpMethod.Get, $"/api/v1/failures/{id}", ServerRole.Viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(server, HttpMethod.Post, "/api/v1/operations/failure/show", ServerRole.Viewer, JsonSerializer(new { failure = id }))).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(server, HttpMethod.Get, "/api/v1/failures", ServerRole.Viewer)).StatusCode);
    }

    /// <summary>A driver's exception with a SQLSTATE, as Npgsql's carries one.</summary>
    private sealed class FakeDbException(string message, string state) : System.Data.Common.DbException(message)
    {
        public override string? SqlState => state;
    }

    [Fact]
    public async Task The_recovery_report_names_the_gateway_s_certificate_keys_and_configuration_for_an_administrator()
    {
        await StartAsync();
        var server = await PairAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(server, HttpMethod.Get, "/api/v1/recovery", ServerRole.Viewer)).StatusCode);
        var report = await GetJson(server, "/api/v1/recovery");

        Assert.Equal("gateway", (string)report["service"]!);
        var keys = report["keys"]!.AsArray();
        Assert.Contains(keys, k => (string)k!["kind"]! == "service-certificate" && k["expires"] is not null);
        Assert.Contains(keys, k => (string)k!["kind"]! == "group-key");
        Assert.Contains(report["configuration"]!.AsArray(), c => (string)c!["kind"]! == "config-copy");
    }
}

/// <summary>The gateway tells the notification feed what a monitoring view should show (plan 13, P10).</summary>
public sealed partial class ManagementTests
{
    private async Task<IReadOnlyList<JsonNode>> NotificationsAsync(AdmittedGateway server, ServerRole role = ServerRole.Viewer, long? since = null) =>
        JsonNode.Parse(await (await CallAsync(server, HttpMethod.Get, "/api/v1/notifications" + (since is null ? "" : $"?since_id={since}"), role)).Content.ReadAsStringAsync())!["notifications"]!.AsArray().Select(n => n!).ToList();

    [Fact]
    public async Task A_lockout_after_failed_logins_is_one_notification_naming_the_user_and_the_client_and_a_retry_does_not_repeat_it()
    {
        await StartAsync();
        var server = await PairAsync();
        var throttle = app.Services.GetRequiredService<LoginThrottle>();
        Assert.Empty(await NotificationsAsync(server));

        var max = Options.CurrentValue.Auth.MaxFailedLogins;
        for (var i = 0; i < max + 3; i++) throttle.RecordFailure("10.0.0.7", "mallory");   // past the limit: still one lockout
        var feed = await NotificationsAsync(server);
        var lockout = Assert.Single(feed);
        Assert.Equal("LoginLockedOut", (string)lockout["kind"]!);
        Assert.Contains("'mallory'", (string)lockout["message"]!);
        Assert.Contains("10.0.0.7", (string)lockout["message"]!);

        // lifted and locked again within the quiet period: the same event, not a second one
        throttle.Clear("10.0.0.7", "mallory");
        for (var i = 0; i < max; i++) throttle.RecordFailure("10.0.0.7", "mallory");
        Assert.Single(await NotificationsAsync(server));
        // another client is another subject
        for (var i = 0; i < max; i++) throttle.RecordFailure("10.0.0.8", "mallory");
        Assert.Equal(2, (await NotificationsAsync(server)).Count);

        // a console reads from where it left off
        var newest = (long)feed[0]["id"]!;
        Assert.Single(await NotificationsAsync(server, since: newest));
    }

    [Fact]
    public async Task A_data_source_that_turns_a_caller_away_and_a_statement_refused_on_a_read_only_source_are_notifications_without_the_statement()
    {
        await StartAsync();
        var server = await PairAsync();
        var events = app.Services.GetRequiredService<GatewayEvents>();

        // a gate with one slot, held; a second caller is refused at once (the wait is one millisecond)
        var gate = new DbDataKit.Connections.ConcurrencyGate(1, null, TimeSpan.FromMilliseconds(1));
        using var held = await gate.EnterAsync("alice");
        var executor = new LimitedExecutor(new BlockedExecutor(), gate, "bob", "erp",
            (source, user) => events.Raise(DbDataKit.Monitoring.NotificationKinds.LimitReached, source, $"Data source '{source}' turned a caller away ('{user}'): every slot is in use."));
        var ex = await Assert.ThrowsAsync<RpcException>(() => executor.ExecuteQueryAsync(new QueryRequest("SELECT 1"), CancellationToken.None));
        Assert.Equal(StatusCode.ResourceExhausted, ex.StatusCode);
        await Assert.ThrowsAsync<RpcException>(() => executor.ExecuteQueryAsync(new QueryRequest("SELECT 1"), CancellationToken.None));   // and again: one notification

        // a strict read-only source refuses a write
        Write("connections/ro.yaml", Conn.Yaml("ro", EngineNames.DuckDb, "Data Source=:memory:", gateway: ["classifier: strict"]));
        ((Microsoft.Extensions.Configuration.IConfigurationRoot)app.Configuration).Providers.OfType<DbDataGateway.Server.Configuration.GatewayConfigDirectoryProvider>().Single().ReloadNow();
        var principal = new GatewayPrincipal("carol", "password", ["*"]);
        var serving = app.Services.GetRequiredService<DbDataGateway.Server.Serving.GatewayServing>();
        await Assert.ThrowsAsync<DbDataKit.Serving.ServingDeniedException>(() => serving.Queries.PrepareAsync(
            new DbDataKit.Serving.ServingContext(new DbDataGateway.Server.Serving.GatewayCaller(principal)), new DbDataKit.Serving.ServingRequest.Sql("ro", "DROP TABLE secrets_table")));

        var feed = await NotificationsAsync(server);
        Assert.Equal(["LimitReached", "StatementRefused"], feed.Select(n => (string)n["kind"]!).Order(StringComparer.Ordinal).ToList());
        var limit = feed.Single(n => (string)n["kind"]! == "LimitReached");
        Assert.Contains("'bob'", (string)limit["message"]!);
        var refusal = feed.Single(n => (string)n["kind"]! == "StatementRefused");
        Assert.Contains("'carol'", (string)refusal["message"]!);
        Assert.Contains("'ro'", (string)refusal["message"]!);
        Assert.DoesNotContain("secrets_table", refusal.ToJsonString());      // the rule, never the statement
    }
}

/// <summary>The overview and the history of the configuration (plan 13, P08 and P09).</summary>
public sealed partial class ManagementTests
{
    [Fact]
    public async Task The_overview_says_what_this_is_and_how_busy_and_how_troubled_it_is_in_one_call_for_a_viewer()
    {
        await StartAsync();
        var server = await PairAsync();
        var overview = JsonNode.Parse(await (await CallAsync(server, HttpMethod.Get, "/api/v1/overview", ServerRole.Viewer)).Content.ReadAsStringAsync())!;
        Assert.Equal("dbdatakit-gateway", (string)overview["product"]!);
        Assert.Equal(server.InstanceId, (string)overview["instance_id"]!);
        Assert.Equal(1, (int)overview["data_sources"]!);
        Assert.Equal(0, (int)overview["users"]!);   // Gateway has no users of its own (P13); the field stays for a console of the release before
        Assert.True((bool)overview["jwt"]!);
        Assert.Equal(0, (int)overview["sessions"]!);
        Assert.Equal(0, (int)overview["running_queries"]!);
        Assert.True((long)overview["uptime_seconds"]! >= 0);
        Assert.NotEmpty(Options.CurrentValue.FlightSql.Listen);
        Assert.Equal(Options.CurrentValue.FlightSql.Listen, overview[EngineNames.FlightSql]!["listen"]!.AsArray().Select(a => (string)a!));   // Flight SQL's addresses, nested under its listener's name
        Assert.Null(overview["listen"]);
        Assert.DoesNotContain(Sentinel, overview.ToJsonString());

        app.Services.GetRequiredService<SessionStore>().Issue(new GatewayPrincipal("alice", "password", ["*"]));
        using var running = app.Services.GetRequiredService<ActiveQueries>().Begin("alice", "erp", "query", null, CancellationToken.None);
        var busy = JsonNode.Parse(await (await CallAsync(server, HttpMethod.Get, "/api/v1/overview", ServerRole.Viewer)).Content.ReadAsStringAsync())!;
        Assert.Equal(1, (int)busy["sessions"]!);
        Assert.Equal(1, (int)busy["running_queries"]!);
    }

    [Fact]
    public async Task A_change_made_on_the_Gateway_is_recorded_for_the_console_in_the_persons_name()
    {
        Write("connections/scratch.yaml", Scratch("scratch"));
        await StartAsync();
        var server = await PairAsync();
        var view = await IdentitiesAsync(server);
        await CallAsync(server, HttpMethod.Put, "/api/v1/auth", ServerRole.Admin, JsonSerializer(new { allow_pass_through = false, expected_version = (string)view["auth_version"]! }));

        // the change is recorded in the local copy, in the person's name, with the file's new text for the console to take
        var copy = JsonNode.Parse(await (await CallAsync(server, HttpMethod.Get, "/api/v1/config/copy", ServerRole.Admin)).Content.ReadAsStringAsync())!;
        Assert.Null(copy["held"]);
        var change = copy["changes"]!.AsArray().Single(c => (string)c!["message"]! == "Set pass-through off")!;
        Assert.Equal("Ada", (string)change["author"]!["name"]!);
        Assert.Equal(["gateway/auth.yaml"], change["paths"]!.AsArray().Select(p => (string)p!).ToList());
        Assert.Contains("allowPassThrough: false", (string)copy["files"]!["gateway/auth.yaml"]!);

        // the host-name list and the signature settings are files of the copy too, each change in the person's name
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(server, HttpMethod.Put, "/api/v1/host-names", ServerRole.Admin, JsonSerializer(new { names = new[] { new { name = "data.example.com" } }, signInHost = "data.example.com" }))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(server, HttpMethod.Put, "/api/v1/settings/signatures/data-source", ServerRole.Admin, "{\"required\":true}")).StatusCode);
        copy = JsonNode.Parse(await (await CallAsync(server, HttpMethod.Get, "/api/v1/config/copy", ServerRole.Admin)).Content.ReadAsStringAsync())!;
        foreach (var file in new[] { DbDataGateway.Server.Tls.HostNames.FileName, DbDataGateway.Server.Management.GatewaySignatures.FileName })
            Assert.Contains(copy["changes"]!.AsArray(), c => (string)c!["author"]!["name"]! == "Ada" && c["paths"]!.AsArray().Any(p => (string)p! == file));
        Assert.Contains("data.example.com", (string)copy["files"]![DbDataGateway.Server.Tls.HostNames.FileName]!);
        Assert.Contains("data-source", (string)copy["files"]![DbDataGateway.Server.Management.GatewaySignatures.FileName]!);

        // the Gateway keeps no history of its own: the console's repository has it
        Assert.Equal(HttpStatusCode.NotFound, (await CallAsync(server, HttpMethod.Get, "/api/v1/config/history", ServerRole.Admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(server, HttpMethod.Get, "/api/v1/config/copy", ServerRole.Viewer)).StatusCode);
    }

    [Fact]
    public async Task A_part_the_console_sends_is_put_in_place_and_reloaded_and_one_the_Gateway_cannot_run_from_is_refused()
    {
        await StartAsync();
        var server = await PairAsync();
        var read = JsonNode.Parse(await (await CallAsync(server, HttpMethod.Get, "/api/v1/config/copy", ServerRole.Admin)).Content.ReadAsStringAsync())!;
        var files = read["files"]!.AsObject().Where(f => f.Value is not null).ToDictionary(f => f.Key, f => (string)f.Value!, StringComparer.Ordinal);
        files["connections/sent.yaml"] = Scratch("sent");
        files[DbDataGateway.Server.Tls.HostNames.FileName] = "schema: host-names/1\nnames:\n  - name: sent.example.com\nsignInHost: sent.example.com\npublicPort: 443\n";
        files[DbDataKit.Apps.HostBindings.FileName] = "schema: host-bindings/1\nbindings:\n  - name: sent.example.com\n    instance: acme\n";

        var sent = await CallAsync(server, HttpMethod.Put, "/api/v1/config/copy", ServerRole.Admin, JsonSerializer(new
        {
            commit = "abcdef1234567890abcdef1234567890abcdef12", digest = DbDataKit.Config.Git.LocalConfigCopy.Digest(files), basis = (string)read["local_digest"]!, from = "console-a", files,
        }));
        var answer = JsonNode.Parse(await sent.Content.ReadAsStringAsync())!;
        Assert.True(sent.StatusCode == HttpStatusCode.OK, answer.ToJsonString());
        Assert.Equal("abcdef1234567890abcdef1234567890abcdef12", (string)answer["held"]!["commit"]!);
        Assert.Empty(answer["unrecorded"]!.AsArray());
        var listed = JsonNode.Parse(await (await CallAsync(server, HttpMethod.Get, "/api/v1/data-sources", ServerRole.Admin)).Content.ReadAsStringAsync())!;
        Assert.Contains(listed["data_sources"]!.AsArray(), d => (string)d!["name"]! == "sent");
        Assert.Contains(ConfigTestSupport.AuditEntries(dataDirectory).Select(e => e.ToJsonString()), e => e.Contains("config.copy.apply", StringComparison.Ordinal) && e.Contains("abcdef12", StringComparison.Ordinal));
        var names = JsonNode.Parse(await (await CallAsync(server, HttpMethod.Get, "/api/v1/host-names", ServerRole.Admin)).Content.ReadAsStringAsync())!;
        Assert.Equal("sent.example.com", (string)names["signInHost"]!);
        Assert.Equal(443, (int)names["publicPort"]!);

        // the host bindings are a file of the folder too; a viewer reads them, only an administrator sets them, and a host-name list that would drop a bound name is refused naming the binding
        var bound = JsonNode.Parse(await (await CallAsync(server, HttpMethod.Get, "/api/v1/host-bindings", ServerRole.Viewer)).Content.ReadAsStringAsync())!;
        Assert.Equal("acme", (string?)bound["bindings"]![0]!["instance"]);
        Assert.False((bool)bound["can_edit"]!);
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(server, HttpMethod.Put, "/api/v1/host-bindings", ServerRole.Viewer, "{\"bindings\":[]}")).StatusCode);
        var dropped = await CallAsync(server, HttpMethod.Put, "/api/v1/host-names", ServerRole.Admin, JsonSerializer(new { names = new[] { new { name = "other.example.com" } } }));
        Assert.Equal(HttpStatusCode.BadRequest, dropped.StatusCode);
        Assert.Contains("'acme'", await dropped.Content.ReadAsStringAsync());

        // a host-name list or signature settings the Gateway cannot read are refused, naming the file
        foreach (var (file, text, expected) in new[]
        {
            (DbDataGateway.Server.Tls.HostNames.FileName, "schema: host-names/1\nnames:\n  - name: sent.example.com\nsignIn: sent.example.com\n", "signIn"),
            (DbDataGateway.Server.Tls.HostNames.FileName, "names: []\n", "schema"),
            (DbDataGateway.Server.Management.GatewaySignatures.FileName, "schema: gateway-signatures/1\nrequired:\n  - app\noptional:\n  - app\n", "both"),
            (DbDataKit.Apps.HostBindings.FileName, "schema: host-bindings/1\nbindings:\n  - name: elsewhere.example.com\n    instance: acme\n", "elsewhere.example.com"),
            (DbDataKit.Apps.HostBindings.FileName, "schema: host-bindings/1\nbindings:\n  - name: sent.example.com\n    app: acme\n", "app"),
        })
        {
            var wrong = new Dictionary<string, string>(files) { [file] = text };
            var answered = await CallAsync(server, HttpMethod.Put, "/api/v1/config/copy", ServerRole.Admin, JsonSerializer(new
            {
                commit = "ccccccc1234567890abcdef1234567890abcdef1", digest = DbDataKit.Config.Git.LocalConfigCopy.Digest(wrong), basis = (string)answer["local_digest"]!, files = wrong,
            }));
            var said = await answered.Content.ReadAsStringAsync();
            Assert.True(answered.StatusCode == HttpStatusCode.UnprocessableEntity, said);
            Assert.Contains(file, said);
            Assert.Contains(expected, said);
        }

        // a server.yaml the Gateway cannot read is refused, naming the file, and nothing is written
        var broken = new Dictionary<string, string>(files) { ["server.yaml"] = "schemaVersion: 2\nnotASetting: 1\n" };
        var refused = await CallAsync(server, HttpMethod.Put, "/api/v1/config/copy", ServerRole.Admin, JsonSerializer(new
        {
            commit = "bbbbbbb1234567890abcdef1234567890abcdef1", digest = DbDataKit.Config.Git.LocalConfigCopy.Digest(broken), basis = (string)answer["local_digest"]!, files = broken,
        }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("server.yaml", await refused.Content.ReadAsStringAsync());
        Assert.DoesNotContain("notASetting", File.ReadAllText(Path.Combine(ConfigDirectory, "server.yaml")));
    }

    [Fact]
    public async Task The_logs_section_of_a_server_yaml_the_console_sends_sets_the_level_without_a_restart_and_a_value_it_does_not_take_is_refused()
    {
        await StartAsync();
        var server = await PairAsync();
        var book = app.Services.GetRequiredService<DbDataKit.Logs.LogBook>();
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Information, book.Levels.Start);
        var read = JsonNode.Parse(await (await CallAsync(server, HttpMethod.Get, "/api/v1/config/copy", ServerRole.Admin)).Content.ReadAsStringAsync())!;
        var files = read["files"]!.AsObject().Where(f => f.Value is not null).ToDictionary(f => f.Key, f => (string)f.Value!, StringComparer.Ordinal);
        var serverYaml = files.GetValueOrDefault("server.yaml") ?? File.ReadAllText(Path.Combine(ConfigDirectory, "server.yaml"));

        var kept = new Dictionary<string, string>(files) { ["server.yaml"] = serverYaml.TrimEnd() + "\nlogs:\n  level: warning\n  keep_days: 30\n" };
        var sent = await CallAsync(server, HttpMethod.Put, "/api/v1/config/copy", ServerRole.Admin, JsonSerializer(new
        {
            commit = "dddddd1234567890abcdef1234567890abcdef12", digest = DbDataKit.Config.Git.LocalConfigCopy.Digest(kept), basis = (string)read["local_digest"]!, from = "console-a", files = kept,
        }));
        var answer = JsonNode.Parse(await sent.Content.ReadAsStringAsync())!;
        Assert.True(sent.StatusCode == HttpStatusCode.OK, answer.ToJsonString());
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, book.Levels.Start);
        Assert.Equal(30, book.Settings.KeepDays);

        var wrong = new Dictionary<string, string>(kept) { ["server.yaml"] = serverYaml.TrimEnd() + "\nlogs:\n  level: loud\n" };
        var refused = await CallAsync(server, HttpMethod.Put, "/api/v1/config/copy", ServerRole.Admin, JsonSerializer(new
        {
            commit = "eeeeee1234567890abcdef1234567890abcdef12", digest = DbDataKit.Config.Git.LocalConfigCopy.Digest(wrong), basis = (string)answer["local_digest"]!, files = wrong,
        }));
        var said = await refused.Content.ReadAsStringAsync();
        Assert.True(refused.StatusCode == HttpStatusCode.UnprocessableEntity, said);
        Assert.Contains("logs.level", said);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, book.Levels.Start);
    }
}
