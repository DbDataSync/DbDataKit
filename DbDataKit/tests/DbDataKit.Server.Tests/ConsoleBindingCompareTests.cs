using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Runner;
using DbDataKit.Runner.Execution;
using DbDataKit.Runner.Api;
using DbDataKit.Runner.Connections;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The console compares its bindings and the connections it keeps with a Runner's and a Gateway's, marks what differs, and per item adopts the other side's value or publishes its own through the publish route the servers share;
/// one combined, read-only list of the confirmations the console's <c>bindings.yml</c> and the servers' <c>bindings.yaml</c> in the console's repository record. A real console host paired with a runner in this process (<see cref="PairedRunner"/>, the real engine and routes), a Gateway and a second runner that are pairable fakes of the shared publish API (behind the
/// token check and the roles of a real server, <see cref="FakeGroup"/>).
/// </summary>
public sealed class ConsoleBindingCompareTests : IAsyncLifetime
{
    private const string Claude = "schema: connection/2\nkind: model-provider\nname: claude\nsign_in: { method: api_key, key_secret: secret:dbdatakit:server:connection:claude:key }\nmodel_provider:\n  provider: anthropic\n  models:\n    - { id: claude-sonnet-4-5, window: 200000, max_output: 8192, price: { input: 3, output: 15 } }\n";
    private const string Local = "schema: connection/2\nkind: model-provider\nname: local\nmodel_provider:\n  provider: ollama\n  models:\n    - { id: llama3.1:8b, window: 8000 }\n";
    private const string Bindings = "bindings: 1\nmodels:\n  default:\n    prod: [ { connection: claude, model: claude-sonnet-4-5 } ]\n    test: [ { connection: local, model: \"llama3.1:8b\" } ]\n    qa: [ { connection: local, model: \"llama3.1:8b\" } ]\n";
    private const string Crm = "schema: connection/2\nkind: http\nname: crm\nendpoint: https://crm.example/api\nsign_in:\n  method: api_key\n  name: X-Key\n  key_secret: 'env:DBDATAKIT_TEST_IX25_KEY'\n";

    /// <summary>A server's shared publish API as far as the compare uses it, with the roles it asks for and every call with the person the token names.</summary>
    private sealed class FakeGroup
    {
        public ConcurrentQueue<string> Calls { get; } = new();
        public ConcurrentDictionary<string, string> Agent { get; } = new();                       // "channel|slot" to bound_to, of the agent 'helper'
        public string? Refuse { get; set; }

        public void Map(WebApplication server)
        {
            IResult Needs(HttpContext c, ServerRole role, Func<IResult> then)
            {
                Calls.Enqueue($"{c.Request.Method} {c.Request.Path.Value!["/api/v1/".Length..]} by {c.ManagementToken().SubjectName}");
                return ManagementAuthorization.Authorize(c.ManagementToken(), role).Allowed ? then() : Results.Json(new { error = $"This needs the {role.ToString().ToLowerInvariant()} role." }, statusCode: 403);
            }

            server.MapGet("/api/v1/definitions/{kind}", (HttpContext c, string kind) => Needs(c, ServerRole.Viewer, () =>
                kind == "agent" ? Results.Json(new { definitions = new[] { new { name = "helper" } } })
                : Results.Json(new { error = "There is no such kind." }, statusCode: 404)));
            server.MapGet("/api/v1/definitions/{kind}/{name}", (HttpContext c, string kind, string name) => Needs(c, ServerRole.Viewer, () =>
                kind == "agent"
                    ? Results.Json(new
                    {
                        name, latest_version = 1, channels = new[] { new { channel = "prod", active = (int?)1 } },
                        bindings = Agent.Select(a => new { channel = a.Key.Split('|')[0], slot = a.Key.Split('|')[1], bound_to = a.Value, revision = 1 }),
                    })
                    : Results.Json(new { error = "There is no such definition." }, statusCode: 404)));
            server.MapPut("/api/v1/bindings/{channel}/{kind}/{name}", async (HttpContext c, string channel, string kind, string name) =>
            {
                var body = JsonNode.Parse(await new StreamReader(c.Request.Body).ReadToEndAsync())!.AsObject();
                return Needs(c, ServerRole.Admin, () =>
                {
                    if (Refuse is { } words) return Results.Json(new { error = words }, statusCode: 409);
                    foreach (var (slot, value) in body["slots"]!.AsObject()) Agent[$"{channel}|{slot}"] = (string)value!;
                    return Results.Json(new { name, channel });
                });
            });
            server.MapDelete("/api/v1/bindings/{channel}/{kind}/{name}/{slot}", (HttpContext c, string channel, string kind, string name, string slot) => Needs(c, ServerRole.Admin, () =>
                Agent.TryRemove($"{channel}|{slot}", out _) ? Results.Json(new { slot, unbound = true }) : Results.Json(new { error = "not bound" }, statusCode: 404)));
        }
    }

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ddk-ix25-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly FakeGroup _gateway = new();
    private readonly FakeGroup _otherRunner = new();
    private PairableServer _gatewayServer = null!;
    private PairableServer _runnerServer = null!;
    private PairedRunner _runner = null!;
    private WebApplication _app = null!;
    private HttpClient _http = null!;
    private string _admin = "";
    private string _viewer = "";

    public async ValueTask InitializeAsync()
    {
        Environment.SetEnvironmentVariable("DBDATAKIT_TEST_IX25_KEY", null);
        Directory.CreateDirectory(Path.Combine(_directory, "connections"));
        File.WriteAllText(Path.Combine(_directory, "connections", "claude.yml"), Claude);
        File.WriteAllText(Path.Combine(_directory, "connections", "local.yml"), Local);
        File.WriteAllText(Path.Combine(_directory, "connections", "crm.yml"), Crm);
        File.WriteAllText(Path.Combine(_directory, "bindings.yml"), Bindings);

        _gateway.Agent["prod|model:default"] = "claude/claude-sonnet-4-5";          // the same as the console's
        _gateway.Agent["test|model:default"] = "claude/claude-sonnet-4-5";          // the console says local for test
        _gateway.Agent["dev|model:default"] = "local/llama3.1:8b";                   // the console has no dev
        _gateway.Agent["prod|other-slot"] = "erp";                                   // a slot that stands for no console slot is not an item
        // the Gateway was started with --skip-folder-permissions-check: its /version says so
        _gatewayServer = await PairableServer.StartAsync(product: ServerProducts.Gateway, instanceId: "gateway-1", map: _gateway.Map, loosened: [DbDataKit.Hosting.Startup.FolderPermissions.Setting]);
        _runnerServer = await PairableServer.StartAsync(product: ServerProducts.Runner, instanceId: "runner-2", map: _otherRunner.Map);

        _runner = await PairedRunner.StartAsync("runner-1");
        // the console's own start skipped the check too
        var settings = new ConsoleSettings(_directory, new Uri("https://localhost:0")) { SkipFolderPermissionsCheck = true };
        _app = TestConsole.Build(settings, ConsoleHost.Certificate(_directory), _ => { }, webRoot: _directory);
        await _app.StartAsync();
        _http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(_app.Urls.First()) };
        _admin = Session(ConsoleRole.Admin);
        var instances = _app.Services.GetRequiredService<ConsoleInstances>();
        await _runner.JoinAsync(_app, "Runner one");
        await _gatewayServer.JoinAsync(_app, ServerRole.Admin | ServerRole.Operator, "Gateway");
        await _runnerServer.JoinAsync(_app, ServerRole.Admin | ServerRole.Operator, "Other runner");
        _viewer = Session(ConsoleRole.Viewer);
    }

    public async ValueTask DisposeAsync()
    {
        Environment.SetEnvironmentVariable("DBDATAKIT_TEST_IX25_KEY", null);
        _http.Dispose();
        try { await _app.StopAsync(); } catch (ObjectDisposedException) { }
        await _app.DisposeAsync();
        await _gatewayServer.DisposeAsync();
        await _runnerServer.DisposeAsync();
        await _runner.DisposeAsync();
        TestFolders.Delete(_directory);
    }

    private string _adminId = "";

    private string Session(ConsoleRole role)
    {
        var user = TestPeople.Create(_app.Services, role + " person", role);
        if (role == ConsoleRole.Admin) _adminId = user.Id;
        return TestPeople.Session(_app.Services, user);
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> Call(HttpMethod method, string path, string? session, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (session is not null) request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await _http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        JsonNode? json = null;
        try { json = text.Length > 0 ? JsonNode.Parse(text) : null; } catch (System.Text.Json.JsonException) { }
        return (response.StatusCode, json);
    }

    private StateDatabase State => _app.Services.GetRequiredService<StateDatabase>();

    private async Task<JsonArray> Items(string server = "Gateway")
    {
        var (status, view) = await Call(HttpMethod.Get, $"/api/bindings/compare?server={server}", _viewer);
        Assert.True(status == HttpStatusCode.OK, $"compare with {server}: {status} {view?.ToJsonString()}");
        return view!["items"]!.AsArray();
    }

    private static JsonObject Item(JsonArray items, string id) => items.Single(i => (string)i!["id"]! == id)!.AsObject();

    private object Decision(JsonObject item, string server = "Gateway") =>
        new { server, family = (string)item["family"]!, name = (string)item["name"]!, definitionKind = (string?)item["definitionKind"], slot = (string?)item["slot"], channel = (string?)item["channel"], expected = (string?)item["there"] };

    [Fact]
    public async Task An_install_whose_production_channels_are_live_eu_and_live_us_keeps_its_lifecycle_sends_it_to_each_server_and_reads_production_from_its_kinds()
    {
        var live = new
        {
            channels = new object[]
            {
                new { name = "live-eu", kind = "production" },
                new { name = "live-us", kind = "production" },
                new { name = "test-us", kind = "test", may_read = new[] { "live-us" } },
                new { name = "prod", kind = "test", may_read = new[] { "live-eu" } },
            },
        };
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(HttpMethod.Put, "/api/channels", _viewer, live)).Status);
        // a new install's lifecycle is in the configuration repository from the start: dev, test and prod, with prod of kind production
        var config = _app.Services.GetRequiredService<ConsoleConfigRepository>();
        var started = DbDataKit.Connections.Bindings.LifecycleFile.Parse(File.ReadAllText(DbDataKit.Connections.Bindings.LifecycleFile.PathIn(config.Directory)), "lifecycles/default.yaml");
        Assert.Equal(["prod", "test", "dev"], started.Names);
        Assert.Equal([DbDataKit.Dialect.ChannelKinds.Production, DbDataKit.Dialect.ChannelKinds.Test, DbDataKit.Dialect.ChannelKinds.Development], started.Channels.Select(c => c.Kind).ToArray());
        var before = await Call(HttpMethod.Get, "/api/channels", _viewer);
        Assert.Equal((HttpStatusCode.OK, "prod", "production"), (before.Status, (string?)before.Body!["channel_when_none_named"], (string?)before.Body!["channels"]![0]!["kind"]));
        Assert.Equal(["prod"], before.Body!["channels"]![1]!["may_read"]!.AsArray().Select(n => (string)n!).ToArray());

        // a channel whose kind is not development, test or production is refused, naming the channel
        var unnamed = await Call(HttpMethod.Put, "/api/channels", _admin, new { channels = new object[] { new { name = "live-eu", kind = "production" }, new { name = "try", kind = "staging" } } });
        Assert.Equal(HttpStatusCode.BadRequest, unnamed.Status);
        Assert.Contains("'try'", (string)unnamed.Body!["error"]!);

        // leaving out test and dev and adding live-eu, live-us and test-us in one save is a rename, which is refused; the channels are added first
        var renaming = await Call(HttpMethod.Put, "/api/channels", _admin, live);
        Assert.Equal((HttpStatusCode.Conflict, ConsoleChannels.RenameCode), (renaming.Status, (string?)renaming.Body!["code"]));
        var added = await Call(HttpMethod.Put, "/api/channels", _admin, new { channels = live.channels.Concat([new { name = "test", kind = "test" }, new { name = "dev", kind = "development" }]).ToArray() });
        Assert.True(added.Status == HttpStatusCode.OK, added.Body?.ToJsonString());

        // the list leaves out test and dev: the save waits for the confirmation, naming them and what stays under their names
        var leaving = await Call(HttpMethod.Put, "/api/channels", _admin, live);
        Assert.Equal((HttpStatusCode.Conflict, ConsoleChannels.ConfirmCode), (leaving.Status, (string?)leaving.Body!["code"]));
        Assert.Contains("The list leaves out 'test', 'dev'.", (string)leaving.Body!["error"]!);
        Assert.Contains("Nothing stored under those names is renamed or moved.", (string)leaving.Body!["error"]!);
        Assert.Contains("the delivery and model bindings under those names stay", (string)leaving.Body!["error"]!);

        var (status, shown) = await Call(HttpMethod.Put, "/api/channels", _admin, new { live.channels, confirm_leaving = true });
        Assert.True(status == HttpStatusCode.OK, $"{status} {shown?.ToJsonString()}");
        Assert.Equal(["live-eu", "live-us", "test-us", "prod"], shown!["channels"]!.AsArray().Select(c => (string)c!["name"]!).ToArray());
        Assert.Equal("prod", (string?)shown!["channel_when_none_named"]);
        Assert.Equal("Admin person", config.History().First().AuthorName);
        // each Gateway and Runner gets the same list in its configuration folder
        var file = File.ReadAllText(DbDataKit.Connections.Bindings.LifecycleFile.PathIn(config.Directory));
        foreach (var server in new[] { "gateway-1", "runner-1", "runner-2" })
            Assert.Equal(file, File.ReadAllText(DbDataKit.Connections.Bindings.LifecycleFile.PathIn(Path.Combine(config.Directory, "servers", server))));

        // production is the channel's kind: a test channel on live-us's connection needs the confirmation, and prod, now of kind test, does too
        var bindings = _app.Services.GetRequiredService<ConsoleBindings>();
        Assert.True(bindings.ReleaseChannels.IsProduction("live-us"));
        var set = DbDataKit.Connections.Bindings.BindingsLoader.Load(
            "bindings: 1\ndelivery:\n  alerts:\n    live-eu: hook-eu\n    live-us: hook-us\n    test-us: hook-us\n    prod: hook-eu\n", "bindings.yml", bindings.ReleaseChannels).Bindings!;
        Assert.Equal(["prod", "test-us"], bindings.NeedingConfirmation(set).Select(u => u.Release).Order(StringComparer.Ordinal).ToArray());
        // a confirmation on a production channel is refused, naming it
        var confirmed = DbDataKit.Connections.Bindings.BindingsLoader.Load(
            "bindings: 1\ndelivery:\n  alerts:\n    live-eu: { connection: hook-eu, production_confirmed: { by: ada, at: \"2026-11-10T09:00:00Z\" } }\n", "bindings.yml", bindings.ReleaseChannels);
        Assert.Contains(confirmed.Diagnostics, d => d.Message.Contains("`live-eu` is a production channel", StringComparison.Ordinal));

        // a Runner group that serves a channel the list leaves out keeps the list as it is
        var groupFile = Path.Combine(config.Directory, "servers", "runner-1", RunnerGroupConfig.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(groupFile)!);
        File.WriteAllText(groupFile, "schema: runner/2\nchannels: [live-eu, test-us]\n");
        var served = await Call(HttpMethod.Put, "/api/channels", _admin, new { channels = new object[] { new { name = "live-eu", kind = "production" }, new { name = "prod", kind = "test", may_read = new[] { "live-eu" } } } });
        Assert.Equal((HttpStatusCode.Conflict, "served"), (served.Status, (string?)served.Body!["code"]));
        Assert.Contains("test-us", (string)served.Body!["error"]!);
        Assert.Equal(file, File.ReadAllText(DbDataKit.Connections.Bindings.LifecycleFile.PathIn(config.Directory)));
    }

    [Fact]
    public async Task A_save_that_renames_a_channel_is_refused_with_the_steps_and_an_addition_and_a_removal_in_separate_saves_go_on()
    {
        var config = _app.Services.GetRequiredService<ConsoleConfigRepository>();
        var file = DbDataKit.Connections.Bindings.LifecycleFile.PathIn(config.Directory);
        object Channel(string name, string kind) => new { name, kind, may_read = name == "prod" ? Array.Empty<string>() : new[] { "prod" } };
        var started = File.ReadAllText(file);

        // test renamed qa on the page: test leaves the list and qa joins it in the same save
        var renamed = await Call(HttpMethod.Put, "/api/channels", _admin, new { channels = new[] { Channel("prod", "production"), Channel("qa", "test"), Channel("dev", "development") }, confirm_leaving = true });
        Assert.Equal((HttpStatusCode.Conflict, ConsoleChannels.RenameCode), (renamed.Status, (string?)renamed.Body!["code"]));
        Assert.Equal("The list leaves out 'test' and adds 'qa' in one save. A channel can't be renamed. To put 'qa' in place of 'test': save the list with 'qa' added; "
            + "save it again without 'test'; then move each item left under 'test' to 'qa' (Move under \"Left under channels off the list\" on this page, or channel-orphan move).",
            (string?)renamed.Body!["error"]);
        Assert.Equal(started, File.ReadAllText(file));

        // the same change in two saves: qa is added, then test is left out once the person confirms
        var added = await Call(HttpMethod.Put, "/api/channels", _admin, new { channels = new[] { Channel("prod", "production"), Channel("test", "test"), Channel("qa", "test"), Channel("dev", "development") } });
        Assert.True(added.Status == HttpStatusCode.OK, added.Body?.ToJsonString());
        var removing = new { channels = new[] { Channel("prod", "production"), Channel("qa", "test"), Channel("dev", "development") } };
        var leaving = await Call(HttpMethod.Put, "/api/channels", _admin, removing);
        Assert.Equal((HttpStatusCode.Conflict, ConsoleChannels.ConfirmCode), (leaving.Status, (string?)leaving.Body!["code"]));
        var removed = await Call(HttpMethod.Put, "/api/channels", _admin, new { removing.channels, confirm_leaving = true });
        Assert.True(removed.Status == HttpStatusCode.OK, removed.Body?.ToJsonString());
        Assert.Equal(["prod", "qa", "dev"], removed.Body!["channels"]!.AsArray().Select(c => (string)c!["name"]!).ToArray());
    }

    [Fact]
    public async Task The_channels_list_of_an_earlier_release_is_refused_naming_it_until_the_channels_are_saved_again()
    {
        var config = _app.Services.GetRequiredService<ConsoleConfigRepository>();
        var channels = _app.Services.GetRequiredService<ConsoleChannels>();
        var old = Path.Combine(config.Directory, DbDataKit.Connections.Bindings.LifecycleFile.RetiredFileName);
        var copy = Path.Combine(config.Directory, "servers", "runner-1", DbDataKit.Connections.Bindings.LifecycleFile.RetiredFileName);
        File.WriteAllText(old, "schema: channels/1\nchannels:\n  prod: { production: true }\n");
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.WriteAllText(copy, "schema: channels/1\nchannels:\n  prod: { production: true }\n");
        try
        {
            var shown = await Call(HttpMethod.Get, "/api/channels", _viewer);
            Assert.Contains("channels.yaml", (string)shown.Body!["problem"]!);
            Assert.Contains("lifecycles/default.yaml", (string)shown.Body!["problem"]!);
            var refused = Assert.Throws<DbDataKit.Dialect.ReleaseChannelListException>(() => channels.Current);
            Assert.Contains("channels.yaml", refused.Message);
            // the servers keep their copies while the console's channels do not read
            channels.KeepCopies();
            Assert.True(File.Exists(copy));

            // saving the channels writes the lifecycle, and takes the old file and the servers' old copies away
            var (status, body) = await Call(HttpMethod.Put, "/api/channels", _admin, new { channels = new object[] { new { name = "prod", kind = "production" }, new { name = "test", kind = "test", may_read = new[] { "prod" } }, new { name = "dev", kind = "development", may_read = new[] { "prod" } } } });
            Assert.True(status == HttpStatusCode.OK, body?.ToJsonString());
            Assert.Null((string?)body!["problem"]);
            Assert.False(File.Exists(old));
            Assert.False(File.Exists(copy));
            Assert.True(File.Exists(DbDataKit.Connections.Bindings.LifecycleFile.PathIn(Path.Combine(config.Directory, "servers", "runner-1"))));
        }
        finally
        {
            File.Delete(old);
            File.Delete(copy);
        }
    }

    [Fact]
    public async Task A_value_that_differs_is_listed_with_each_side_and_what_stands_for_no_console_slot_is_not()
    {
        var items = await Items();
        Assert.Equal("same", (string)Item(items, "binding/agent/helper/model:default/prod")["state"]!);
        var test = Item(items, "binding/agent/helper/model:default/test");
        Assert.Equal(("differs", "local/llama3.1:8b", "claude/claude-sonnet-4-5"), ((string)test["state"]!, (string)test["here"]!, (string)test["there"]!));
        Assert.True((bool)test["canAdopt"]! && (bool)test["canPublish"]!);
        var dev = Item(items, "binding/agent/helper/model:default/dev");
        Assert.Equal(("only-there", null), ((string)dev["state"]!, (string?)dev["here"]));
        var qa = Item(items, "binding/agent/helper/model:default/qa");
        Assert.Equal(("only-here", null), ((string)qa["state"]!, (string?)qa["there"]));
        Assert.DoesNotContain(items, i => (string?)i!["slot"] == "other-slot");

        // a Gateway shares no connection with the console (database connections there, outside systems here): bindings only
        Assert.DoesNotContain(items, i => (string)i!["family"]! == "connection");

        // read only: nothing was written on either side
        Assert.DoesNotContain(_gateway.Calls, c => !c.StartsWith("GET "));
        Assert.Equal(Bindings, File.ReadAllText(Path.Combine(_directory, "bindings.yml")));

        // a viewer reads; a server that is neither a runner nor a Gateway, or not there, is refused in words
        Assert.Equal(HttpStatusCode.NotFound, (await Call(HttpMethod.Get, "/api/bindings/compare?server=nowhere", _viewer)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Call(HttpMethod.Get, "/api/bindings/compare", _viewer)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(HttpMethod.Get, "/api/bindings/compare?server=Gateway", null)).Status);
    }

    [Fact]
    public async Task Adopt_changes_the_consoles_file_through_its_own_reader_and_records_who_did_it_and_nothing_is_sent_to_the_server()
    {
        var test = Item(await Items(), "binding/agent/helper/model:default/test");
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(HttpMethod.Post, "/api/bindings/compare/adopt", _viewer, Decision(test))).Status);

        var (status, answer) = await Call(HttpMethod.Post, "/api/bindings/compare/adopt", _admin, Decision(test));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("same", (string)answer!["item"]!["state"]!);
        var file = File.ReadAllText(Path.Combine(_directory, "bindings.yml"));
        Assert.Contains("claude", file);
        var bindings = _app.Services.GetRequiredService<ConsoleBindings>();
        Assert.Equal("claude", bindings.Current.Find(DbDataKit.Connections.Bindings.SlotKind.ModelChat, "default")!.PerChannel["test"][0].Connection);
        Assert.Equal("local", bindings.Current.Find(DbDataKit.Connections.Bindings.SlotKind.ModelChat, "default")!.PerChannel["qa"][0].Connection);   // the rest of the slot is as it was
        Assert.Equal("same", (string)Item(await Items(), "binding/agent/helper/model:default/test")["state"]!);
        Assert.DoesNotContain(_gateway.Calls, c => !c.StartsWith("GET "));

        var audit = new AuditLog(State, ConsoleState.ServiceId).Read(new AuditQuery(VerbPrefix: "bindings.adopt"));
        var entry = Assert.Single(audit).Entry;
        Assert.Equal("person", entry.ActorKind);
        Assert.Equal(_adminId, entry.ActorId);
        Assert.Contains("claude/claude-sonnet-4-5", entry.Detail);
        Assert.Contains("Gateway", entry.Detail);

        // a slot the other side holds and the console does not is adopted whole; a value another side changed meanwhile is not
        var dev = Item(await Items(), "binding/agent/helper/model:default/dev");
        _gateway.Agent["dev|model:default"] = "claude/claude-sonnet-4-5";
        var stale = await Call(HttpMethod.Post, "/api/bindings/compare/adopt", _admin, Decision(dev));
        Assert.Equal(HttpStatusCode.Conflict, stale.Status);
        Assert.Contains("changed since you looked", (string)stale.Body!["error"]!);
        var fresh = Item(await Items(), "binding/agent/helper/model:default/dev");
        Assert.Equal(HttpStatusCode.OK, (await Call(HttpMethod.Post, "/api/bindings/compare/adopt", _admin, Decision(fresh))).Status);
        Assert.Equal("claude", bindings.Current.Find(DbDataKit.Connections.Bindings.SlotKind.ModelChat, "default")!.PerChannel["dev"][0].Connection);
    }

    [Fact]
    public async Task Adopt_refuses_a_value_the_console_cannot_keep_naming_why_and_changes_nothing()
    {
        _gateway.Agent["test|model:default"] = "ghost/model-x";                       // a connection the console does not have
        var test = Item(await Items(), "binding/agent/helper/model:default/test");
        var (status, answer) = await Call(HttpMethod.Post, "/api/bindings/compare/adopt", _admin, Decision(test));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Contains("ghost", answer!["diagnostics"]!.ToJsonString());
        Assert.Equal(Bindings, File.ReadAllText(Path.Combine(_directory, "bindings.yml")));

        _gateway.Agent["test|model:default"] = "claude";                              // a model slot's choice names its model
        var bare = Item(await Items(), "binding/agent/helper/model:default/test");
        var (bad, words) = await Call(HttpMethod.Post, "/api/bindings/compare/adopt", _admin, Decision(bare));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad);
        Assert.Contains("names no model", (string)words!["error"]!);
    }

    [Fact]
    public async Task Publish_reaches_a_gateway_by_the_shared_route_as_the_signed_in_person_and_is_audited_and_an_only_there_binding_is_emptied()
    {
        var test = Item(await Items(), "binding/agent/helper/model:default/test");
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(HttpMethod.Post, "/api/bindings/compare/publish", _viewer, Decision(test))).Status);

        var (status, answer) = await Call(HttpMethod.Post, "/api/bindings/compare/publish", _admin, Decision(test));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("same", (string)answer!["item"]!["state"]!);
        Assert.Equal("local/llama3.1:8b", _gateway.Agent["test|model:default"]);
        Assert.Contains("PUT bindings/test/agent/helper by Admin person", _gateway.Calls);               // the shared publish route, the person as the actor

        // the console's value for a channel the Gateway has none for
        var qa = Item(await Items(), "binding/agent/helper/model:default/qa");
        Assert.Equal(HttpStatusCode.OK, (await Call(HttpMethod.Post, "/api/bindings/compare/publish", _admin, Decision(qa))).Status);
        Assert.Equal("local/llama3.1:8b", _gateway.Agent["qa|model:default"]);

        // the console holds none for dev: publishing that empties the Gateway's slot
        var dev = Item(await Items(), "binding/agent/helper/model:default/dev");
        Assert.Equal(HttpStatusCode.OK, (await Call(HttpMethod.Post, "/api/bindings/compare/publish", _admin, Decision(dev))).Status);
        Assert.False(_gateway.Agent.ContainsKey("dev|model:default"));
        Assert.Contains("DELETE bindings/dev/agent/helper/model:default by Admin person", _gateway.Calls);

        var audit = new AuditLog(State, ConsoleState.ServiceId).Read(new AuditQuery(VerbPrefix: "bindings.publish"));
        Assert.Equal(3, audit.Count);
        Assert.All(audit, a => Assert.Equal("Gateway", a.Entry.TargetId!.Split('/')[0]));

        // the Gateway's refusal comes back in its words and the console records nothing
        _gateway.Refuse = "The slot is locked.";
        _gateway.Agent["prod|model:default"] = "local/llama3.1:8b";
        var prod = Item(await Items(), "binding/agent/helper/model:default/prod");
        var (refused, words) = await Call(HttpMethod.Post, "/api/bindings/compare/publish", _admin, Decision(prod));
        Assert.Equal(HttpStatusCode.Conflict, refused);
        Assert.Contains("The slot is locked.", (string)words!["error"]!);
        Assert.Equal(3, new AuditLog(State, ConsoleState.ServiceId).Read(new AuditQuery(VerbPrefix: "bindings.publish")).Count);
    }

    [Fact]
    public async Task A_connection_of_the_console_is_not_published_to_a_gateway_which_keeps_database_connections_and_says_so()
    {
        var (status, answer) = await Call(HttpMethod.Post, "/api/bindings/compare/publish", _admin, new { server = "Gateway", family = "connection", name = "crm" });
        Assert.Equal(HttpStatusCode.NotFound, status);                       // nothing to compare: there is no such item on a Gateway
        Assert.Contains("nothing to compare", (string)answer!["error"]!);
        Assert.DoesNotContain(_gateway.Calls, c => !c.StartsWith("GET "));
    }

    [Fact]
    public async Task A_paired_runners_connection_copy_is_compared_by_version_published_by_the_connection_copy_call_and_adopted_back()
    {
        Assert.Equal(HttpStatusCode.OK, (await Call(HttpMethod.Put, "/api/bindings/runner/runner-1/orders/source", _admin, new RunnerSlotBody(new() { ["prod"] = "crm" }))).Status);
        var items = await Items("runner-1");
        var same = Item(items, "connection/crm");
        Assert.Equal("same", (string)same["state"]!);
        Assert.Equal(ConnectionCopyVersion.Of(Crm), (string)same["there"]!);

        // the console's file changes: the runner's copy is older, publishing sends the connection again
        File.WriteAllText(Path.Combine(_directory, "connections", "crm.yml"), Crm + "# changed\n");
        var differs = Item(await Items("runner-1"), "connection/crm");
        Assert.Equal("differs", (string)differs["state"]!);
        var (published, _) = await Call(HttpMethod.Post, "/api/bindings/compare/publish", _admin, Decision(differs, "runner-1"));
        Assert.Equal(HttpStatusCode.OK, published);
        Assert.Equal("same", (string)Item(await Items("runner-1"), "connection/crm")["state"]!);
        Assert.Equal(ConnectionCopyVersion.Of(Crm + "# changed\n"), new ConnectionCopies(_runner.State).Get("crm")!.Version);

        // the runner's copy is changed on the runner; adopting writes it into the console's file
        new RunnerConnectionService(_runner.State).Put("crm", Crm + "# on the runner\n", new RunnerActor("ops", "ops", "command", "runner-1"));
        var theirs = Item(await Items("runner-1"), "connection/crm");
        Assert.Equal("differs", (string)theirs["state"]!);
        Assert.Equal(HttpStatusCode.OK, (await Call(HttpMethod.Post, "/api/bindings/compare/adopt", _admin, Decision(theirs, "runner-1"))).Status);
        Assert.Contains("# on the runner", File.ReadAllText(Path.Combine(_directory, "connections", "crm.yml")));
        Assert.Equal("same", (string)Item(await Items("runner-1"), "connection/crm")["state"]!);
    }

    [Fact]
    public async Task The_confirmations_of_the_bindings_files_are_one_read_only_list_and_one_held_by_two_servers_appears_once()
    {
        const string Setting = "production_binding_on_non_production";
        File.WriteAllText(Path.Combine(_directory, "bindings.yml"), Bindings +
            "delivery:\n  alerts:\n    prod: hook\n    test: { connection: hook, production_confirmed: { by: ada, at: \"2026-11-10T09:00:00Z\", note: the live hook } }\n");
        var config = _app.Services.GetRequiredService<ConsoleConfigRepository>();
        string InFolder(string server, string path, string text)
        {
            var file = Path.Combine(config.Directory, "servers", server, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
            return file;
        }

        static string Runner(string by, string at) =>
            $"schema: definition-bindings/1\nintegration:\n  orders:\n    dev:\n      slots:\n        source: \"crm\"\n      production_confirmed:\n        source:\n          by: \"{by}\"\n          at: \"{at}\"\n          note: \"the live crm\"\n" +
            "    test:\n      slots:\n        source: \"crm-test\"\n      run_without_sandbox:\n        \"4\":\n          by: \"di\"\n          at: \"2026-11-09T09:00:00Z\"\n";
        // the same production binding confirmed on two Runners: one line, both holders named
        config.Commit([InFolder("runner-1", "bindings.yaml", Runner("bo", "2026-11-11T09:00:00Z")), InFolder("runner-2", "bindings.yaml", Runner("cy", "2026-11-12T09:00:00Z"))], "the runners' bindings");

        var (status, view) = await Call(HttpMethod.Get, "/api/bindings/posture", _viewer);
        Assert.Equal(HttpStatusCode.OK, status);
        var entries = view!["entries"]!.AsArray();
        Assert.Equal(["bindings/delivery/alerts/test", "bindings/runner/orders/source/dev", "orders@4:test"], entries.Select(e => (string)e!["scope"]!).ToArray());
        var once = entries[1]!;
        Assert.Equal(["Other runner", "Runner one"], once["heldBy"]!.AsArray().Select(h => (string)h!).ToArray());
        Assert.Equal(("bo", Setting), ((string)once["chosenBy"]!, (string)once["setting"]!));          // the first record is the one shown
        Assert.Contains("that production uses", (string)once["effect"]!);
        Assert.Equal(("unsandboxed", "di"), ((string)entries[2]!["setting"]!, (string)entries[2]!["chosenBy"]!));
        Assert.Equal(["console"], entries[0]!["heldBy"]!.AsArray().Select(h => (string)h!).ToArray());
        Assert.Equal(["console", "Runner one", "Other runner"], view["sources"]!.AsArray().Select(s => (string)s!["holder"]!).ToArray());
        Assert.All(view["sources"]!.AsArray(), s => Assert.True((bool)s!["ok"]!));
        // the servers whose start skips the folder permissions check are marked: the console and the Gateway, not the runners
        var marked = view["servers"]!.AsArray();
        Assert.Equal(["console", "Gateway"], marked.Select(m => (string)m!["server"]!).ToArray());
        Assert.All(marked, m => Assert.Equal("startup.skip_folder_permissions_check", (string)m!["setting"]!));
        Assert.Equal(ServerProducts.Gateway, (string)marked[1]!["product"]!);
        Assert.Contains("whatever the folder's owner and access list", (string)marked[0]!["effect"]!);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(HttpMethod.Get, "/api/bindings/posture", null)).Status);

        // a Gateway's bindings are read from its configuration folder too, and a file that does not read is named with its problem while the rest is listed
        config.Commit([InFolder("gateway-1", "gateway/bindings.yaml", "schema: definition-bindings/1\nagent:\n  helper:\n    test:\n      slots:\n        erp: \"erp\"\n      production_confirmed:\n        erp:\n          by: \"ed\"\n          at: \"2026-11-13T09:00:00Z\"\n"),
            InFolder("runner-2", "bindings.yaml", "schema: definition-bindings/9\n")], "a gateway's bindings, a runner's that does not read");
        var (_, partial) = await Call(HttpMethod.Get, "/api/bindings/posture", _viewer);
        Assert.Contains(partial!["entries"]!.AsArray(), e => (string)e!["scope"]! == "bindings/agent/helper/erp/test" && (string)e["heldBy"]![0]! == "Gateway");
        Assert.Equal(["Runner one"], partial["entries"]!.AsArray().Single(e => (string)e!["scope"]! == "bindings/runner/orders/source/dev")!["heldBy"]!.AsArray().Select(h => (string)h!).ToArray());
        var broken = Assert.Single(partial["sources"]!.AsArray(), s => (string)s!["holder"]! == "Other runner")!;
        Assert.False((bool)broken["ok"]!);
        Assert.Contains("servers/runner-2/bindings.yaml", (string)broken["problem"]!);
    }
}
