using DbDataKit.Logs;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DbDataKit.Hosting;

/// <summary>
/// The one rule that decides which entries a service's loggers write, for every logging provider that has no rule of its own: an entry is written when
/// its level is at least the level its logger has now (<see cref="LogLevels.LowestFor"/>), read for each entry. So the <c>logs:</c> section of the
/// settings file and a level an administrator sets while the service runs decide what the log, the standard output and every other provider get,
/// and a raise ends on its own. The rules of the framework's <c>Logging</c> settings that name no provider are replaced by it; a provider's own rule (the
/// Windows event log's, warnings and errors only) stays.
/// Design: docs/error-handling.md#the-level-set-while-a-service-runs
/// </summary>
internal sealed class ServiceLogLevels(LogLevels levels) : IPostConfigureOptions<LoggerFilterOptions>
{
    public void PostConfigure(string? name, LoggerFilterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        // a rule with no level and a filter is read for each entry: the level of a logger can change while the service runs
        for (var i = options.Rules.Count - 1; i >= 0; i--)
            if (options.Rules[i].ProviderName is null) options.Rules.RemoveAt(i);
        options.Rules.Add(new LoggerFilterRule(null, null, null, (_, category, level) => level >= levels.LowestFor(category ?? "")));
    }
}
