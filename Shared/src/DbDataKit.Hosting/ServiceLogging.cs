using Microsoft.Extensions.Logging;

namespace DbDataKit.Hosting;

/// <summary>The logging of a listener a service starts as a web host of its own beside its main host.</summary>
public static class ServiceLogging
{
    /// <summary>
    /// Sends every entry of the listener's loggers to the service's logger factory, so the service's log, its error stream and its levels get them as
    /// they get the service's own; with no factory the listener writes nothing. The listener's own providers and level are removed: the service's
    /// levels decide.
    /// Design: docs/error-handling.md#the-log-a-service-keeps
    /// </summary>
    public static ILoggingBuilder ForwardTo(this ILoggingBuilder logging, ILoggerFactory? service)
    {
        ArgumentNullException.ThrowIfNull(logging);
        logging.ClearProviders();
        if (service is null) return logging;
        logging.SetMinimumLevel(LogLevel.Trace);
        logging.AddProvider(new ForwardingLoggerProvider(service));
        return logging;
    }

    private sealed class ForwardingLoggerProvider(ILoggerFactory target) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => target.CreateLogger(categoryName);

        public void Dispose()
        {
        }
    }
}
