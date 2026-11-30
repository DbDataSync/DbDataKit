using DbDataKit.Telemetry;

namespace DbDataKit.Hosting;

public sealed class DbDataHostOptions
{
    /// <summary>Product name reported by /version (and the default service name).</summary>
    public string Product { get; set; } = "";

    public string Version { get; set; } = "0.0.0";

    public string? Commit { get; set; }

    /// <summary>Schema/contract versions, e.g. {"config": "3", "state-db": "12"}.</summary>
    public IDictionary<string, string> SchemaVersions { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Windows service name; defaults to <see cref="Product"/>.</summary>
    public string? ServiceName { get; set; }

    /// <summary>How long to wait for in-flight work when stopping.</summary>
    public TimeSpan DrainTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public DrainRejection DrainRejection { get; set; } = DrainRejection.MutationsOnly;

    /// <summary>Path prefixes that keep working while draining.</summary>
    public IList<string> DrainExemptPrefixes { get; } = ["/health", "/version"];

    public RequestLimitOptions Limits { get; } = new();

    public ForwardedHeadersPolicy ForwardedHeaders { get; } = new();

    /// <summary>
    /// The <c>telemetry:</c> section of the host's settings file (<see cref="TelemetrySettings.Load"/>; plan 22a GP28). Off by default: nothing is created. On, <see cref="DbDataHostExtensions.UseDbDataHost"/> turns the SDK on and
    /// <see cref="DbDataHostExtensions.UseDbDataPipeline"/> adds the request span and counters.
    /// </summary>
    public TelemetrySettings Telemetry { get; set; } = TelemetrySettings.Off;

    /// <summary>
    /// The service's outbound gate, over the <c>outbound:</c> setting of its settings file (<see cref="DbDataKit.Outbound.OutboundSettings.Load"/>). When set, <see cref="DbDataHostExtensions.UseDbDataHost"/> registers it,
    /// adds the telemetry endpoint to it and sends the telemetry export through it. Null: the host registers no gate.
    /// </summary>
    public DbDataKit.Outbound.OutboundGate? Outbound { get; set; }

    /// <summary>
    /// The checks of this server's own start that were switched off on purpose, by the setting's name (<c>startup.skip_folder_permissions_check</c>):
    /// <c>/version</c> lists them, and the console's posture page marks the server.
    /// </summary>
    public IList<string> Loosened { get; } = [];

    /// <summary>Force a mode (tests); null = detect.</summary>
    public HostMode? ModeOverride { get; set; }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Product)) throw new InvalidOperationException("DbDataHostOptions.Product is required.");
        if (DrainTimeout < TimeSpan.Zero) throw new InvalidOperationException("DrainTimeout must not be negative.");
        Limits.Validate();
    }

    internal VersionInfo ToVersionInfo(bool ready) =>
        new(Product, Version, Commit, new Dictionary<string, string>(SchemaVersions, StringComparer.Ordinal), ready, Loosened.Count == 0 ? null : [.. Loosened]);
}
