using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DbDataKit.Hosting.Tests;

public class EventLogFilterTests
{
    [Fact]
    public void A_service_writes_warnings_and_errors_to_the_event_log_and_no_information()
    {
        var builder = WebApplication.CreateSlimBuilder();
        var mode = builder.UseDbDataHost(o =>
        {
            o.Product = "TestProduct";
            o.Version = "1.2.3";
            o.ModeOverride = HostMode.WindowsService;
        }, args: []);
        Assert.Equal(HostMode.WindowsService, mode);
        using var services = builder.Services.BuildServiceProvider();
        var rules = services.GetRequiredService<IOptions<LoggerFilterOptions>>().Value.Rules
            .Where(r => r.ProviderName == DbDataHostExtensions.EventLogProvider && r.Filter is not null)
            .ToList();
        var rule = Assert.Single(rules);
        // the name is the provider's type, which logging matches the rule against
        Assert.Equal("Microsoft.Extensions.Logging.EventLog.EventLogLoggerProvider", DbDataHostExtensions.EventLogProvider);
        Assert.False(rule.Filter!(rule.ProviderName, "Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Information));
        Assert.True(rule.Filter!(rule.ProviderName, "DbDataKit", LogLevel.Warning));
        Assert.True(rule.Filter!(rule.ProviderName, "DbDataKit", LogLevel.Error));
    }
}
