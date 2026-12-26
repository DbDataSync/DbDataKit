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

    /// <summary>
    /// The service's data folder, where it keeps its log (<c>logs.db</c>, <see cref="DbDataKit.Logs.LogBook"/>): every entry at the level of <see cref="Logs"/>
    /// and every failure's detail, which <c>failure show</c> reads. Null keeps no log and no failure's detail (a host in a test that needs neither).
    /// </summary>
    public string? LogFolder { get; set; }

    /// <summary>
    /// Where the service reads the <c>logs:</c> section of its configuration folder (the days the log keeps and its level): read when the log opens, and again
    /// each time the service calls <see cref="DbDataKit.Logs.LogSettingsSource.Reload"/> after a new copy of its folder arrived.
    /// </summary>
    public DbDataKit.Logs.LogSettingsSource Logs { get; set; } = DbDataKit.Logs.LogSettingsSource.Fixed(DbDataKit.Logs.LogSettings.Default);

    /// <summary>The loggers the service made before its host was built (<see cref="Hosting.EarlyLoggers"/>): they write through the host's logger factory once it is made.</summary>
    public EarlyLoggers? EarlyLoggers { get; set; }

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
