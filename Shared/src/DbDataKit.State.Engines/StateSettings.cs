using DbDataKit.Dialect;

namespace DbDataKit.State;

/// <summary>
/// Which engine a product's state database is on (plan 13a, P11). SQLite, the default, is a file the product keeps in its own directory and needs nothing else. SQL Server and PostgreSQL are a database the operator
/// names: <see cref="ConnectionString"/> is a connection string whose password may be a secret reference (<c>Password=secret:state-db</c>, or <c>env:</c>), never a literal one the product writes down. A product and a console
/// that share a server each need a database of their own: their tables carry the same names.
/// </summary>
/// <param name="Engine"><c>sqlite</c> (or empty), <c>sqlserver</c> or <c>postgres</c>, in any case.</param>
/// <param name="ConnectionString">The connection string of the server engines; ignored for SQLite.</param>
public sealed record StateSettings(string? Engine = null, string? ConnectionString = null)
{
    /// <summary>Where each module's tables are (plan 29 section 3.2); everything the operator did not say gets the defaults.</summary>
    public StateNamespaceSettings Namespaces { get; init; } = StateNamespaceSettings.Defaults;

    /// <summary>How long history is kept (plan 29 section 3.3); pass it to <see cref="RetentionJob"/>.</summary>
    public RetentionSettings Retention { get; init; } = RetentionSettings.Defaults;

    /// <summary>How often the server runs its retention and writes a snapshot of its state (plan 35 I1); run by <c>StateHousekeeping</c>.</summary>
    public StateHousekeepingSettings Housekeeping { get; init; } = StateHousekeepingSettings.Defaults;

    /// <summary>
    /// The engine id <see cref="StateEngineIds"/> uses for the name given, or a message saying what is accepted. The state takes the engine names
    /// themselves (<see cref="EngineNames"/>), in any case; an alias a connection would take (<c>mssql</c>, <c>postgresql</c>) is refused naming the name to write.
    /// </summary>
    public string EngineId => Id(Engine);

    /// <summary>The engine id of <paramref name="engine"/>, as <see cref="EngineId"/> reads it.</summary>
    /// <exception cref="InvalidOperationException">The name is not a state engine; the message names the one to write.</exception>
    public static string Id(string? engine) => (engine ?? "").Trim().ToLowerInvariant() switch
    {
        "" or EngineNames.Sqlite => StateEngineIds.Sqlite,
        EngineNames.SqlServer => StateEngineIds.SqlServer,
        EngineNames.Postgres => StateEngineIds.Postgres,
        var other when EngineNames.TryAlias(other, out var name) && name is EngineNames.SqlServer or EngineNames.Postgres =>
            throw new InvalidOperationException($"The state engine '{engine}' is not a name the state takes: write '{name}'."),
        _ => throw new UnknownStateEngineException($"The state engine '{engine}' is not one of {EngineNames.Sqlite}, {EngineNames.SqlServer} or {EngineNames.Postgres}."),
    };

    public bool IsSqlite => EngineId == StateEngineIds.Sqlite;
}

/// <summary>The name given for a state engine is none of the engines a state can be kept in.</summary>
public sealed class UnknownStateEngineException(string message, Exception? inner = null) : InvalidOperationException(message, inner);
