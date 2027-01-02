using System.Data.Common;
using System.Security.Cryptography;
using System.Text;

namespace DbDataKit.State;

/// <summary>
/// Applies a layout's modules to a database and records each one's version in the registry <c>dbdatakit_modules</c> (plan 29 sections 3.1 and 3.2). A module's missing
/// migrations are applied in layout order (a module after its dependencies), each migration in one transaction with the registry row that says it was applied, under a lock that
/// keeps two services starting on one database from both doing it.
/// <para>
/// It refuses, with a message naming the database, the module and what differs: a database made by the old structure (one schema version for the whole database; never converted),
/// a module whose version is newer than this service knows, a module whose shipped migrations were edited since they were applied (the registry keeps their checksum), and a
/// namespace whose schema or prefix is not what it was created with.
/// </para>
/// <para>
/// A database with no registry yet (a new one) is made in one transaction, with each module's registry row written once, at its version: nothing of it is kept when a step fails, and
/// a runner or a test that starts on a new database does not pay a commit and a registry write for every migration. On SQL Server and PostgreSQL a migration's statements go to the
/// engine as one batch; when the batch fails they run again one at a time from a savepoint, so a statement that must stand alone (a <c>CREATE VIEW</c> on SQL Server, a column used
/// in the same migration that adds it) still runs, and a real failure names its own statement as before.
/// </para>
/// </summary>
internal static class StateMigrator
{
    public static void Apply(DbConnection connection, StateDatabase database, StateLayout layout, string appliedBy)
    {
        var dialect = database.Dialect;

        if (InSync(connection, database, layout)) return;

        using var lockHandle = dialect.AcquireMigrationLock(connection);
        using var whole = dialect.MigratesInOneTransaction ? dialect.BeginMigrationTransaction(connection) : null;

        var registryExists = dialect.TableExists(connection, layout.Registry);
        if (!registryExists)
        {
            if (dialect.FindLegacySchemaVersion(connection) is { } marker)
                throw new InvalidOperationException(
                    $"The state database {Describe(connection)} was made by the structure that keeps one schema version for the whole database ({marker}). " +
                    "The suite's state databases are now built from modules, each versioned on its own, and an old database is not converted: " +
                    "point the service at a new, empty database (or a new file) and set it up again.");

        }

        // What the modules that still have something to apply need from the engine (U01): checked before any schema, table or registry row is made, so a refusal leaves the database as it was found.
        var rows = registryExists ? Read(connection, whole, layout) : [];
        RequireFeatures(connection, layout, rows);
        RefuseIncompatibleInstances(connection, whole, layout, rows, database.Time.GetUtcNow());

        // A new database is made in one transaction (begun after the checks above, whose commands carry none): nothing of it to keep if a step fails.
        using var fresh = whole is null && !registryExists ? dialect.BeginMigrationTransaction(connection) : null;
        var single = whole ?? fresh;

        // Whenever something is applied, not only the first time: a second group's namespace is a new schema in a database that already has its registry.
        // After the legacy check, so a database that is refused is left as it was found.
        foreach (var schema in layout.Schemas)
            Execute(connection, single, dialect.CreateSchema(schema));
        if (!registryExists)
            Execute(connection, single, StateTemplates.Render(RegistryTemplate(layout), dialect));

        foreach (var ns in layout.Namespaces)
        {
            var module = ns.Module;
            var scope = ScopeOf(ns);
            rows.TryGetValue((module.Name, scope), out var row);

            if (row is not null)
            {
                if (row.Version > module.Version)
                    throw new InvalidOperationException(
                        $"The state database {Describe(connection)} has the module '{ns.Key}' at version {row.Version}, written by {row.AppliedBy}, but this service only knows version {module.Version}. " +
                        "Upgrade this service; a module is never taken back to an older version.");

                if (!string.Equals(row.SchemaName, ns.Placement, StringComparison.OrdinalIgnoreCase) || !string.Equals(row.Prefix, ns.Prefix, StringComparison.Ordinal))
                    throw new InvalidOperationException(
                        $"The module '{ns.Key}' in the state database {Describe(connection)} was created at '{row.SchemaName}' with prefix '{row.Prefix}', and the settings now say '{ns.Placement}' and prefix '{ns.Prefix}'. " +
                        $"Put the settings back (state.namespaces.{module.Name}), or move the tables yourself and update the registry.");

                if (Checksum(module, row.Version) != row.Checksum)
                    throw new InvalidOperationException(
                        $"The first {row.Version} migrations of the module '{ns.Key}' are not the ones the state database {Describe(connection)} applied: a migration that shipped was edited. " +
                        "Never change a migration that has shipped; append a new one.");
            }

            var from = row?.Version ?? 0;
            for (var i = from; i < module.Version; i++)
            {
                var statements = StateTemplates.SplitStatements(StateTemplates.Render(layout.Render(module.Migrations[i], module.Name), dialect));
                var version = i + 1;
                InTransaction(connection, dialect, single, transaction =>
                {
                    ExecuteMigration(connection, dialect, transaction, statements);
                    // in one transaction for the whole run, the row is written once, at the module's version, after its last migration
                    if (single is null || version == module.Version)
                        Record(connection, database, transaction, layout, ns, scope, version, Checksum(module, version), appliedBy);
                });
            }

            // a clean break applied to what the database already held: the service says so (a new database holds nothing to lose)
            foreach (var at in module.Breaks.Where(b => row is not null && b.Version > from && b.Version <= module.Version))
                database.AddNotice($"The state database {Describe(connection)} had the module '{ns.Key}' at version {from}, written by {row!.AppliedBy}; version {at.Version} does not convert it. {at.Notice}");

            if (row is null && module.Version == 0)
                InTransaction(connection, dialect, single, transaction => Record(connection, database, transaction, layout, ns, scope, 0, Checksum(module, 0), appliedBy));
        }

        single?.Commit();
    }

    /// <summary>
    /// The migration guard (plan 29b U02): before a module is migrated, the live instances of the group are asked (<see cref="StateLayout.GroupInstances"/>), under the migration lock, so an instance that starts later
    /// cannot slip in between the check and the change (it finds the newer version and refuses itself). An instance works with the new schema when its module version is at least the new version minus the
    /// module's <see cref="StateModule.CompatibleWithPrevious"/>; an instance whose row records no versions is taken to run the version the database is at. An instance that is not live never blocks.
    /// </summary>
    private static void RefuseIncompatibleInstances(DbConnection connection, DbTransaction? transaction, StateLayout layout, IReadOnlyDictionary<(string Module, string Scope), Row> rows, DateTimeOffset now)
    {
        if (layout.GroupInstances is not { } source) return;
        var pending = layout.Namespaces.Where(ns => rows.TryGetValue((ns.Module.Name, ScopeOf(ns)), out var r) && r.Version < ns.Module.Version).ToList();
        if (pending.Count == 0) return;
        var live = source.Live(new GroupInstanceContext(connection, transaction, layout, now, module =>
            layout.Namespaces.Where(n => n.Module.Name == module).Select(n => rows.TryGetValue((module, ScopeOf(n)), out var r) ? (int?)r.Version : null).FirstOrDefault()));
        foreach (var ns in pending)
        {
            var module = ns.Module;
            var from = rows[(module.Name, ScopeOf(ns))].Version;
            var oldest = module.Version - module.CompatibleWithPrevious;
            foreach (var instance in live)
            {
                int version;
                if (instance.ModuleVersions is null) version = from;
                else if (!instance.ModuleVersions.TryGetValue(module.Name, out version)) continue;
                if (version >= oldest) continue;
                throw new MigrationRefusedException(
                    $"The module '{ns.Key}' is not migrated from version {from} to {module.Version}: the instance {instance.Id}" +
                    $"{(instance.Host is null ? "" : $" on {instance.Host}")}{(instance.ProcessId is { } pid ? $" (process {pid})" : "")}" +
                    $"{(instance.SoftwareVersion is null ? "" : $", software {instance.SoftwareVersion}")}, is live and runs {module.Name} version {version}{(instance.ModuleVersions is null ? " (its row records no versions, so the version the database is at is assumed)" : "")}. " +
                    $"This service works with {module.Name} version {oldest} and later of its instances only (CompatibleWithPrevious = {module.CompatibleWithPrevious}). " +
                    "Stop that instance, or finish the rolling upgrade in the order the plan gives (plan 24): start new instances only after the old ones are stopped, unless the module declares the previous version compatible.",
                    instance, module.Name, from, module.Version);
            }
        }
    }

    /// <summary>
    /// Refuses, naming the module, the feature and the fix, a module that has migrations to apply and needs an engine feature the connected engine lacks (<see cref="StateModule.RequiresFeatures"/>). Runs before any DDL of the
    /// run. A module that is already at its version is not asked again: it works, and a start must not fail for what it already has.
    /// </summary>
    private static void RequireFeatures(DbConnection connection, StateLayout layout, IReadOnlyDictionary<(string Module, string Scope), Row> rows)
    {
        EngineFeatureReport? report = null;
        foreach (var ns in layout.Namespaces)
        {
            if (ns.Module.RequiresFeatures.Count == 0) continue;
            if (rows.TryGetValue((ns.Module.Name, ScopeOf(ns)), out var row) && row.Version >= ns.Module.Version) continue;
            report ??= layout.FeatureProbe.Detect(connection, layout.Engine);
            foreach (var feature in ns.Module.RequiresFeatures)
            {
                if (!report.Has(feature))
                    throw new InvalidOperationException(EngineFeatures.Refusal(ns.Module, feature, layout.Engine, EngineFeatures.EngineName(layout.Engine, report.Version)));
                if (report.Status(feature) == FeatureStatus.Creatable && report.CreateExtensionProblem is { } problem)
                    throw new InvalidOperationException($"The module '{ns.Module.Name}' needs the engine feature '{EngineFeatures.Name(feature)}', and the login cannot turn it on: {problem}; nothing of the module was created.");
            }
        }
    }

    /// <summary>The feature check of the import path (plan 29b U01): every one of <paramref name="modules"/> is about to be created, so none is skipped as already applied.</summary>
    internal static void RequireFeatures(DbConnection connection, StateLayout layout, IEnumerable<StateModule> modules)
    {
        EngineFeatureReport? report = null;
        foreach (var module in modules)
        {
            if (module.RequiresFeatures.Count == 0) continue;
            report ??= layout.FeatureProbe.Detect(connection, layout.Engine);
            foreach (var feature in module.RequiresFeatures)
            {
                if (!report.Has(feature))
                    throw new InvalidOperationException(EngineFeatures.Refusal(module, feature, layout.Engine, EngineFeatures.EngineName(layout.Engine, report.Version)));
                if (report.Status(feature) == FeatureStatus.Creatable && report.CreateExtensionProblem is { } problem)
                    throw new InvalidOperationException($"The module '{module.Name}' needs the engine feature '{EngineFeatures.Name(feature)}', and the login cannot turn it on: {problem}; nothing of the module was created.");
            }
        }
    }

    /// <summary>
    /// For the snapshot importer: creates the schemas of the layout and the registry (when missing), under no transaction of the caller's. The same statements <see cref="Apply"/> runs first.
    /// </summary>
    internal static void PrepareForImport(DbConnection connection, StateDatabase database, StateLayout layout)
    {
        var dialect = database.Dialect;
        var registryExists = dialect.TableExists(connection, layout.Registry);   // before the transaction: SQL Server refuses a command outside one that is pending
        using var transaction = dialect.BeginMigrationTransaction(connection);
        foreach (var schema in layout.Schemas)
            Execute(connection, transaction, dialect.CreateSchema(schema));
        if (!registryExists)
            Execute(connection, transaction, StateTemplates.Render(RegistryTemplate(layout), dialect));
        transaction.Commit();
    }

    /// <summary>
    /// For the snapshot importer: applies the first <paramref name="version"/> migrations of one module (not all of them) inside the caller's transaction and records that version and its checksum in
    /// the registry. A module at its own version is what <see cref="Apply"/> produces; an older one is brought up by <see cref="Apply"/> afterwards.
    /// </summary>
    internal static void ApplyModuleTo(DbConnection connection, StateDatabase database, StateLayout layout, StateNamespace ns, int version, DbTransaction transaction, string appliedBy)
    {
        var module = ns.Module;
        ArgumentOutOfRangeException.ThrowIfGreaterThan(version, module.Version);
        var dialect = database.Dialect;
        for (var i = 0; i < version; i++)
        {
            foreach (var statement in StateTemplates.SplitStatements(StateTemplates.Render(layout.Render(module.Migrations[i], module.Name), dialect)))
                Execute(connection, transaction, statement);
        }

        Record(connection, database, transaction, layout, ns, ScopeOf(ns), version, Checksum(module, version), appliedBy);
    }

    /// <summary>The module names (with their scope) recorded in the registry, or none when there is no registry.</summary>
    internal static IReadOnlyList<(string Module, string Scope, int Version)> RegisteredModules(DbConnection connection, StateDatabase database, StateLayout layout)
    {
        if (!database.Dialect.TableExists(connection, layout.Registry)) return [];
        return [.. Read(connection, null, layout).Select(r => (r.Key.Module, r.Key.Scope, r.Value.Version))];
    }

    /// <summary>True when the registry exists and every module of the layout is recorded at its current version, with the names it was made with: nothing to apply.</summary>
    private static bool InSync(DbConnection connection, StateDatabase database, StateLayout layout)
    {
        if (!database.Dialect.TableExists(connection, layout.Registry)) return false;
        var rows = Read(connection, null, layout);
        return layout.Namespaces.All(ns => rows.TryGetValue((ns.Module.Name, ScopeOf(ns)), out var row)
            && row.Version == ns.Module.Version
            && row.Checksum == Checksum(ns.Module, row.Version)
            && string.Equals(row.SchemaName, ns.Placement, StringComparison.OrdinalIgnoreCase)
            && row.Prefix == ns.Prefix);
    }

    private static string RegistryTemplate(StateLayout layout) => $$$"""
        CREATE TABLE {{{layout.Registry}}} (
            module       {{key}} NOT NULL,
            scope        {{key}} NOT NULL,
            schema_name  {{key}} NOT NULL,
            prefix       {{key}} NOT NULL,
            version      {{int}} NOT NULL,
            checksum     {{key}} NOT NULL,
            applied_at   {{time}} NOT NULL,
            applied_by   {{key}} NOT NULL,
            PRIMARY KEY (module, scope)
        );
        """;

    private sealed record Row(string SchemaName, string Prefix, int Version, string Checksum, string AppliedBy);

    private static Dictionary<(string Module, string Scope), Row> Read(DbConnection connection, DbTransaction? transaction, StateLayout layout)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = $"SELECT module, scope, schema_name, prefix, version, checksum, applied_by FROM {layout.Registry};";
        using var reader = cmd.ExecuteReader();
        var rows = new Dictionary<(string, string), Row>();
        while (reader.Read())
            rows[(reader.GetString(0), reader.GetString(1))] = new Row(reader.GetString(2), reader.GetString(3), reader.Int32(4), reader.GetString(5), reader.GetString(6));
        return rows;
    }

    private static void Record(DbConnection connection, StateDatabase database, DbTransaction transaction, StateLayout layout, StateNamespace ns, string scope, int version, string checksum, string appliedBy)
    {
        var sql = database.Dialect.Upsert(
            layout.Registry,
            "module, scope, schema_name, prefix, version, checksum, applied_at, applied_by",
            "$module, $scope, $schema_name, $prefix, $version, $checksum, $applied_at, $applied_by",
            "module, scope",
            "schema_name = EXCLUDED.schema_name, prefix = EXCLUDED.prefix, version = EXCLUDED.version, checksum = EXCLUDED.checksum, applied_at = EXCLUDED.applied_at, applied_by = EXCLUDED.applied_by");
        using var cmd = database.Command(connection, transaction, sql);
        cmd.Bind(database, "module", ns.Module.Name)
            .Bind(database, "scope", scope)
            .Bind(database, "schema_name", ns.Placement)
            .Bind(database, "prefix", ns.Prefix)
            .Bind(database, "version", (long)version)
            .Bind(database, "checksum", checksum)
            .Bind(database, "applied_at", database.Time.GetUtcNow())
            .Bind(database, "applied_by", appliedBy);
        cmd.ExecuteNonQuery();
    }

    private static string ScopeOf(StateNamespace ns) => ns.ScopeName ?? "install";

    /// <summary>The hash of the migrations 0 to <paramref name="version"/> as written (before any name is rendered), so the same module hashes the same in every namespace and on every engine.</summary>
    internal static string Checksum(StateModule module, int version)
    {
        using var sha = SHA256.Create();
        foreach (var migration in module.Migrations.Take(version))
        {
            sha.TransformBlock(Encoding.UTF8.GetBytes(migration.ReplaceLineEndings("\n")), 0, Encoding.UTF8.GetByteCount(migration.ReplaceLineEndings("\n")), null, 0);
            sha.TransformBlock([0], 0, 1, null, 0);
        }
        sha.TransformFinalBlock([], 0, 0);
        return Convert.ToHexStringLower(sha.Hash!);
    }

    private static void InTransaction(DbConnection connection, StateDialect dialect, DbTransaction? whole, Action<DbTransaction> work)
    {
        if (whole is not null)
        {
            work(whole);
            return;
        }

        using var transaction = dialect.BeginMigrationTransaction(connection);
        work(transaction);
        transaction.Commit();
    }

    private const string BatchSavepoint = "dbdatakit_migration_batch";

    /// <summary>
    /// Runs one migration's statements in the commands the dialect makes of them (<see cref="StateDialect.MigrationBatches"/>). When a command that holds several statements fails, the
    /// transaction goes back to the savepoint set before the migration and the statements run one at a time, so the migration still applies where the engine refused only the batch,
    /// and a statement that fails on its own fails with its own message.
    /// </summary>
    private static void ExecuteMigration(DbConnection connection, StateDialect dialect, DbTransaction transaction, IReadOnlyList<string> statements)
    {
        var batches = dialect.MigrationBatches(statements);
        if (batches.Count < statements.Count)
        {
            transaction.Save(BatchSavepoint);
            try
            {
                foreach (var batch in batches) Execute(connection, transaction, batch);
                return;
            }
            catch (DbException batchFailure)
            {
                try
                {
                    transaction.Rollback(BatchSavepoint);
                }
                catch (Exception rollbackFailure) when (rollbackFailure is DbException or InvalidOperationException)
                {
                    throw new InvalidOperationException(
                        $"A migration's statements failed as a batch ({batchFailure.Message}), and the transaction could not be taken back to before them ({rollbackFailure.Message}); nothing of the migration is kept.",
                        new AggregateException(batchFailure, rollbackFailure));
                }
            }
        }

        foreach (var statement in statements) Execute(connection, transaction, statement);
    }

    private static void Execute(DbConnection connection, DbTransaction? transaction, string? sql)
    {
        if (sql is null) return;
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static string Describe(DbConnection connection) =>
        connection.GetType().Name.Contains("Sqlite", StringComparison.Ordinal) ? $"'{connection.DataSource}'" : $"'{connection.Database}' on '{connection.DataSource}'";
}
