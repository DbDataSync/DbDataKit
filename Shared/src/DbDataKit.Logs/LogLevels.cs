using Microsoft.Extensions.Logging;

namespace DbDataKit.Logs;

/// <summary>
/// A level an administrator set while the service runs: for the whole service (<paramref name="Category"/> null) or for one logger and every logger under
/// it, until a time, after which the level of the service's <c>logs:</c> section is back.
/// </summary>
/// <param name="Category">The logger's name (<c>DbDataRunner</c> covers <c>DbDataRunner.Engine</c>), or null for the whole service.</param>
/// <param name="Level">The lowest level written while it lasts.</param>
/// <param name="Since">When it was set.</param>
/// <param name="Until">When it ends.</param>
/// <param name="By">Who set it: the person's id.</param>
public sealed record RunTimeLevel(string? Category, LogLevel Level, DateTimeOffset Since, DateTimeOffset Until, string By);

/// <summary>A level the settings refuse; the message says what is allowed.</summary>
public sealed class LogLevelException(string message) : Exception(message);

/// <summary>
/// The levels a service writes its log at: the level of its <c>logs:</c> section (<see cref="LogSettings.Level"/>), and the levels an administrator sets while
/// it runs, each for a time. Every logging provider of the service reads <see cref="LowestFor"/> for each entry, so a level set here takes effect at
/// once and ends on its own: an entry logged after <see cref="RunTimeLevel.Until"/> is judged by the section's level again. A level set here is kept in
/// the service's memory, so a restart ends it too.
/// <para>
/// The level for a logger is the run-time level whose category is the longest that covers the logger's name, then the run-time level of the whole
/// service, then the section's. The loggers of the framework (<see cref="IsFramework"/>) are kept from <see cref="LogLevel.Warning"/> up under a
/// level of the whole service, so the lines the web server writes for each request do not fill the log; a level set for their own category lowers that.
/// </para>
/// Design: docs/error-handling.md#the-level-set-while-a-service-runs
/// </summary>
public sealed class LogLevels
{
    /// <summary>The shortest time a run-time level lasts.</summary>
    public static readonly TimeSpan MinFor = TimeSpan.FromMinutes(1);

    /// <summary>The longest time a run-time level lasts: seven days.</summary>
    public static readonly TimeSpan MaxFor = TimeSpan.FromDays(7);

    /// <summary>The starts of the framework's loggers' names.</summary>
    public static IReadOnlyList<string> FrameworkPrefixes { get; } = ["Microsoft.", "System.", "Grpc."];

    private readonly TimeProvider _time;
    private readonly object _change = new();
    private RunTimeLevel[] _set = [];

    private int _start;

    /// <summary>The levels of a service whose <c>logs:</c> section names <paramref name="start"/>.</summary>
    public LogLevels(LogLevel start, TimeProvider? time = null)
    {
        _start = (int)start;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// The level of the service's <c>logs:</c> section: what the service writes when no run-time level covers a logger. It changes when the service reads
    /// the section again from a new copy of its configuration folder (<see cref="LogBook.Apply"/>), and the next entry is judged by the new level.
    /// </summary>
    public LogLevel Start
    {
        get => (LogLevel)Volatile.Read(ref _start);
        internal set => Volatile.Write(ref _start, (int)value);
    }

    /// <summary>Whether a logger's name is one of the framework's (it starts with one of <see cref="FrameworkPrefixes"/>).</summary>
    public static bool IsFramework(string category) => FrameworkPrefixes.Any(p => category.StartsWith(p, StringComparison.Ordinal));

    /// <summary>The run-time levels in effect now, the whole service's first, then by category.</summary>
    public IReadOnlyList<RunTimeLevel> Current
    {
        get
        {
            var now = _time.GetUtcNow();
            return [.. Volatile.Read(ref _set).Where(l => l.Until > now).OrderBy(l => l.Category is not null).ThenBy(l => l.Category, StringComparer.Ordinal)];
        }
    }

    /// <summary>The lowest level the service writes now for a logger of this name.</summary>
    public LogLevel LowestFor(string category)
    {
        ArgumentNullException.ThrowIfNull(category);
        var set = Volatile.Read(ref _set);
        var whole = Start;
        if (set.Length > 0)
        {
            var now = _time.GetUtcNow();
            RunTimeLevel? closest = null;
            foreach (var level in set)
            {
                if (level.Until <= now) continue;
                if (level.Category is null) whole = level.Level;
                else if (Covers(level.Category, category) && (closest is null || level.Category.Length > closest.Category!.Length)) closest = level;
            }
            if (closest is not null) return closest.Level;
        }
        return IsFramework(category) && whole < LogLevel.Warning ? LogLevel.Warning : whole;
    }

    /// <summary>
    /// Sets the level of the whole service (<paramref name="category"/> null) or of one logger and those under it, for <paramref name="duration"/>; a
    /// level set before for the same category is replaced. Returns the level as it is kept.
    /// </summary>
    /// <exception cref="LogLevelException">The time is shorter than <see cref="MinFor"/> or longer than <see cref="MaxFor"/>, or the category is blank.</exception>
    public RunTimeLevel Set(string? category, LogLevel level, TimeSpan duration, string by)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(by);
        if (level is LogLevel.None) throw new LogLevelException($"The level is one of {string.Join(", ", LogSettings.Levels)}.");
        if (duration < MinFor || duration > MaxFor)
            throw new LogLevelException("A level set while the service runs lasts from 1 minute to 7 days. To keep a level, set it under Keep on the console's Logs page.");
        var name = Category(category);
        var now = _time.GetUtcNow();
        var set = new RunTimeLevel(name, level, now, now + duration, by);
        lock (_change)
            Volatile.Write(ref _set, [.. _set.Where(l => l.Until > now && l.Category != name), set]);
        return set;
    }

    /// <summary>Ends the run-time level of the whole service (<paramref name="category"/> null) or of one category now; false when none was in effect.</summary>
    public bool Clear(string? category)
    {
        var name = Category(category);
        var now = _time.GetUtcNow();
        lock (_change)
        {
            var had = _set.Any(l => l.Until > now && l.Category == name);
            Volatile.Write(ref _set, [.. _set.Where(l => l.Until > now && l.Category != name)]);
            return had;
        }
    }

    private static string? Category(string? category)
    {
        if (category is null) return null;
        var name = category.Trim();
        if (name.Length == 0) return null;
        if (name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw new LogLevelException($"'{category}' is not a logger's name: a name such as DbDataRunner.Engine has no spaces.");
        return name;
    }

    // DbDataRunner covers DbDataRunner and DbDataRunner.Engine, not DbDataRunnerX
    private static bool Covers(string category, string logger) =>
        logger.StartsWith(category, StringComparison.Ordinal) && (logger.Length == category.Length || logger[category.Length] == '.');
}
