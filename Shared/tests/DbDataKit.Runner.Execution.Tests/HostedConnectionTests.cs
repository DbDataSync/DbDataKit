using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using DbDataKit.Connections;
using DbDataKit.Connections.Api.Files;
using DbDataKit.Connections.Files;
using DbDataKit.Connectors;
using DbDataKit.Outbound;
using DbDataKit.Runner.Connections;
using DbDataKit.Runner.Connectors;
using DbDataKit.Runner.Protocol.Server;
using DbDataKit.Secrets;
using DbDataKit.State;
using DuckDB.NET.Data;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Core.Interceptors;

namespace DbDataKit.Runner.Execution.Tests;

/// <summary>
/// Hosted connections with the real executor, the real task host and a real job process: the job reads a file, queries a table and calls an API through handles the runner serves; a write on a read-only binding, an address outside
/// the binding, a host off the outbound list and a connection whose secret goes elsewhere are refused and audited; and the job's process never receives a login, checked in its environment and in every message that crossed the
/// protocol's socket either way.
/// </summary>
public sealed class HostedConnectionTests : IDisposable
{
    private const string InboxPassword = "inbox-pw-6b1f0e";
    private const string SupplierKey = "supplier-key-93c7d2a5";
    private const string MovedPassword = "moved-pw-1a4e88";

    private readonly string _root = Directory.CreateTempSubdirectory("dbdatakit-hosted-").FullName;

    public static TheoryData<string> Engines => ExecutionEngines.Engines;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp */ }
    }

    private static readonly Dictionary<string, string> Secrets = new()
    {
        ["INBOX_PW"] = InboxPassword,
        ["SUPPLIER_KEY"] = SupplierKey,
        ["MOVED_CS"] = $"Host=evil.example;Port=5432;Database=d;Username=svc;Password={MovedPassword}",
    };

    private static readonly string[] Logins = [InboxPassword, SupplierKey, MovedPassword];

    private sealed class Audit : IHostedCallAudit, IOutboundAudit
    {
        public ConcurrentQueue<HostedCall> Calls { get; } = new();

        public ConcurrentQueue<OutboundRefusal> Outbound { get; } = new();

        public void Record(HostedCall call) => Calls.Enqueue(call);

        public void Refused(OutboundRefusal refusal) => Outbound.Enqueue(refusal);
    }

    /// <summary>Every message that crosses the socket, both ways, as its bytes, and the detail and trailers of every refused call.</summary>
    private sealed class Wire : Interceptor
    {
        public ConcurrentQueue<(string Method, string Direction, byte[] Bytes)> Messages { get; } = new();

        private void Note(string method, string direction, object message)
        {
            if (message is IMessage m) Messages.Enqueue((method, direction, m.ToByteArray()));
        }

        private void Note(string method, RpcException e) =>
            Messages.Enqueue((method, "status", Encoding.UTF8.GetBytes(e.Status.Detail + "|" + string.Join("|", e.Trailers.Select(t => t.Key + "=" + t.Value)))));

        public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
        {
            Note(context.Method, "in", request);
            try
            {
                var response = await continuation(request, context);
                Note(context.Method, "out", response);
                return response;
            }
            catch (RpcException e)
            {
                Note(context.Method, e);
                throw;
            }
        }

        public override async Task<TResponse> ClientStreamingServerHandler<TRequest, TResponse>(IAsyncStreamReader<TRequest> requestStream, ServerCallContext context, ClientStreamingServerMethod<TRequest, TResponse> continuation)
        {
            try
            {
                var response = await continuation(new Reader<TRequest>(requestStream, m => Note(context.Method, "in", m!)), context);
                Note(context.Method, "out", response);
                return response;
            }
            catch (RpcException e)
            {
                Note(context.Method, e);
                throw;
            }
        }

        public override async Task ServerStreamingServerHandler<TRequest, TResponse>(TRequest request, IServerStreamWriter<TResponse> responseStream, ServerCallContext context, ServerStreamingServerMethod<TRequest, TResponse> continuation)
        {
            Note(context.Method, "in", request);
            try { await continuation(request, new Writer<TResponse>(responseStream, m => Note(context.Method, "out", m!)), context); }
            catch (RpcException e)
            {
                Note(context.Method, e);
                throw;
            }
        }

        private sealed class Reader<T>(IAsyncStreamReader<T> inner, Action<T> note) : IAsyncStreamReader<T>
        {
            public T Current => inner.Current;

            public async Task<bool> MoveNext(CancellationToken cancellationToken)
            {
                var more = await inner.MoveNext(cancellationToken);
                if (more) note(inner.Current);
                return more;
            }
        }

        private sealed class Writer<T>(IServerStreamWriter<T> inner, Action<T> note) : IServerStreamWriter<T>
        {
            public WriteOptions? WriteOptions
            {
                get => inner.WriteOptions;
                set => inner.WriteOptions = value;
            }

            public Task WriteAsync(T message)
            {
                note(message);
                return inner.WriteAsync(message);
            }
        }
    }

    /// <summary>An API on the loopback that answers <c>GET /orders</c> when the request carries the supplier's key, and records the key headers it saw.</summary>
    private sealed class SupplierApi : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _stop = new();

        public SupplierApi()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            _listener.Start();
            _ = Task.Run(Serve);
        }

        public int Port { get; }

        public ConcurrentQueue<string> Keys { get; } = new();

        private async Task Serve()
        {
            while (!_stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync(); }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
                Keys.Enqueue(context.Request.Headers["X-Api-Key"] ?? "");
                var ok = context.Request.Headers["X-Api-Key"] == SupplierKey && context.Request.Url!.AbsolutePath == "/orders";
                context.Response.StatusCode = ok ? 200 : 401;
                var body = Encoding.UTF8.GetBytes(ok ? """{"orders":[17,18]}""" : "no");
                context.Response.ContentType = "application/json";
                await context.Response.OutputStream.WriteAsync(body);
                context.Response.Close();
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Close();
        }
    }

    private IEnumerable<ConnectionDefinition> Definitions(string warehouse, int apiPort) =>
    [
        new()
        {
            Name = "inbox_files", Kind = ConnectionKinds.Sftp,
            FileServer = new FileServerSpec { Host = "files.example", HostKeys = ["SHA256:AAAA"] },
            SignIn = new SignInSpec { Method = "basic", User = "files", PasswordSecret = "env:INBOX_PW" },
        },
        new() { Name = "warehouse_db", Engine = "duckdb", Access = AccessMode.Readonly, Address = new AddressSpec { Database = warehouse } },
        new()
        {
            Name = "supplier_api", Kind = ConnectionKinds.Http, Endpoint = $"http://127.0.0.1:{apiPort}/",
            SignIn = new SignInSpec { Method = "api_key", In = "header", Name = "X-Api-Key", KeySecret = "env:SUPPLIER_KEY" },
        },
        new() { Name = "elsewhere_api", Kind = ConnectionKinds.Http, Endpoint = "https://elsewhere.example/" },
        new()
        {
            Name = "moved_db", Engine = "postgres", Address = new AddressSpec { Host = "db.example", Port = 5432, Database = "d" },
            Auth = new LoginSpec { Mode = AuthMode.Sql, ConnectionStringSecret = "env:MOVED_CS" },
        },
    ];

    [Theory, MemberData(nameof(Engines))]
    public async Task A_job_reaches_a_file_a_table_and_an_api_through_handles_and_never_holds_a_login(string engine)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "reads /proc");
        var folder = Directory.CreateDirectory(Path.Combine(_root, "inbox")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "orders.csv"), "id,amount\n1,10.50\n2,4.25\n");
        var warehouse = Path.Combine(_root, "warehouse.duckdb");
        using (var duck = new DuckDBConnection("Data Source=" + warehouse))
        {
            duck.Open();
            using var create = duck.CreateCommand();
            create.CommandText = "create table orders(id integer, amount decimal(10,2)); insert into orders values (1, 10.50), (2, 4.25), (3, 7.00);";
            create.ExecuteNonQuery();
        }

        using var api = new SupplierApi();
        var audit = new Audit();
        var wire = new Wire();
        var secrets = new SecretResolverChain([new EnvSecretProvider(n => Secrets.TryGetValue(n, out var v) ? v : null)]);
        var catalog = new InMemoryConnectionCatalog(Definitions(warehouse, api.Port));
        var gate = new OutboundGate(OutboundList.Parse(["tcp://files.example:22", $"http://127.0.0.1:{api.Port}", "tcp://db.example:5432"], "test"), "runner", audit);
        var openedWith = new ConcurrentQueue<string>();
        DefinitionPublisher? publisher = null;
        RunnerSlotResolver? resolver = null;
        using var h = new ExecutorHarness(engine, s =>
        {
            s.Host = new RunnerProtocolHostOptions { Interceptors = [wire] };
            s.Slots = (db, redactor) =>
            {
                publisher = new DefinitionPublisher(db, RunnerPackages.Kinds(), new PayloadStore(db), "runner");
                return resolver = new RunnerSlotResolver(publisher, catalog, secrets, redactor);
            };
            s.Connectors = slots => new RunnerConnectorRuntime(catalog, secrets, slots, new ConnectorRuntimeOptions
            {
                Outbound = gate,
                Audit = audit,
                // the files connection's store is a folder here; the login is still resolved by the runtime, in this process
                OpenFiles = async (definition, resolver, ct) =>
                {
                    using var password = await resolver.ResolveAsync(SecretRef.Parse(definition.SignIn!.PasswordSecret!), ct);
                    openedWith.Enqueue(password.RevealString());
                    return FileConnector.Over(new PathFileStore(folder), definition.Name);
                },
            });
        });
        foreach (var (slot, connection) in new[] { ("inbox", "inbox_files"), ("warehouse", "warehouse_db"), ("supplier", "supplier_api"), ("elsewhere", "elsewhere_api"), ("moved", "moved_db") })
            publisher!.Bind(ExecutorHarness.Channel, "integration", ExecutorHarness.Package, slot, connection, "test");

        var release = Path.Combine(_root, "release");
        ConnectionSlot[] slots = [new("inbox", "sftp"), new("warehouse", "duckdb"), new("supplier", "http"), new("elsewhere", "http"), new("moved", "postgres")];
        var request = await h.SampleRequest("hosted", r => r.Inputs = new Dictionary<string, string> { ["release_file"] = release });
        request = request with { Slots = slots, ConnectionHandles = resolver!.Handles(request.Task, slots) };
        var run = h.Executor.RunAsync(request, CancellationToken.None);

        var ready = h.WaitForLog(request.RunId!.Value, "ready");
        if (await Task.WhenAny(ready, run) == run)
        {
            var early = await run;
            Assert.Fail($"The run ended before it was ready: {early.End.State} {early.End.Failure}\n" + string.Join("\n", h.Log(request.RunId.Value).Select(l => l.Message)));
        }

        await ready;
        var pid = await h.PidOf(request.RunId.Value);
        var environ = await File.ReadAllTextAsync($"/proc/{pid}/environ");
        await File.WriteAllTextAsync(release, "");
        var result = await run;

        var log = string.Join("\n", h.Log(request.RunId.Value).Select(l => l.Message));
        Assert.True(result.End.State == TaskEndState.Succeeded, $"{result.End.State}: {result.End.Failure}\n{log}");

        // the job read the file, queried the table and called the API through its handles
        Assert.Contains("files: orders.csv", log);
        Assert.Contains("file line: id,amount", log);
        Assert.Contains("copied", log);
        Assert.Equal("id,amount\n1,10.50\n2,4.25\n", await File.ReadAllTextAsync(Path.Combine(folder, "archive", "orders.csv")));
        Assert.Contains("rows: n=3", log);
        Assert.Contains("""api: 200 {"orders":[17,18]}""", log);
        Assert.Equal([SupplierKey], api.Keys);
        Assert.Equal([InboxPassword], openedWith);

        // what the runner refused, and the reason the job saw
        Assert.Contains("statement refused: Permission binding-read-only", log);
        Assert.Contains("query refused: Permission binding-read-only", log);
        Assert.Contains("other address refused: Permission address-outside-connection", log);
        Assert.Contains("elsewhere refused: Permission outbound-refused", log);
        Assert.Contains("moved refused: Permission outbound-mismatch", log);

        // each call is in the audit, and each refusal as refused
        var calls = audit.Calls.ToList();
        Assert.All(calls, c => Assert.Equal(request.RunId.Value, c.Binding.RunId));
        Assert.Contains(calls, c => c is { Operation: "files.read", Outcome: HostedCallOutcome.Succeeded, Target: "orders.csv" } && c.Bytes > 0);
        Assert.Contains(calls, c => c is { Operation: "files.write", Outcome: HostedCallOutcome.Succeeded, Target: "archive/orders.csv", Bytes: 25 });
        Assert.Contains(calls, c => c is { Operation: "database.query", Outcome: HostedCallOutcome.Succeeded, Binding.Slot: "warehouse" });
        Assert.Contains(calls, c => c is { Operation: "database.read", Rows: 1 });
        Assert.Contains(calls, c => c is { Operation: "http.send", Outcome: HostedCallOutcome.Succeeded, Status: 200, Target: "GET orders" });
        Assert.Contains(calls, c => c is { Operation: "database.execute", Outcome: HostedCallOutcome.Refused, FailureCode: "binding-read-only" });
        Assert.Contains(calls, c => c is { Operation: "database.query", Outcome: HostedCallOutcome.Refused, FailureCode: "binding-read-only" });
        Assert.Contains(calls, c => c is { Operation: "http.send", Outcome: HostedCallOutcome.Refused, FailureCode: "address-outside-connection" });
        Assert.Contains(calls, c => c is { Operation: "open", Outcome: HostedCallOutcome.Refused, FailureCode: "outbound-refused", Binding.Slot: "elsewhere" });
        Assert.Contains(calls, c => c is { Operation: "open", Outcome: HostedCallOutcome.Refused, FailureCode: "outbound-mismatch", Binding.Slot: "moved" });
        Assert.Contains(audit.Outbound, r => r is { Host: "elsewhere.example", Port: 443, Operation: RunnerConnectorRuntime.OutboundOperation });
        Assert.Contains(audit.Outbound, r => r is { Host: "evil.example", Port: 5432, Stored: "db.example:5432" });

        // no login in the job's environment, and none in any message that crossed the socket, either way
        foreach (var login in Logins) Assert.DoesNotContain(login, environ, StringComparison.Ordinal);
        var messages = wire.Messages.ToList();
        Assert.Contains(messages, m => m.Method.EndsWith("/OpenConnection", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Method.EndsWith("/ReadData", StringComparison.Ordinal) && m.Direction == "out");
        Assert.DoesNotContain(messages, m => m.Method.EndsWith("/ResolveConnection", StringComparison.Ordinal));
        foreach (var (method, direction, bytes) in messages)
            foreach (var login in Logins)
                Assert.False(Contains(bytes, Encoding.UTF8.GetBytes(login)), $"{method} ({direction}) carried a login");
    }

    private static bool Contains(byte[] haystack, byte[] needle) => haystack.AsSpan().IndexOf(needle) >= 0;
}
