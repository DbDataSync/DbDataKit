using System.Data.Common;
using System.Reflection;
using DbDataKit.Testing.State;

namespace DbDataKit.State.Tests;

/// <summary>
/// How the migrator sends a migration to the engine: a new database is made in one transaction, a migration's statements go as batches where the engine takes them
/// (<see cref="StateDialect.MigrationBatches"/>), and what that makes is the schema the statements make one at a time.
/// </summary>
public sealed class StateMigratorBatchTests : IDisposable
{
    private readonly TestStateDatabases _engines = new();

    public void Dispose() => _engines.Dispose();

    /// <summary>Every module the state library defines, without those that need an engine feature (the vector index) and the modules that depend on them.</summary>
    private static StateModule[] LibraryModules()
    {
        var found = typeof(StateDatabase).Assembly.GetTypes()
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.FieldType == typeof(StateModule)).Select(f => (StateModule?)f.GetValue(null))
                .Concat(t.GetProperties(BindingFlags.Public | BindingFlags.Static).Where(p => p.PropertyType == typeof(StateModule) && p.GetIndexParameters().Length == 0).Select(p => (StateModule?)p.GetValue(null))))
            .OfType<StateModule>()
            .DistinctBy(m => m.Name)
            .ToList();
        return [.. found.Where(m => !NeedsFeature(m))];

        static bool NeedsFeature(StateModule module) => module.RequiresFeatures.Count > 0 || module.DependsOn.Any(NeedsFeature);
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void Every_module_of_the_library_makes_the_schema_and_the_registry_that_its_statements_make_one_at_a_time(string engine)
    {
        var modules = LibraryModules();
        Assert.True(modules.Length > 10, $"only {modules.Length} modules found");

        // the migrator: one transaction for the new database, the statements in batches
        var migrated = _engines.Create(engine);
        var database = migrated.Open(modules, StateScope.Standalone);

        // the reference: the import path, which runs each statement of each migration on its own
        var reference = _engines.Create(engine);
        var layout = StateLayout.Create(reference.EngineId, modules, StateScope.Standalone);
        var target = reference.IsServer
            ? StateDatabase.OpenForImport(reference.EngineId, reference.RealConnection, layout)
            : StateDatabase.OpenSqliteForImport(reference.RealConnection, layout);
        using (var connection = target.OpenConnection())
        {
            StateMigrator.PrepareForImport(connection, target, layout);
            foreach (var ns in layout.Namespaces)
            {
                using var transaction = target.Dialect.BeginMigrationTransaction(connection);
                StateMigrator.ApplyModuleTo(connection, target, layout, ns, ns.Module.Version, transaction, "reference");
                transaction.Commit();
            }
        }

        var catalog = Catalog(migrated);
        Assert.True(catalog.Count > 200, $"the catalog has {catalog.Count} lines");
        Assert.Equal(Catalog(reference), catalog);
        Assert.Equal(Registry(target), Registry(database));
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void A_migration_that_uses_a_column_it_adds_and_makes_a_view_applies_on_every_engine(string engine)
    {
        var location = _engines.Create(engine);
        StateModule Module(params string[] more) => new("things", StateScopeKind.Install,
            ["CREATE TABLE {table:thing} (id {{key}} PRIMARY KEY, label {{text}} NULL);", "INSERT INTO {table:thing} (id, label) VALUES ('a', 'first');", .. more]);
        location.Open([Module()], StateScope.Install);

        var database = location.Open([Module(
            "ALTER TABLE {table:thing} ADD kind {{key}} NULL; UPDATE {table:thing} SET kind = 'plain' WHERE kind IS NULL; CREATE INDEX {index:thing_by_kind} ON {table:thing}(kind); " +
            "CREATE VIEW {table:plain_thing} AS SELECT id, label FROM {table:thing} WHERE kind = 'plain'; INSERT INTO {table:thing} (id, label, kind) VALUES ('b', 'second', 'odd');")], StateScope.Install);

        using var connection = database.OpenConnection();
        using var command = database.Command(connection, "SELECT COUNT(*) FROM {table:things.plain_thing}");
        Assert.Equal(1L, Convert.ToInt64(command.ExecuteScalar()));
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void A_failing_statement_fails_with_its_own_message_and_a_new_database_keeps_nothing(string engine)
    {
        var location = _engines.Create(engine);
        var broken = new StateModule("things", StateScopeKind.Install,
            ["CREATE TABLE {table:thing} (id {{key}} PRIMARY KEY);", "CREATE TABLE {table:other} (id {{key}} PRIMARY KEY); INSERT INTO {table:missing_table} (id) VALUES ('x');"]);

        var failure = Assert.ThrowsAny<DbException>(() => location.Open([broken], StateScope.Install));
        Assert.Contains("missing_table", failure.Message, StringComparison.OrdinalIgnoreCase);

        // nothing of the new database: no registry, no table of the first migration
        var layout = StateLayout.Create(location.EngineId, [broken], StateScope.Install);
        using var connection = location.OpenConnection();
        var dialect = StateDialect.For(location.EngineId);
        Assert.False(dialect.TableExists(connection, layout.Registry));
        Assert.False(dialect.TableExists(connection, layout.Render("{table:thing}", "things")));
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void A_failing_migration_on_a_database_in_use_keeps_the_versions_before_it_and_nothing_of_itself(string engine)
    {
        var location = _engines.Create(engine);
        StateModule Module(params string[] more) => new("things", StateScopeKind.Install, ["CREATE TABLE {table:thing} (id {{key}} PRIMARY KEY);", .. more]);
        var first = location.Open([Module()], StateScope.Install);
        var failing = Module("CREATE TABLE {table:second} (id {{key}} PRIMARY KEY); INSERT INTO {table:missing_table} (id) VALUES ('x');");

        Assert.ThrowsAny<DbException>(() => location.Open([failing], StateScope.Install));

        Assert.Equal(1, Registry(first).Single().Version);
        using var connection = location.OpenConnection();
        Assert.False(first.Dialect.TableExists(connection, StateLayout.Create(location.EngineId, [failing], StateScope.Install).Render("{table:second}", "things")));
    }

    [Fact]
    public void SQL_Server_ends_a_batch_after_an_alter_table_and_runs_a_view_or_a_schema_alone_and_PostgreSQL_sends_one_batch()
    {
        string[] statements =
        [
            "CREATE TABLE a (id INT)",
            "-- a column for the view\nALTER TABLE a ADD b INT",
            "UPDATE a SET b = 1",
            "create or alter view v AS SELECT b FROM a",
            "CREATE INDEX a_by_b ON a(b)",
        ];

        Assert.Equal(
            ["CREATE TABLE a (id INT)\n;\n-- a column for the view\nALTER TABLE a ADD b INT", "UPDATE a SET b = 1", "create or alter view v AS SELECT b FROM a", "CREATE INDEX a_by_b ON a(b)"],
            new MsSqlStateDialect(NoProvider).MigrationBatches(statements));
        Assert.Equal([string.Join("\n;\n", statements)], new PostgresStateDialect(NoProvider).MigrationBatches(statements));
        Assert.Equal(statements, StateDialect.For(StateEngineIds.Sqlite).MigrationBatches(statements));
    }

    // Built here rather than taken from the registry: the registry holds SQL Server and PostgreSQL only after a
    // database of theirs was opened in this process, and this test opens none.
    private static System.Data.Common.DbProviderFactory NoProvider(string engine) =>
        throw new InvalidOperationException("no provider in this test");

    private static List<(string Module, string Scope, string Schema, string Prefix, int Version, string Checksum)> Registry(StateDatabase database)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT module, scope, schema_name, prefix, version, checksum FROM {database.Layout.Registry} ORDER BY module, scope";
        using var reader = command.ExecuteReader();
        var rows = new List<(string, string, string, string, int, string)>();
        while (reader.Read()) rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.Int32(4), reader.GetString(5)));
        return rows;
    }

    /// <summary>The database's tables, columns, indexes, constraints and views as lines of text, sorted; the names the engine makes up for unnamed constraints are left out.</summary>
    private static List<string> Catalog(TestStateDatabase location)
    {
        // each query's columns are joined here, not in SQL: SQL Server's catalog names and the database's own text have different collations
        string[] queries = location.EngineId switch
        {
            StateEngineIds.SqlServer =>
            [
                """
                SELECT s.name, t.name, c.name, ty.name, c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity, d.definition, c.collation_name
                FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id JOIN sys.schemas s ON s.schema_id = t.schema_id JOIN sys.types ty ON ty.user_type_id = c.user_type_id
                LEFT JOIN sys.default_constraints d ON d.object_id = c.default_object_id
                """,
                """
                SELECT s.name, t.name, 'index', CASE WHEN k.is_system_named = 1 THEN NULL ELSE i.name END, i.type_desc, i.is_unique, i.is_primary_key, i.filter_definition,
                    (SELECT STRING_AGG(col.name + CASE WHEN ic.is_descending_key = 1 THEN ' desc' ELSE '' END + CASE WHEN ic.is_included_column = 1 THEN ' include' ELSE '' END, ',')
                        WITHIN GROUP (ORDER BY ic.is_included_column, ic.key_ordinal, col.name)
                     FROM sys.index_columns ic JOIN sys.columns col ON col.object_id = ic.object_id AND col.column_id = ic.column_id WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id)
                FROM sys.indexes i JOIN sys.tables t ON t.object_id = i.object_id JOIN sys.schemas s ON s.schema_id = t.schema_id
                LEFT JOIN sys.key_constraints k ON k.parent_object_id = i.object_id AND k.unique_index_id = i.index_id
                WHERE i.type > 0
                """,
                """
                SELECT s.name, t.name, 'foreign key', CASE WHEN f.is_system_named = 1 THEN NULL ELSE f.name END, OBJECT_SCHEMA_NAME(f.referenced_object_id), OBJECT_NAME(f.referenced_object_id),
                    f.delete_referential_action_desc,
                    (SELECT STRING_AGG(COL_NAME(fc.parent_object_id, fc.parent_column_id) + '>' + COL_NAME(fc.referenced_object_id, fc.referenced_column_id), ',') WITHIN GROUP (ORDER BY fc.constraint_column_id)
                     FROM sys.foreign_key_columns fc WHERE fc.constraint_object_id = f.object_id)
                FROM sys.foreign_keys f JOIN sys.tables t ON t.object_id = f.parent_object_id JOIN sys.schemas s ON s.schema_id = t.schema_id
                """,
                """
                SELECT s.name, t.name, 'check', CASE WHEN ck.is_system_named = 1 THEN NULL ELSE ck.name END, ck.definition
                FROM sys.check_constraints ck JOIN sys.tables t ON t.object_id = ck.parent_object_id JOIN sys.schemas s ON s.schema_id = t.schema_id
                """,
                "SELECT s.name, v.name, 'view', OBJECT_DEFINITION(v.object_id) FROM sys.views v JOIN sys.schemas s ON s.schema_id = v.schema_id",
            ],
            StateEngineIds.Postgres =>
            [
                """
                SELECT table_schema, table_name, column_name, data_type, character_maximum_length, numeric_precision, is_nullable, column_default, is_identity
                FROM information_schema.columns WHERE table_schema NOT IN ('pg_catalog', 'information_schema')
                """,
                "SELECT schemaname, indexdef FROM pg_indexes WHERE schemaname NOT IN ('pg_catalog', 'information_schema')",
                """
                SELECT n.nspname, cl.relname, 'constraint', con.conname, pg_get_constraintdef(con.oid)
                FROM pg_constraint con JOIN pg_class cl ON cl.oid = con.conrelid JOIN pg_namespace n ON n.oid = cl.relnamespace
                WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
                """,
                "SELECT schemaname, viewname, 'view', definition FROM pg_views WHERE schemaname NOT IN ('pg_catalog', 'information_schema')",
            ],
            _ => ["SELECT type, name, tbl_name, sql FROM sqlite_master WHERE name NOT LIKE 'sqlite_%'"],
        };
        var lines = new List<string>();
        using var connection = location.OpenConnection();
        foreach (var query in queries)
        {
            using var command = connection.CreateCommand();
            command.CommandText = query;
            using var reader = command.ExecuteReader();
            while (reader.Read())
                lines.Add(string.Join(" | ", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "(none)" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
        }

        lines.Sort(StringComparer.Ordinal);
        return lines;
    }
}
