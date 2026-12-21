using DbDataKit.State;
using DbDataGateway.Server.Configuration;
using Microsoft.Extensions.Configuration;

namespace DbDataGateway.Server.Hosting;


/// <summary>Reads the gateway's own settings the way the host does, for commands that run without starting it.</summary>
public static class GatewayConfiguration
{
    private static IConfigurationRoot Build(string? dataDirectory) =>
        // The same layers as the host: the data directory's config folder, the suite's state variables, then the environment.
        new ConfigurationBuilder()
            .Add(new GatewayConfigDirectorySource(GatewayConfigFile.DirectoryIn(dataDirectory ?? GatewayConfigFile.ResolveDataDirectory())))
            .Add(new SuiteStateConfigurationSource())
            .AddEnvironmentVariables(GatewayConfigFile.EnvironmentPrefix)
            .Build();

    /// <summary>The options. A state section with a key of the earlier release, or a setting that is not one, stops with a message naming the file (<see cref="GatewayConfigException"/>).</summary>
    public static GatewayOptions LoadOptions(string? dataDirectory = null)
    {
        var configuration = Build(dataDirectory);
        // read once and let go: the directory provider watches the folder (an inotify instance on Linux, 128 per user), and a command that read its settings has no use for later changes
        using (configuration as IDisposable)
        {
            _ = GatewayStateConfig.Resolve(configuration);
            var section = configuration.GetSection(GatewayOptions.SectionName);
            var options = section.Get<GatewayOptions>() ?? new GatewayOptions();
            // the stock binder leaves a list empty when its setting is one address written without brackets (`listen: https://0.0.0.0:7821`)
            void Single(string key, List<string> list)
            {
                if (list.Count == 0 && section.GetSection(key) is { Value: { Length: > 0 } one }) list.Add(one);
            }
            Single("FlightSql:Listen", options.FlightSql.Listen);
            Single("Public:Listen", options.Public.Listen);
            Single("Management:Listen", options.Management.Listen);
            Single("Identity:Listen", options.Identity.Listen);
            Single("Apps:Listen", options.Apps.Listen);
            Single("Store:Listen", options.Store.Listen);
            Single("Views:Listen", options.Views.Listen);
            Single("Mcp:Listen", options.Mcp.Listen);
            Single("Rest:Listen", options.Rest.Listen);
            Single("Pgwire:Listen", options.Pgwire.Listen);
            return options;
        }
    }

    /// <summary>The state settings and where each came from (the file, an environment variable, the default), read through the shared reader.</summary>
    public static ResolvedState LoadState(string? dataDirectory = null)
    {
        var configuration = Build(dataDirectory);
        using (configuration as IDisposable) return GatewayStateConfig.Resolve(configuration);
    }
}
