using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Server.Configuration;

/// <summary>The modules of the serving layer a Gateway instance can serve, and which of them one instance does (plan 20, O01).</summary>
public static class GatewayModules
{
    public const string FlightSql = EngineNames.FlightSql;
    public const string Identity = "identity";
    public const string Apps = "apps";
    public const string Store = "store";
    public const string Views = "views";
    public const string Mcp = "mcp";
    public const string Feeds = "feeds";

    /// <summary>
    /// The knowledge module: it follows the knowledge projects published to the group, stages each version into an index of its own and serves the one the channel activates. It has no listener of its own.
    /// Design: docs/knowledge.md#the-gateways-knowledge-module
    /// </summary>
    public const string Knowledge = "knowledge";

    /// <summary>
    /// The PostgreSQL wire listener: its entry and its listener (<c>pgwire.listen</c>, a free value of the Gateway's block like the others) are reserved, and the protocol is not built, so a
    /// configuration that lists it is refused at start, naming <c>modules</c>.
    /// Design: docs/serving-layer.md#modules
    /// </summary>
    public const string Pgwire = "pgwire";

    public static readonly IReadOnlyList<string> Known = [FlightSql, Identity, Apps, Store, Views, Mcp, Feeds, Knowledge];

    /// <summary>Modules with an entry and a listener setting whose protocol is not built: listing one refuses the start, with a message that says so rather than calling the name unknown.</summary>
    public static readonly IReadOnlyList<string> Reserved = [Pgwire];

    /// <summary>
    /// True when the instance serves the module: it is listed in <c>Modules</c>. The identity home is the install's one directory of people and is on in every Gateway that serves https; a Gateway with
    /// <c>tls.mode: none</c> serves neither it nor the management API.
    /// Design: docs/serving-layer.md#modules
    /// </summary>
    public static bool Has(GatewayOptions options, string module) =>
        module == Identity ? options.Tls.Mode != TlsMode.None : options.Modules.Contains(module, StringComparer.OrdinalIgnoreCase);
}
