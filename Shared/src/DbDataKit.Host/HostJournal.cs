using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Host;

/// <summary>One entry of the host service's journal: its level, its text and the journal's cursor after it.</summary>
public sealed record HostJournalEntry(LogLevel Level, string Message, string? Cursor);

/// <summary>
/// The host service's own record in the systemd journal, as <c>dbdatakit journal</c> prints it in the keeper's VM and the host's Windows service
/// writes it into the Application event log: the host writes each container's start, stop, crash and image change at a level the journal keeps
/// (warning for a container that stopped and was started again), and the reader takes each entry with its level.
/// Design: docs/host-service.md#the-hosts-record
/// </summary>
public static class HostJournal
{
    /// <summary>
    /// The words of <c>journalctl</c> that follow the host service's unit as JSON lines: the entries after <paramref name="after"/> when it is given,
    /// else those from <paramref name="since"/>, else those of this boot when <paramref name="boot"/> says so, else only new ones; without
    /// <paramref name="follow"/>, the entries there are now and no more.
    /// </summary>
    public static IReadOnlyList<string> Arguments(bool boot, string? after, DateTimeOffset? since = null, bool follow = true) =>
    [
        "--unit", HostInstall.UnitName + ".service", .. follow ? new[] { "--follow" } : [], "--output", "json", "--output-fields", "PRIORITY,MESSAGE",
        .. after is not null ? new[] { "--after-cursor", after }
            : since is { } from ? ["--since", from.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC", "--lines", "all"]
            : boot ? ["--boot", "--lines", "all"] : ["--lines", "0"],
    ];

    /// <summary>
    /// The entry one line of <c>journalctl --output json</c> holds; null for a line that is not one. A message the journal keeps as bytes (a list of
    /// numbers, for text that is not UTF-8) is read as UTF-8.
    /// </summary>
    public static HostJournalEntry? Parse(string line)
    {
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(line);
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("MESSAGE", out var message)) return null;
        var text = message.ValueKind switch
        {
            JsonValueKind.String => message.GetString()!,
            JsonValueKind.Array => System.Text.Encoding.UTF8.GetString([.. message.EnumerateArray().Select(b => b.GetByte())]),
            _ => null,
        };
        if (text is null) return null;
        var priority = root.TryGetProperty("PRIORITY", out var given) && given.ValueKind == JsonValueKind.String
            && int.TryParse(given.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 6;
        var cursor = root.TryGetProperty("__CURSOR", out var at) && at.ValueKind == JsonValueKind.String ? at.GetString() : null;
        return new HostJournalEntry(LevelOf(priority), text, cursor);
    }

    /// <summary>The level of a syslog priority: 0 to 3 are errors, 4 a warning, 5 and 6 information, 7 debug.</summary>
    public static LogLevel LevelOf(int priority) => priority switch
    {
        <= 2 => LogLevel.Critical,
        3 => LogLevel.Error,
        4 => LogLevel.Warning,
        5 or 6 => LogLevel.Information,
        _ => LogLevel.Debug,
    };
}
