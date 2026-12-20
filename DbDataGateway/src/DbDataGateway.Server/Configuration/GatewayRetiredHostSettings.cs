using DbDataKit.Config;
using DbDataKit.Config.Yaml;
using DbDataGateway.Server.Tls;
using Microsoft.Extensions.Configuration;

namespace DbDataGateway.Server.Configuration;

/// <summary>
/// The names the Gateway answers for are the group's host-name list (<c>gateway/host-names.yaml</c>), so <c>tls.hostnames</c>, <c>apps.domain</c>, <c>identity.publicUrl</c> and <c>apps.publicUrl</c> are gone with no alias; the trusted proxies
/// are the public listener's, so <c>apps.trustedProxies</c> is gone too. A configuration that still has one is refused naming the file, the setting and what replaces it, never read in part.
/// Design: docs/serving-layer.md#host-names
/// </summary>
internal static class GatewayRetiredHostSettings
{
    private static readonly (string Key, string Setting, string Message, string Fix)[] Settings =
    [
        ("Tls:Hostnames", "Tls.Hostnames",
            "`tls.hostnames` is gone: the names the Gateway answers for, each with its certificate, are the group's host-name list.",
            $"Remove `hostnames` from `tls` and add each name to {HostNames.WhereEdited}. With a self-signed certificate, the Gateway makes one that covers every name on the list."),
        ("Apps:Domain", "Apps.Domain",
            "`apps.domain` is gone: a domain whose names serve app instances is a wildcard entry of the group's host-name list, such as `*.apps.example.com`.",
            $"Remove `domain` from `apps` and add `*.<the domain>` to {HostNames.WhereEdited}."),
        ("Identity:PublicUrl", "Identity.PublicUrl",
            "`identity.publicUrl` is gone: the identity home's address is the sign-in host, the name of the group's host-name list marked as such.",
            $"Remove `publicUrl` from `identity`, add its name to {HostNames.WhereEdited} and mark it as the sign-in host. Keep the same name: passkeys are tied to it."),
        ("Apps:PublicUrl", "Apps.PublicUrl",
            "`apps.publicUrl` is gone: where links to apps point is the default app host, the name of the group's host-name list marked as such.",
            $"Remove `publicUrl` from `apps`, add its name to {HostNames.WhereEdited} and mark it as the default app host."),
        ("Apps:TrustedProxies", "Apps.TrustedProxies",
            "`apps.trustedProxies` is gone: the proxies whose forwarded headers are believed are the public listener's, `public.trustedProxies`, and apply to every module.",
            "Move the list from `apps` to `public`: `public: { trustedProxies: [10.0.0.0/8] }`."),
    ];

    /// <summary>The first of the retired settings the configuration has, as a diagnostic; null when it has none.</summary>
    public static ConfigDiagnostic? Find(IConfigurationRoot configuration)
    {
        foreach (var (relative, setting, message, fix) in Settings)
        {
            var key = $"{GatewayOptions.SectionName}:{relative}";
            static bool Is(string candidate, string key) =>
                string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase) || candidate.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase);
            foreach (var provider in configuration.Providers.Reverse())
            {
                if (provider is GatewayConfigDirectoryProvider directory)
                {
                    var hit = directory.Origins.Where(o => Is(o.Key, key)).OrderBy(o => o.Value.KeyLine).Select(o => o.Value).FirstOrDefault();
                    if (hit is { } origin) return Refuse(origin.File, origin.KeyLine, origin.KeyColumn, setting, message, fix);
                    continue;
                }
                if ((provider.TryGet(key, out var one) && one is not null) || provider.GetChildKeys([], key).Any())
                    return Refuse(WhereWritten(provider), 0, 0, setting, message, fix);
            }
        }
        return null;
    }

    private static string WhereWritten(IConfigurationProvider provider) =>
        provider is FileConfigurationProvider file && file.Source.Path is { Length: > 0 } path ? path
        : provider is Microsoft.Extensions.Configuration.EnvironmentVariables.EnvironmentVariablesConfigurationProvider ? "the environment variables"
        : provider is Microsoft.Extensions.Configuration.CommandLine.CommandLineConfigurationProvider ? "the command line"
        : "the configuration";

    private static ConfigDiagnostic Refuse(string file, int line, int column, string setting, string message, string fix) =>
        GatewayConfig.Catalog.Create(SharedCodes.InvalidValue, file, line, column, message, fix, keyPath: setting);
}
