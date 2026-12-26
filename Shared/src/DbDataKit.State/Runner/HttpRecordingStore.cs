namespace DbDataKit.State;

/// <summary>
/// The <c>http_recordings</c> module of a runner group: the HTTP exchanges a run recorded through a slot, for a run started with recording on, in any channel. One row per run and slot; the
/// recording itself (an <c>http-recording/1</c> file) is a payload the row owns. History: a row goes after the retention age the runs keep, and its payload with it.
/// Design: docs/integrations.md#recordings-of-a-run
/// </summary>
public static class HttpRecordingsModule
{
    public const string Name = "http_recordings";

    /// <summary>How long a recording is kept: <see cref="RetentionRule.StandardDays"/> after it was recorded, unless <c>state.retention</c> names another age.</summary>
    public static RetentionRule Retention { get; } = new("http_recording", "recorded_at");

    /// <summary>The age in days at which <paramref name="settings"/> remove a recording; null or <see cref="RetentionSettings.Forever"/> when they keep it.</summary>
    public static double? KeptDays(RetentionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.DaysFor(Name, Retention);
    }

    public static StateModule Module { get; } = new(
        Name,
        StateScopeKind.Group,
        [
            """
            -- One recording: the run, the slot it was recorded through and the connection the slot was bound to; payload_id is the recording's file (a payload this row owns). entries and size describe it
            -- for the run's page without reading it; stopped says why recording stopped before the run did, null when it kept every exchange.
            CREATE TABLE {table:http_recording} (
                id           {{uuid}} PRIMARY KEY,
                run_id       {{uuid}} NOT NULL,
                slot         {{key}} NOT NULL,
                connection   {{key}} NOT NULL,
                payload_id   {{uuid}} NOT NULL,
                entries      {{int}} NOT NULL,
                size         {{int}} NOT NULL,
                stopped      {{text}} NULL,
                recorded_at  {{time}} NOT NULL
            );
            CREATE UNIQUE INDEX {index:http_recording_by_run} ON {table:http_recording}(run_id, slot);
            """,
        ],
        dependsOn: [PayloadStore.Module],
        retention: [Retention],
        payloadOwners: [new PayloadOwner("http_recording")]);
}

/// <summary>One recording of a run, as kept: <see cref="Payload"/> is its file; <see cref="Stopped"/> says why it stopped before the run did.</summary>
public sealed record HttpRecordingRow(Guid Id, Guid RunId, string Slot, string Connection, Guid Payload, int Entries, long Size, string? Stopped, DateTimeOffset RecordedAt);

/// <summary>The recordings of runs (<see cref="HttpRecordingsModule"/>): <see cref="Save"/> when a recorded connection closes, <see cref="List"/> and <see cref="Read"/> for the run's page.</summary>
public sealed class HttpRecordingStore(StateDatabase database)
{
    private const string Module = HttpRecordingsModule.Name;

    /// <summary>The media type of a recording's payload.</summary>
    public const string MediaType = "application/json";

    /// <summary>
    /// Keeps the recording of <paramref name="slot"/> in run <paramref name="runId"/>, replacing the one kept before (a slot opened twice in a run is recorded as one file, which the caller merged). The file is
    /// written first, then the row; the file it replaced goes last.
    /// </summary>
    public HttpRecordingRow Save(Guid runId, string slot, string connection, byte[] file, int entries, string? stopped)
    {
        ArgumentException.ThrowIfNullOrEmpty(slot);
        ArgumentNullException.ThrowIfNull(file);
        var before = Get(runId, slot);
        var id = before?.Id ?? database.NewId();
        var payloads = new PayloadStore(database);
        Guid payload;
        using (var writer = payloads.OpenWrite(new PayloadOptions(MediaType, Module, id.ToString("D"), Label: $"the recording of slot '{slot}'")))
        {
            writer.Write(file);
            writer.Complete();
            payload = writer.Id;
        }

        var now = database.Time.GetUtcNow();
        database.Retry(() =>
        {
            using var connectionToDb = database.OpenConnection();
            using var cmd = database.Command(Module, connectionToDb, before is null
                ? "INSERT INTO {table:http_recording} (id, run_id, slot, connection, payload_id, entries, size, stopped, recorded_at) VALUES ($id, $run, $slot, $connection, $payload, $entries, $size, $stopped, $at);"
                : "UPDATE {table:http_recording} SET connection = $connection, payload_id = $payload, entries = $entries, size = $size, stopped = $stopped, recorded_at = $at WHERE id = $id;");
            cmd.Bind(database, "id", id).Bind(database, "run", runId).Bind(database, "slot", slot).Bind(database, "connection", connection).Bind(database, "payload", payload)
                .Bind(database, "entries", (long)entries).Bind(database, "size", (long)file.Length).Bind(database, "stopped", stopped, System.Data.DbType.String).Bind(database, "at", now);
            cmd.ExecuteNonQuery();
        });
        if (before is not null) payloads.Delete(before.Payload);
        return new HttpRecordingRow(id, runId, slot, connection, payload, entries, file.Length, stopped, now);
    }

    /// <summary>The recordings of a run, by slot.</summary>
    public IReadOnlyList<HttpRecordingRow> List(Guid runId) => Select("WHERE run_id = $run ORDER BY slot;", cmd => cmd.Bind(database, "run", runId));

    public HttpRecordingRow? Get(Guid runId, string slot) =>
        Select("WHERE run_id = $run AND slot = $slot;", cmd => cmd.Bind(database, "run", runId).Bind(database, "slot", slot)).FirstOrDefault();

    /// <summary>The file of a recording, or null when the run has none for the slot (the retention may have removed it).</summary>
    public byte[]? Read(Guid runId, string slot)
    {
        if (Get(runId, slot) is not { } row) return null;
        try
        {
            using var reader = new PayloadStore(database).OpenRead(row.Payload);
            using var bytes = new MemoryStream();
            reader.CopyTo(bytes);
            return bytes.ToArray();
        }
        catch (FileNotFoundException)
        {
            // recovery: the retention removed the payload between the row's read and the file's; the run has no recording now
            return null;
        }
    }

    private List<HttpRecordingRow> Select(string where, Action<System.Data.Common.DbCommand> bind) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var cmd = database.Command(Module, connection, "SELECT id, run_id, slot, connection, payload_id, entries, size, stopped, recorded_at FROM {table:http_recording} " + where);
            bind(cmd);
            using var reader = cmd.ExecuteReader();
            var rows = new List<HttpRecordingRow>();
            while (reader.Read())
                rows.Add(new HttpRecordingRow(reader.Uuid(0), reader.Uuid(1), reader.GetString(2), reader.GetString(3), reader.Uuid(4), (int)reader.Int64(5), reader.Int64(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7), reader.Time(8)));
            return rows;
        });
}
