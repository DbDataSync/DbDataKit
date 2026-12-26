using System.Collections.Concurrent;
using System.Net;
using System.Text;
using DbDataKit.Connections;
using DbDataKit.Connections.Api.Http;
using DbDataKit.Jobs;
using DbDataKit.Jobs.Testing;
using DbDataKit.Runner.Connections;
using DbDataKit.Runner.Protocol.Server;
using DbDataKit.Secrets;
using DbDataKit.State;
using DbDataKit.Testing;
using DbDataKit.Testing.State;

namespace DbDataKit.Runner.Connectors.Tests;

/// <summary>A run started with recording on: what the runtime keeps of an HTTP slot, where, and when it keeps nothing.</summary>
public sealed class HttpRecordingTests : IDisposable
{
    private const string Key = "k-91ce-supplier-key";
    private readonly HttpListener _listener;
    private readonly string _endpoint;
    private readonly ConcurrentQueue<string> _keysSeen = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TestStateDatabases _states = new();

    public HttpRecordingTests()
    {
        var (listener, port) = TestPorts.StartHttpListener(p => $"http://127.0.0.1:{p}/");
        _listener = listener;
        _endpoint = $"http://127.0.0.1:{port}/v1/";
        _ = Task.Run(ServeAsync);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Close();
        _stop.Dispose();
        _states.Dispose();
    }

    /// <summary>The supplier's API: pages of orders, and a session cookie it sets on every answer.</summary>
    private async Task ServeAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
            {
                // recovery: the test closed the listener
                return;
            }

            _keysSeen.Enqueue(context.Request.Headers["X-Api-Key"] ?? "");
            var page = context.Request.QueryString["page"] ?? "1";
            var body = Encoding.UTF8.GetBytes(page == "1" ? """{"orders":[{"id":1},{"id":2}],"next":2}""" : """{"orders":[{"id":3}],"next":null}""");
            context.Response.ContentType = "application/json";
            context.Response.Headers.Add("Set-Cookie", "session=s3cr3t");
            context.Response.Headers.Add("X-Request-Id", "req-" + page);
            await context.Response.OutputStream.WriteAsync(body);
            context.Response.Close();
        }
    }

    private sealed class Sink : IHttpRecordingSink
    {
        public ConcurrentQueue<(Guid Run, string Slot, HttpRecording Recording, string? Stopped)> Saved { get; } = new();

        public Task SaveAsync(Guid runId, string slot, string connection, HttpRecording recording, string? stopped, CancellationToken ct)
        {
            Saved.Enqueue((runId, slot, recording, stopped));
            return Task.CompletedTask;
        }
    }

    private sealed class NoLogins : ISlotResolver
    {
        public IReadOnlyDictionary<string, string> Handles(TaskRef task, IReadOnlyList<ConnectionSlot> slots) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, string>> EnvironmentAsync(IReadOnlyDictionary<string, string> handles, IReadOnlyList<ConnectionSlot> slots, CancellationToken ct) => throw new NotSupportedException();

        public Task<ConnectionGrant> ResolveAsync(string slot, string connection, string role, CancellationToken ct) => Task.FromResult(new ConnectionGrant { Slot = slot, Connection = connection, Role = role });
    }

    private RunnerConnectorRuntime Runtime(IHttpRecordingSink sink)
    {
        var supplier = ConnectionDefinitionLoader.LoadHttpConnection($"schema: connection/2\nkind: http\nname: supplier-api\nendpoint: {_endpoint}\nsign_in: {{ method: api_key, key_secret: env:SUPPLIER_KEY }}\n", "connections/supplier-api.yml").Require();
        var secrets = new SecretResolverChain([new EnvSecretProvider(name => name == "SUPPLIER_KEY" ? Key : null)]);
        return new RunnerConnectorRuntime(new InMemoryConnectionCatalog([supplier]), secrets, new NoLogins(), new ConnectorRuntimeOptions
        {
            Recordings = sink,
            Redact = text => text.Replace(Key, "***", StringComparison.Ordinal),
        });
    }

    private static async Task PullAsync(HostedConnection hosted)
    {
        await using var http = (IHttpConnection)hosted.Connection;
        foreach (var page in new[] { "1", "2" })
            (await http.SendAsync(new HttpApiRequest("GET", "orders") { Query = [new("page", page)] })).EnsureSuccess();
    }

    private static HostedOpenRequest Open(string channel, bool record) =>
        new(Guid.NewGuid(), new TaskRef("orders", channel, "pull"), "supplier", "supplier-api", HttpApi.Id, "default", RecordHttp: record);

    [Fact]
    public async Task A_recorded_run_keeps_each_request_and_answer_without_the_sign_in_or_the_cookie_and_the_recording_replays()
    {
        var sink = new Sink();
        var request = Open("dev", record: true);
        await PullAsync(await Runtime(sink).OpenAsync(request, CancellationToken.None));

        Assert.All(_keysSeen, seen => Assert.Equal(Key, seen));                                     // the API got its sign-in
        var (run, slot, recording, stopped) = Assert.Single(sink.Saved);
        Assert.Equal((request.RunId, "supplier", (string?)null), (run, slot, stopped));
        Assert.Equal(2, recording.Entries.Count);
        Assert.Equal(_endpoint, recording.Endpoint);

        var file = recording.ToJson();
        Assert.DoesNotContain(Key, file);
        Assert.DoesNotContain("X-Api-Key", file, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("s3cr3t", file);
        Assert.DoesNotContain("Set-Cookie", file, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("req-2", file);

        // the file as the run's page hands it to a draft: it loads and answers the same requests with no API
        var replay = new RecordedHttp(HttpRecording.Parse(file, "tests/recordings/supplier.json"));
        using var client = replay.Client(recording.Endpoint);
        Assert.Contains("\"next\":2", await client.GetStringAsync("orders?page=1", TestContext.Current.CancellationToken));
        Assert.Contains("\"id\":3", await client.GetStringAsync("orders?page=2", TestContext.Current.CancellationToken));
        replay.Verify();
    }

    [Fact]
    public async Task A_run_in_production_is_recorded_naming_its_channel_and_one_started_without_recording_keeps_nothing()
    {
        var sink = new Sink();
        await PullAsync(await Runtime(sink).OpenAsync(Open("dev", record: false), CancellationToken.None));
        Assert.Empty(sink.Saved);
        await PullAsync(await Runtime(sink).OpenAsync(Open(DefinitionStore.Production, record: true), CancellationToken.None));
        Assert.Equal(4, _keysSeen.Count);                                                           // both runs ran
        var recording = Assert.Single(sink.Saved).Recording;
        Assert.Equal(DefinitionStore.Production, recording.Channel);
        Assert.Equal(DefinitionStore.Production, HttpRecording.Parse(recording.ToJson(), "kept").Channel);
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public async Task The_state_keeps_one_file_per_run_and_slot_and_a_slot_opened_twice_adds_to_it(string engine)
    {
        var state = _states.Create(engine).Open([HttpRecordingsModule.Module], new StateScope(Group: "runners", Service: "dbdatakit-runner"));
        var sink = new StateHttpRecordings(state);
        var runtime = Runtime(sink);
        var request = Open("dev", record: true);
        await PullAsync(await runtime.OpenAsync(request, CancellationToken.None));
        await PullAsync(await runtime.OpenAsync(request with { }, CancellationToken.None));

        var store = new HttpRecordingStore(state);
        var row = Assert.Single(store.List(request.RunId));
        Assert.Equal(("supplier", "supplier-api", 4, (string?)null), (row.Slot, row.Connection, row.Entries, row.Stopped));
        var kept = HttpRecording.Parse(Encoding.UTF8.GetString(store.Read(request.RunId, "supplier")!), "kept");
        Assert.Equal(4, kept.Entries.Count);
        Assert.Equal(_endpoint, kept.Endpoint);
        Assert.Equal("dev", kept.Channel);
        Assert.Empty(store.List(Guid.NewGuid()));
        Assert.Null(store.Read(request.RunId, "other"));
    }
}
