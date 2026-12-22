using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Host;

/// <summary>
/// The host's record when it runs from its own image: the host writes each entry to its standard output as one line of JSON with its level (the
/// JSON console format of .NET's logging), the platform keeps the lines as the container's log, and <c>dbdatakit journal</c> reads them back through
/// the platform's API and prints each as the systemd journal's JSON does (<c>MESSAGE</c>, <c>PRIORITY</c>, <c>__CURSOR</c>), so the reader of the
/// journal (<see cref="HostJournal.Parse"/>) takes both alike. The cursor is the container's id and the time the platform took the line.
/// Design: docs/host-service.md#the-hosts-record-in-its-own-image
/// </summary>
public static class HostContainerJournal
{
    /// <summary>
    /// The entry one line of the container's log holds: a JSON line of the host's logging at its level, or, for any other line (what the runtime
    /// prints when the program fails), the line itself, at error level when the container wrote it to its standard error.
    /// </summary>
    public static HostJournalEntry Read(string container, ContainerLogLine line)
    {
        var cursor = CursorOf(container, line.Timestamp);
        if (line.Text.StartsWith('{'))
        {
            try
            {
                if (JsonNode.Parse(line.Text) is JsonObject entry && entry["Message"] is JsonValue message && message.TryGetValue<string>(out var text))
                {
                    var level = entry["LogLevel"] is JsonValue named && named.TryGetValue<string>(out var word) && Enum.TryParse<LogLevel>(word, out var parsed)
                        ? parsed : LogLevel.Information;
                    var category = entry["Category"] is JsonValue c && c.TryGetValue<string>(out var said) ? said : null;
                    var id = entry["EventId"] is JsonValue e && e.TryGetValue<int>(out var number) ? number : 0;
                    var exception = entry["Exception"] is JsonValue x && x.TryGetValue<string>(out var thrown) && thrown.Length > 0 ? "\n" + thrown : "";
                    // the same words as the systemd journal's entry of the host: the category and the event, then the message
                    return new HostJournalEntry(level, (category is null ? "" : $"{category}[{id}] ") + text + exception, cursor);
                }
            }
            catch (JsonException)
            {
                // a line that only starts like JSON is taken as text, below
            }
        }
        return new HostJournalEntry(line.Error ? LogLevel.Error : LogLevel.Information, line.Text, cursor);
    }

    /// <summary>The entry as one line of the systemd journal's JSON output, which <see cref="HostJournal.Parse"/> reads.</summary>
    public static string Line(HostJournalEntry entry) => new JsonObject
    {
        ["MESSAGE"] = entry.Message,
        ["PRIORITY"] = PriorityOf(entry.Level).ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["__CURSOR"] = entry.Cursor,
    }.ToJsonString(Plain);

    // the text as it is, as journalctl writes it: an apostrophe stays one, not \u0027
    private static readonly System.Text.Json.JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The syslog priority of a level, as the systemd console of the host gives it: the reverse of <see cref="HostJournal.LevelOf"/>.</summary>
    public static int PriorityOf(LogLevel level) => level switch
    {
        LogLevel.Critical => 2,
        LogLevel.Error => 3,
        LogLevel.Warning => 4,
        LogLevel.Information => 6,
        _ => 7,
    };

    /// <summary>The cursor after a line: the container's id and the time the platform took the line.</summary>
    public static string CursorOf(string container, string timestamp) => $"{container}@{timestamp}";

    /// <summary>
    /// The container and the time a cursor names, or null when the text is not a cursor of this kind (such as a cursor of the systemd journal, which a
    /// reader kept from before the host moved into its image).
    /// </summary>
    public static (string Container, DateTimeOffset Time, string Timestamp)? ParseCursor(string cursor)
    {
        var at = cursor.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0) return null;
        var stamp = cursor[(at + 1)..];
        return DateTimeOffset.TryParse(stamp, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var time)
            ? (cursor[..at], time, stamp) : null;
    }

    /// <summary>
    /// Whether a line comes after the cursor's: the platform takes the time with nanoseconds, so lines of the same second are told apart by the text
    /// of their time, which sorts as the time does for the same container.
    /// </summary>
    public static bool After(ContainerLogLine line, (string Container, DateTimeOffset Time, string Timestamp) cursor) =>
        line.Time > cursor.Time || (line.Time == cursor.Time && string.CompareOrdinal(line.Timestamp, cursor.Timestamp) > 0);
}
