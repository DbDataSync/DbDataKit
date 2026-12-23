using DbDataKit.Monitoring;
using DbDataKit.State;
using DbDataKit.Testing.State;
using DbDataGateway.Server.State;
using DbDataGateway.Tests.Support;

namespace DbDataGateway.Tests;

/// <summary>The gateway's state database (plan 13, P02): created on first start on the database its settings name, through DbDataKit.State.</summary>
public sealed class StateTests(GatewayFixture gateway) : IClassFixture<GatewayFixture>, IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dbgateway-state-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void A_started_gateway_has_created_its_state_on_the_database_its_settings_name()
    {
        var state = gateway.Services.GetRequiredService<StateDatabase>();
        var database = TestFolderStates.For(gateway.DataDirectory);
        Assert.Equal(database.EngineId, state.Dialect.Engine);
        Assert.Equal(!database.IsServer, File.Exists(GatewayState.PathIn(gateway.DataDirectory)));   // a server engine keeps no SQLite file
        Assert.Equal(GatewayState.Modules.ToDictionary(m => m.Name, m => (long)m.Version), Registry(state));
    }

    [Fact]
    public void Opening_creates_the_data_directory_and_every_module_and_reopening_keeps_what_was_written()
    {
        var dir = Path.Combine(_dir, "not", "yet", "there");
        Assert.False(Directory.Exists(dir));

        var first = TestGateway.StateOf(dir);
        new NotificationFeedStore(first, GatewayState.ServiceId).Raise(NotificationKinds.CertificateExpiring, "the certificate ends soon");
        var second = TestGateway.StateOf(dir);

        Assert.True(Directory.Exists(dir));
        Assert.Equal(["the certificate ends soon"], new NotificationFeedStore(second, GatewayState.ServiceId).List().Select(n => n.Message));
        // every module the gateway is built from is recorded in the registry at its current version
        Assert.Equal(GatewayState.Modules.ToDictionary(m => m.Name, m => (long)m.Version), Registry(second));
    }

    private static Dictionary<string, long> Registry(StateDatabase state)
    {
        using var connection = state.OpenConnection();
        using var registry = connection.CreateCommand();
        registry.CommandText = $"SELECT module, version FROM {state.Layout!.Registry};";
        using var reader = registry.ExecuteReader();
        var recorded = new Dictionary<string, long>();
        while (reader.Read()) recorded[reader.GetString(0)] = Convert.ToInt64(reader.GetValue(1));
        return recorded;
    }

    [Fact]
    public void A_state_database_from_before_the_modules_is_refused_naming_the_database_and_the_three_interleaving_constants_are_gone()
    {
        // the gateway's own database: on SQLite the file in its folder, which the gateway opens there
        using var database = TestStateDatabase.CreateFor(_dir);
        // what an earlier gateway wrote: one schema version for the whole database
        database.MakeLegacy("CREATE TABLE Notifications (Id INT NOT NULL PRIMARY KEY, Message VARCHAR(200) NOT NULL)");

        var refused = Assert.Throws<InvalidOperationException>(() => GatewayState.Open(_dir, database.ResolvedSettings));

        Assert.Contains(database.IsServer ? database.Name : "state.db", refused.Message);
        Assert.Contains("one schema version", refused.Message);
        foreach (var gone in new[] { "HomeTemplatesBeforeGroup", "HomeTemplatesBeforeTrust", "HomeTemplatesBeforeSecrets" })
            Assert.Null(typeof(GatewayState).GetField(gone));
    }

    [Fact]
    public void A_postgresql_database_the_operator_names_keeps_the_feed_with_the_secret_resolved_when_it_is_opened()
    {
        using var database = TestStateDatabase.Create(TestEngines.AnyServer);
        var password = Environment.GetEnvironmentVariable(database.PasswordVariable)!;
        var settings = new StateSettings(database.Engine, database.Connection.Replace("env:" + database.PasswordVariable, "secret:state-db", StringComparison.Ordinal));
        var opened = GatewayState.Open(_dir, settings, text => text.Replace("secret:state-db", password));

        new NotificationFeedStore(opened, GatewayState.ServiceId).Raise(NotificationKinds.CertificateExpiring, "kept on the server");
        Assert.Equal(["kept on the server"], new NotificationFeedStore(GatewayState.Open(_dir, settings, text => text.Replace("secret:state-db", password)), GatewayState.ServiceId).List().Select(n => n.Message));
        Assert.False(File.Exists(GatewayState.PathIn(_dir)), "a server engine keeps no SQLite file");
    }

    [Fact]
    public void Each_console_reads_the_feed_on_its_own()
    {
        var store = new NotificationFeedStore(TestGateway.StateOf(_dir), GatewayState.ServiceId);
        store.Raise(NotificationKinds.CertificateExpiring, "one");
        store.Raise(NotificationKinds.CertificateExpired, "two");
        var last = store.List()[^1].Id;

        store.MarkSeen("console-a", last);

        Assert.Equal(0, store.UnreadCount(store.GetCursor("console-a")));
        Assert.Equal(2, store.UnreadCount(store.GetCursor("console-b")));
    }
}
