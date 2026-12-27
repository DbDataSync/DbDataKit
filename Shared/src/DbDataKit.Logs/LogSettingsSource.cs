namespace DbDataKit.Logs;

/// <summary>
/// Where a service reads its <c>logs:</c> section: <paramref name="read"/> reads it from the service's copy of its configuration folder each time it is
/// called. The log reads it when it opens (<see cref="LogBook.Open(string, LogSettingsSource, DbDataKit.Secrets.IRedactor?, TimeProvider?)"/>), and the
/// service calls <see cref="Reload"/> each time a new copy of its folder is put in place, so a level set on the console's Logs page takes effect without a
/// restart. Before the first copy arrived, the file is not there and the section reads as <see cref="LogSettings.Default"/>.
/// Design: docs/error-handling.md#the-log-a-service-keeps
/// </summary>
public sealed class LogSettingsSource(Func<LogSettings> read)
{
    private LogBook? _book;

    /// <summary>A source that always reads <paramref name="settings"/>: a service or a test whose section does not change while it runs.</summary>
    public static LogSettingsSource Fixed(LogSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new(() => settings);
    }

    /// <summary>The section as the service's copy holds it now.</summary>
    public LogSettings Read() => read();

    /// <summary>The log the section applies to, once it is open.</summary>
    internal void Attach(LogBook book) => Volatile.Write(ref _book, book);

    /// <summary>
    /// Reads the section again and applies it to the log (<see cref="LogBook.Apply"/>); nothing while the log is not open, since it reads the section when it opens.
    /// Returns the settings read.
    /// </summary>
    /// <exception cref="LogSettingsException">The section does not read; the log keeps what it had.</exception>
    public LogSettings Reload()
    {
        var settings = read();
        Volatile.Read(ref _book)?.Apply(settings);
        return settings;
    }
}
