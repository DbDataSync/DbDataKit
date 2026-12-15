using DbDataKit.Testing.State;

namespace DbDataKit.State.Tests;

/// <summary>Plan 29a Q23: a login granted only its namespaces can open its modules and cannot read another's, on SQL Server and PostgreSQL.</summary>
public sealed class StateGrantsTests : IDisposable
{
    private readonly TestStateDatabases _engines = new();

    public void Dispose() => _engines.Dispose();

    private static StateModule Module(string name, params string[] extra) => new(name, StateScopeKind.Install, [$"CREATE TABLE {{table:item}} (id {{{{key}}}} PRIMARY KEY, label {{{{text}}}} NULL);", .. extra]);

    public static TheoryData<string> ServerEngines => [StateEngineIds.SqlServer, StateEngineIds.Postgres];

    /// <summary>The database's connection string logging in as <paramref name="login"/>.</summary>
    private static string LimitedConnection(TestStateDatabase location, string login, string password) => location.ConnectionWith(user: login, password: password);

    private static void Run(StateDatabase database, string sql)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void The_statements_name_only_the_namespaces_of_the_layout_and_refuse_a_name_that_is_not_plain()
    {
        var layout = StateLayout.Create(StateEngineIds.Postgres, [Module("alpha")]);

        var runtime = StateGrants.Statements(layout, "svc", GrantLevel.Runtime);
        var migrate = StateGrants.Statements(layout, "svc", GrantLevel.Migrate);

        Assert.Contains("GRANT USAGE ON SCHEMA dbdatakit_alpha TO svc;", runtime);
        Assert.Contains("GRANT SELECT ON dbdatakit.modules TO svc;", runtime);
        Assert.DoesNotContain(runtime, s => s.Contains("CREATE"));
        Assert.Contains("GRANT CREATE ON SCHEMA dbdatakit_alpha TO svc;", migrate);
        Assert.DoesNotContain(runtime, s => s.Contains("beta"));
        Assert.Throws<ArgumentException>(() => StateGrants.Statements(layout, "svc; DROP TABLE x", GrantLevel.Runtime));
        Assert.Throws<InvalidOperationException>(() => StateGrants.Statements(StateLayout.Create(StateEngineIds.Sqlite, [Module("alpha")]), "svc"));
    }

    [Theory]
    [MemberData(nameof(ServerEngines))]
    public void A_login_granted_only_its_namespaces_opens_its_modules_and_cannot_read_another(string engine)
    {
        var location = _engines.Create(engine);
        var alpha = Module("alpha");
        var beta = Module("beta");
        var admin = location.Open([alpha, beta], StateScope.Install);
        Run(admin, "INSERT INTO " + admin.Layout!.Table("beta", "item") + " (id, label) VALUES ('b1', 'private to beta');");

        const string password = "Gr@nt_Test_Pw1";
        var login = location.CreateLogin(password);   // dropped with the database
        foreach (var statement in StateGrants.Statements(StateLayout.Create(engine, [alpha]), login, GrantLevel.Runtime))
            location.Scalar(statement);
        var limited = LimitedConnection(location, login, password);

        // the modules it uses open (nothing to apply, so no DDL) and work
        var own = new StateDatabase(engine, limited, StateLayout.Create(engine, [alpha]));
        Run(own, "INSERT INTO " + own.Layout!.Table("alpha", "item") + " (id, label) VALUES ('a1', 'mine');");
        using (var connection = own.OpenConnection())
        {
            using var read = connection.CreateCommand();
            read.CommandText = "SELECT label FROM " + own.Layout.Table("alpha", "item") + ";";
            Assert.Equal("mine", read.ExecuteScalar());
        }

        // another module's tables are refused to it
        var denied = Assert.ThrowsAny<System.Data.Common.DbException>(() => Run(own, "SELECT label FROM " + admin.Layout.Table("beta", "item") + ";"));
        Assert.Contains("permission", denied.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [MemberData(nameof(ServerEngines))]
    public void Applying_a_migration_needs_the_migrate_level_and_the_runtime_level_cannot(string engine)
    {
        var location = _engines.Create(engine);
        var v1 = Module("alpha");
        location.Open([v1], StateScope.Install);
        var v2 = Module("alpha", "CREATE TABLE {table:extra} (id {{key}} PRIMARY KEY);");

        const string password = "Gr@nt_Test_Pw1";
        var runtimeLogin = location.CreateLogin(password);   // dropped with the database
        var migrateLogin = location.CreateLogin(password);
        foreach (var statement in StateGrants.Statements(StateLayout.Create(engine, [v1]), runtimeLogin, GrantLevel.Runtime)) location.Scalar(statement);
        foreach (var statement in StateGrants.Statements(StateLayout.Create(engine, [v1]), migrateLogin, GrantLevel.Migrate)) location.Scalar(statement);

        // the service that runs cannot upgrade the database under itself
        Assert.ThrowsAny<System.Data.Common.DbException>(() => new StateDatabase(engine, LimitedConnection(location, runtimeLogin, password), StateLayout.Create(engine, [v2])));

        // the login that upgrades can, and the runtime login then opens the new version
        var upgraded = new StateDatabase(engine, LimitedConnection(location, migrateLogin, password), StateLayout.Create(engine, [v2]));
        Run(upgraded, "INSERT INTO " + upgraded.Layout!.Table("alpha", "extra") + " (id) VALUES ('e1');");
        foreach (var statement in StateGrants.Statements(StateLayout.Create(engine, [v2]), runtimeLogin, GrantLevel.Runtime)) location.Scalar(statement);
        var running = new StateDatabase(engine, LimitedConnection(location, runtimeLogin, password), StateLayout.Create(engine, [v2]));
        Run(running, "INSERT INTO " + running.Layout!.Table("alpha", "extra") + " (id) VALUES ('e2');");
    }
}
