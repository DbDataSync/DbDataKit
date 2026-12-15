using DbDataKit.Dialect;

namespace DbDataKit.State;

/// <summary>
/// The built-in state-store engine ids, which are the engine names of <see cref="EngineNames"/>: <c>sqlite</c>, <c>sqlserver</c> and <c>postgres</c>.
/// <c>ApiOptions.StateEngine</c> (and every dialect's own <see cref="StateDialect.Engine"/>) is a plain string, not a closed enum, so a custom
/// <see cref="StateDialect"/> can be registered with <see cref="StateDialectRegistry"/> rather than added to a closed list.
/// <para>
/// Chosen once when a deployment is stood up, not switchable at runtime: the schema is created on
/// first open and there is deliberately no cross-engine migration, so changing this against an
/// existing store starts an empty one rather than moving anything.
/// </para>
/// </summary>
public static class StateEngineIds
{
    /// <summary>The default, and what an unconfigured deployment gets. A file, no server to run.</summary>
    public const string Sqlite = EngineNames.Sqlite;

    public const string SqlServer = EngineNames.SqlServer;

    public const string Postgres = EngineNames.Postgres;
}
