using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Hosting;

/// <summary>The logging of a listener a service starts as a web host of its own beside its main host.</summary>
public static class ServiceLogging
{
    /// <summary>
    /// Makes the listener's loggers the service's: every logger the listener makes comes from the service's logger factory, so the service's log, its
    /// error stream and its levels get the listener's entries as they get the service's own. With no factory the listener writes nothing. The
    /// listener's own providers and levels are removed: the service's levels decide. The service's factory is not disposed with the listener.
    /// Design: docs/error-handling.md#the-log-a-service-keeps
    /// </summary>
    public static ILoggingBuilder ForwardTo(this ILoggingBuilder logging, ILoggerFactory? service)
    {
        ArgumentNullException.ThrowIfNull(logging);
        logging.Services.RemoveAll<ILoggerProvider>();
        // a factory given as an instance is not disposed by the listener's container
        logging.Services.Replace(ServiceDescriptor.Singleton(service ?? NullLoggerFactory.Instance));
        return logging;
    }
}
