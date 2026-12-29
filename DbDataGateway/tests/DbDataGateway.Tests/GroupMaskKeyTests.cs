using DbDataKit.Serving.Semantic;
using DbDataKit.State;
using DbDataKit.Testing.State;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Data;
using DbDataGateway.Server.Management;
using DbDataGateway.Server.Serving;
using DbDataGateway.Server.State;
using DbDataGateway.Tests.Hosting;
using Microsoft.Extensions.Options;

namespace DbDataGateway.Tests;

/// <summary>
/// Plan 22a GP13 (owner decision 2026-11-12): the key of the hash mask is the group's. Made once on first use, the same for every instance of the group, the same after a restart, never in the state in the clear; its rotation is an explicit
/// administrator's call that changes every hash and is audited. On PostgreSQL and SQL Server (the shared engines of the test environment).
/// </summary>
public sealed class GroupMaskKeyTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "dbgateway-maskkey-" + Guid.NewGuid().ToString("N")[..8]);
    private TestStateDatabase? _database;

    public void Dispose()
    {
        _database?.Dispose();
        DbDataGateway.Tests.Config.TestFolder.Delete(directory);
    }

    private sealed class StaticMonitor(GatewayOptions value) : IOptionsMonitor<GatewayOptions>
    {
        public GatewayOptions CurrentValue => value;
        public GatewayOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<GatewayOptions, string?> listener) => null;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 12, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class ListAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];
        public void Append(AuditEntry entry) => Entries.Add(entry);
        public IReadOnlyList<AuditEntry> Read(int limit = 100) => Entries;
    }

    /// <summary>One instance of the group: its own state connection and key object (the same secret store and state database, as a group has).</summary>
    private (GroupMaskKey Key, StateDatabase State) Instance(TestStateDatabase database, Clock clock)
    {
        var options = new GatewayOptions { DataDirectory = directory };
        var state = GatewayState.Open(directory, database.ResolvedSettings);
        return (new GroupMaskKey(state, new GroupSessionKey(state, new StaticMonitor(options)), clock), state);
    }

    private TestStateDatabase Connect(string engine = TestEngines.AnyServer) => _database = TestStateDatabase.Create(engine);

    [Theory]
    [MemberData(nameof(TestEngines.ServerNames), MemberType = typeof(TestEngines))]
    public void The_group_key_is_sent_to_an_administrator_only_and_the_send_is_audited_without_the_key(string engine)
    {
        var database = Connect(engine);
        var state = GatewayState.Open(directory, database.ResolvedSettings);
        var sessionKey = new GroupSessionKey(state, new StaticMonitor(new GatewayOptions { DataDirectory = directory }));
        var audit = new ListAudit();
        var api = new GatewayGroupKeyManagement(() => sessionKey.Key, audit, new Clock());
        ManagementCaller Holding(ServerRole roles) => new(new ValidatedToken(new TrustedTokenIssuer("console-1", "Console", [], ServerRole.Admin), "root", "Root", false, roles,
            new Dictionary<string, ServerRole>(), "token-1", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5)));

        Assert.Equal(403, api.Handle("POST", GatewayGroupKeyManagement.SendRoute, Holding(ServerRole.Viewer)).Status);
        var sent = api.Handle("POST", GatewayGroupKeyManagement.SendRoute, Holding(ServerRole.Admin));
        Assert.Equal(200, sent.Status);
        var key = (string)sent.Body["key"]!;
        Assert.Equal(sessionKey.Key.HeldText(), key);
        Assert.True(GroupCipher.Opens(key, sessionKey.Key.CheckValue!));
        var status = api.Handle("GET", GatewayGroupKeyManagement.Route, Holding(ServerRole.Viewer));
        Assert.True((bool)status.Body["held"]!);
        Assert.Null(status.Body["key"]);
        Assert.Equal(2, audit.Entries.Count);
        Assert.DoesNotContain(audit.Entries, e => e.ToString().Contains(key));
    }

    [Theory]
    [MemberData(nameof(TestEngines.ServerNames), MemberType = typeof(TestEngines))]
    public void The_key_is_made_once_on_first_use_and_is_the_same_for_every_instance_and_after_a_restart(string engine)
    {
        var database = Connect(engine);
        var clock = new Clock();
        var (a, state) = Instance(database, clock);
        var (b, _) = Instance(database, clock);
        Assert.False(a.Exists());
        var first = a.Current();
        Assert.Equal(32, first.Length);
        Assert.True(b.Exists());
        Assert.Equal(first, b.Current());          // another instance of the group has the same
        Assert.Equal(first, a.Current());
        var (restarted, _) = Instance(database, clock);
        Assert.Equal(first, restarted.Current());  // and a new process of the same group

        // the state holds it only encrypted: the raw key is not in the row
        var stored = state.Retry(() =>
        {
            using var open = state.OpenConnection();
            using var read = state.Command("trust", open, "SELECT value FROM {table:group_secret} WHERE name = $name;");
            read.Bind(state, "name", GroupMaskKey.SecretName);
            return (string)read.ExecuteScalar()!;
        });
        Assert.DoesNotContain(Convert.ToBase64String(first), stored, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToHexString(first), stored, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [MemberData(nameof(TestEngines.ServerNames), MemberType = typeof(TestEngines))]
    public void A_rotation_changes_the_key_at_once_here_and_for_another_instance_after_the_refresh_time(string engine)
    {
        var database = Connect(engine);
        var clock = new Clock();
        var (a, _) = Instance(database, clock);
        var (b, _) = Instance(database, clock);
        var before = a.Current();
        Assert.Equal(before, b.Current());
        a.Rotate();
        Assert.NotEqual(before, a.Current());
        Assert.Equal(before, b.Current());                                         // b still holds what it read
        clock.Now += GroupMaskKey.Refresh + TimeSpan.FromSeconds(1);
        Assert.Equal(a.Current(), b.Current());
        Assert.NotEqual(before, b.Current());
        var (restarted, _) = Instance(database, clock);
        Assert.Equal(a.Current(), restarted.Current());                            // the new key is the one that stays
    }

    [Fact]
    public void The_hash_of_a_value_is_stable_with_the_group_key_and_changes_when_the_key_is_rotated()
    {
        var clock = new Clock();
        var (key, _) = Instance(Connect(), clock);
        var one = DbDataKit.Access.ColumnMasks.Hash(key.Current(), "sales", "customers.customer", "Acme");
        Assert.Equal(one, DbDataKit.Access.ColumnMasks.Hash(key.Current(), "sales", "customers.customer", "Acme"));
        key.Rotate();
        Assert.NotEqual(one, DbDataKit.Access.ColumnMasks.Hash(key.Current(), "sales", "customers.customer", "Acme"));
    }

    [Fact]
    public void Rotation_through_the_management_api_needs_the_admin_role_is_audited_and_never_shows_the_value()
    {
        var clock = new Clock();
        var (key, _) = Instance(Connect(), clock);
        var options = new GatewayOptions();
        var cache = new GatewayCache(new DataSourceCatalog(new StaticMonitor(options), GatewaySources.Providers()), () => options, () => new SemanticModels());
        var audit = new ListAudit();
        var api = new GatewayAccessManagement(key, cache, audit, clock);
        ManagementCaller Holding(ServerRole roles)
        {
            var client = new TrustedTokenIssuer("console-1", "Console", [], ServerRole.Admin);
            return new ManagementCaller(new ValidatedToken(client, "ada", "Ada", false, roles, new Dictionary<string, ServerRole>(), "token-1", clock.Now, clock.Now.AddMinutes(5)));
        }

        ManagementResult Call(string method, string route, ServerRole roles) => api.HandleAsync(method, route, Holding(roles)).GetAwaiter().GetResult();

        Assert.Equal(403, Call("POST", GatewayAccessManagement.Route + "/rotate", ServerRole.Publisher).Status);
        Assert.Equal(403, Call("GET", GatewayAccessManagement.Route, ServerRole.Viewer).Status);
        Assert.Equal(405, Call("DELETE", GatewayAccessManagement.Route, ServerRole.Admin).Status);
        // a refused change is recorded under the operation's name; a refused read of definitions is not
        Assert.Equal(["mask-key.rotate"], audit.Entries.Select(e => e.Command));
        Assert.All(audit.Entries, e => Assert.StartsWith("role", e.Outcome, StringComparison.Ordinal));
        audit.Entries.Clear();

        var status = Call("GET", GatewayAccessManagement.Route, ServerRole.Admin);
        Assert.False((bool)status.Body["exists"]!);
        var before = key.Current();
        var rotated = Call("POST", GatewayAccessManagement.Route + "/rotate", ServerRole.Admin);
        Assert.Equal(200, rotated.Status);
        Assert.True((bool)rotated.Body["rotated"]!);
        Assert.NotEqual(before, key.Current());
        var entry = Assert.Single(audit.Entries);
        Assert.Equal("access mask-key rotate", entry.Command);
        Assert.Equal("ada", entry.UserId);
        Assert.DoesNotContain(Convert.ToBase64String(key.Current()), rotated.Body.ToJsonString(), StringComparison.Ordinal);
        Assert.True((bool)Call("GET", GatewayAccessManagement.Route, ServerRole.Admin).Body["exists"]!);
    }
}
