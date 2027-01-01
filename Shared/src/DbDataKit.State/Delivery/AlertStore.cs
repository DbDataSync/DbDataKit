using System.Data.Common;

namespace DbDataKit.State;

/// <summary>What was last sent for one source to one recipient.</summary>
public sealed record AlertStateRow(string Source, string Recipient, string Kind, string Status, DateTimeOffset LastSentAt, string? LastMessage, long Version, string? Severity = null)
{
    public const string Failing = "failing";
    public const string Ok = "ok";

    /// <summary>The recipient name of a channel's own address (a webhook has no per-person recipient).</summary>
    public const string ChannelRecipient = "*";
}

/// <summary>Writes and reads <c>alert_state</c> of the <c>delivery</c> module: what was last sent for each source. The rules are the console's <c>alerts.yml</c>, not a table.</summary>
public sealed class AlertStore(StateDatabase database)
{
    private const string Module = DeliveryModule.Name;

    private static string? Text(DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    /// <summary>What was last sent, optionally of one kind or only the sources still failing.</summary>
    public IReadOnlyList<AlertStateRow> States(string? kind = null, bool failingOnly = false) =>
        database.Retry(() =>
        {
            var filters = new List<string>();
            if (kind is not null) filters.Add("kind = $kind");
            if (failingOnly) filters.Add("status = 'failing'");
            using var connection = database.OpenConnection();
            using var select = database.Command(Module, connection, $"SELECT source, recipient, kind, status, last_sent_at, last_message, row_version, severity FROM {{table:alert_state}} {(filters.Count > 0 ? "WHERE " + string.Join(" AND ", filters) : "")} ORDER BY source, recipient;");
            if (kind is not null) select.Bind(database, "kind", kind);
            using var reader = select.ExecuteReader();
            var rows = new List<AlertStateRow>();
            while (reader.Read()) rows.Add(new AlertStateRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.Time(4), Text(reader, 5), reader.Int64(6), Text(reader, 7)));
            return rows;
        });

    /// <summary>Keeps how severe the alert of a row that was sent is, without changing when it was sent.</summary>
    public void SetSeverity(string source, string recipient, string severity) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var update = database.Command(Module, connection, "UPDATE {table:alert_state} SET severity = $severity, row_version = row_version + 1 WHERE source = $source AND recipient = $recipient;");
            update.Bind(database, "source", source).Bind(database, "recipient", recipient).Bind(database, "severity", severity);
            update.ExecuteNonQuery();
        });

    /// <summary>Records that <paramref name="status"/> was sent for a source to a recipient now (an insert, or an update of the row that is there).</summary>
    public void Record(string source, string recipient, string kind, string status, string? message, string? severity = null)
    {
        var now = database.Time.GetUtcNow();
        var text = DeliveryStore.Clip(message);
        void Bind(DbCommand c) => c.Bind(database, "source", source).Bind(database, "recipient", recipient).Bind(database, "kind", kind).Bind(database, "status", status).Bind(database, "now", now).Bind(database, "message", text, System.Data.DbType.String).Bind(database, "severity", severity, System.Data.DbType.String);
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using (var update = database.Command(Module, connection,
                       "UPDATE {table:alert_state} SET kind = $kind, status = $status, last_sent_at = $now, last_message = $message, severity = $severity, row_version = row_version + 1 WHERE source = $source AND recipient = $recipient;"))
            {
                Bind(update);
                if (update.ExecuteNonQuery() == 1) return;
            }

            using var insert = database.Command(Module, connection,
                "INSERT INTO {table:alert_state} (source, recipient, kind, status, last_sent_at, last_message, severity, row_version) VALUES ($source, $recipient, $kind, $status, $now, $message, $severity, 1);");
            Bind(insert);
            insert.ExecuteNonQuery();
        });
    }
}
