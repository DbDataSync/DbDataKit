using DbDataKit.Logs;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DbDataKit.Hosting;

/// <summary>
/// The one rule that decides which entries a service's loggers write, for every logging provider: an entry is written when its level is at least the level
/// its logger has now (<see cref="LogLevels.LowestFor"/>), read for each entry. So the <c>logs:</c> section of its configuration folder and a level an administrator
/// sets while the service runs decide what the log, the error stream and every other provider get, and a raise ends on its own. Every rule of the
/// framework's <c>Logging</c> settings is replaced by it, those that name a provider (<c>Logging__Console__LogLevel__Default</c>) as well as those that do not.
/// The Windows event log keeps a rule of its own on top: warnings and errors only, so each request's information lines do not fill it.
/// Design: docs/error-handling.md#the-level-set-while-a-service-runs
/// </summary>
internal sealed class ServiceLogLevels(LogLevels levels) : IPostConfigureOptions<LoggerFilterOptions>
{
    public void PostConfigure(string? name, LoggerFilterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        // a rule with no level and a filter is read for each entry: the level of a logger can change while the service runs
        options.Rules.Clear();
        options.Rules.Add(new LoggerFilterRule(null, null, null, (_, category, level) => level >= levels.LowestFor(category ?? "")));
        // a rule that names a provider is chosen over the one above for that provider, so the event log's keeps the service's level too
        options.Rules.Add(new LoggerFilterRule(DbDataHostExtensions.EventLogProvider, null, null,
            (_, category, level) => level >= LogLevel.Warning && level >= levels.LowestFor(category ?? "")));
    }
}
