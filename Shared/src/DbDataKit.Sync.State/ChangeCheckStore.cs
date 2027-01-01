namespace DbDataKit.Sync.State;

/// <summary>One counter fetch the scheduler's polling gate made, as it was recorded.</summary>
/// <param name="Value">
/// Null when the source answered with no position at all — <c>fn_cdc_get_max_lsn()</c> before the
/// capture job has ever run. Distinct from there being no row, which means the gate never asked or
/// could not.
/// </param>
/// <param name="SourceTimeUtc">
/// When the source says the position in <paramref name="Value"/> was committed — via
/// <c>sys.fn_cdc_map_lsn_to_time</c> for a CDC row and <c>sys.dm_tran_commit_table</c> for a Change
/// Tracking one, both captured on the gate's own round-trip.
/// <para>
/// Null when there is no position to map, when the engine will not place the one there is, and on
/// any Change Tracking row written before the commit-time column existed.
/// </para>
/// </param>
public sealed record ChangeCheck(
    string ConnectionName,
    string SourceDatabase,
    string SourceKind,
    string? Value,
    DateTimeOffset CheckedAtUtc,
    DateTimeOffset? SourceTimeUtc = null);

/// <summary>
/// The append-only history of the scheduler's change-counter fetches.
/// <para>
/// **Written, never read back by the gate that writes it.** The gate decides whether to dispatch a
/// mapping by comparing the value it just fetched against that mapping's own row in
/// <see cref="ChangeWatermarkStore"/>, not against anything stored here. That distinction is what
/// keeps the gate correct: a "last value the gate saw" cache would skip a mapping that is
/// mid-drain of a real backlog under a row cap, because the source counter genuinely does not move
/// between those passes when nothing new is being written. A mapping's own watermark is the only
/// thing that can tell "caught up" from "still catching up".
/// </para>
/// <para>
/// What this table is for is the question the gate makes harder to answer by existing: the scheduler
/// now suppresses work, so "the source was quiet" and "we stopped looking" need to be
/// distinguishable after the fact. One row per fetch, with its timestamp, is that record.
/// </para>
/// </summary>
public sealed class ChangeCheckStore(StateDatabase database)
{
    /// <summary>
    /// Records one fetch. Called once per <c>(ConnectionName, SourceDatabase, SourceKind)</c> group
    /// per tick, however many mappings share that group — the row describes the source round-trip,
    /// not the mappings that benefited from it.
    /// </summary>
    /// <param name="sourceTimeUtc">The source's own time for <paramref name="value"/>, captured on
    /// the same tick that fetched it, for both CDC and Change Tracking.</param>
    public void Record(
        string connectionName,
        string sourceDatabase,
        string sourceKind,
        string? value,
        DateTimeOffset? sourceTimeUtc = null) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, """
                INSERT INTO {table:change_check} (connection_name, source_database, source_kind, value_text, checked_at, source_at)
                VALUES ($connection, $database, $kind, $value, $now, $source_time);
                """);
            cmd.Bind(database, "connection", connectionName);
            cmd.Bind(database, "database", sourceDatabase);
            cmd.Bind(database, "kind", sourceKind);
            cmd.Bind(database, "value", value, System.Data.DbType.String);
            cmd.Bind(database, "now", database.Time.GetUtcNow());
            cmd.Bind(database, "source_time", sourceTimeUtc, sourceTimeUtc is null ? System.Data.DbType.DateTimeOffset : null);
            cmd.ExecuteNonQuery();
        });

    /// <summary>
    /// Deletes checks older than <paramref name="maxAge"/>. Null keeps every check forever, matching
    /// how <c>RunRetentionDays</c> reads a configured 0.
    /// <para>
    /// Age is the only criterion. <c>PruneRuns</c>' second cap is per mapping, and this table is not
    /// mapping-scoped — a group is shared by however many mappings poll through it — so there is no
    /// per-something count that would mean the same thing here.
    /// </para>
    /// </summary>
    public int PruneChecks(TimeSpan? maxAge) =>
        database.Retry(() =>
        {
            if (maxAge is null)
                return 0;

            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection,
                "DELETE FROM {table:change_check} WHERE checked_at < $cutoff;");
            cmd.Bind(database, "cutoff", database.Time.GetUtcNow().Subtract(maxAge.Value));
            return cmd.ExecuteNonQuery();
        });

    /// <summary>
    /// Every recorded check, most recent first. The whole table, because nothing in the product pages
    /// through it; a status view that wants the latest value per group would want its own query and
    /// its own index rather than this one filtered in memory.
    /// </summary>
    public IReadOnlyList<ChangeCheck> ListChecks() =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, $$"""
                SELECT {{Columns}}
                FROM {table:change_check}
                ORDER BY checked_at DESC, id DESC;
                """);

            var checks = new List<ChangeCheck>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                checks.Add(Read(reader));

            return (IReadOnlyList<ChangeCheck>)checks;
        });

    private const string Module = SyncStateModule.Name;

    private const string Columns = "connection_name, source_database, source_kind, value_text, checked_at, source_at";

    private static ChangeCheck Read(System.Data.Common.DbDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        reader.Time(4),
        reader.NullableTime(5));
}
