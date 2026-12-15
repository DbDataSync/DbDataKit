using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.State;

/// <summary>A service's state settings name no server engine: SQLite, or nothing at all.</summary>
public sealed class ServiceStateEngineException(string message) : InvalidOperationException(message);

/// <summary>
/// A service (the console, the identity home, the Gateway, the Runner, the Workspace) keeps its state on SQL Server or PostgreSQL. SQLite stays in
/// the state library for local, single-process uses (a command line's own results, an author's job tests), never for a service: a file allows one
/// writer at a time, and a service's instances, its housekeeping and its commands write it at once. A service started on SQLite, or with no engine
/// named, stops at start with a message naming the setting.
/// Design: Shared/src/DbDataKit.State/README.md#choosing-an-engine
/// </summary>
public static class ServiceStateEngine
{
    /// <summary>
    /// Refuses <paramref name="settings"/> unless they name SQL Server or PostgreSQL. <paramref name="service"/> is the service's name in
    /// <see cref="SuiteEnvironment.Services"/> (its variables are named from it), <paramref name="label"/> how a person calls it, and
    /// <paramref name="settingsFile"/> the file whose <c>state:</c> section names the engine. <paramref name="engineSource"/>, when known, says
    /// where SQLite was named.
    /// </summary>
    public static StateSettings Require(StateSettings? settings, string service, string label, string? settingsFile, StateSource? engineSource = null)
    {
        var where = Where(service, settingsFile);
        if (settings is null || (string.IsNullOrWhiteSpace(settings.Engine) && string.IsNullOrWhiteSpace(settings.ConnectionString)))
            throw new ServiceStateEngineException(
                $"No state engine is named for the {label}: its state is on SQL Server or PostgreSQL. Name the database {where}.");

        var engine = settings.EngineId;
        if (engine == StateEngineIds.Sqlite)
        {
            var named = engineSource is { Kind: not StateSourceKind.Default } source ? $" (named by {source})" : "";
            var how = string.IsNullOrWhiteSpace(settings.Engine) ? "no engine, which was SQLite in earlier releases" : $"'{settings.Engine.Trim()}'";
            throw new ServiceStateEngineException(
                $"The state engine of the {label} is {how}{named}, and a service's state is on SQL Server or PostgreSQL: SQLite is no longer a service's state engine. " +
                $"Name the database {where}; 'state move' cannot read a SQLite state, so a state kept in SQLite is started again on the new database.");
        }

        return settings;
    }

    /// <summary>
    /// Runs a service's command line so that a command which opens the service's state without a server engine named ends with the refusal's words on
    /// <paramref name="error"/> and the exit code of a failed command (1), not with an unhandled exception and a crash dump.
    /// </summary>
    public static async Task<int> RunRefusingCleanlyAsync(Func<Task<int>> run, TextWriter error)
    {
        try { return await run(); }
        catch (ServiceStateEngineException refused)
        {
            await error.WriteLineAsync(refused.Message);
            return 1;
        }
    }

    /// <summary>Whether <paramref name="engine"/> (a name as a setting gives it) is SQLite, which no service's state is on.</summary>
    public static bool IsSqlite(string? engine) =>
        string.Equals(engine?.Trim(), EngineNames.Sqlite, StringComparison.OrdinalIgnoreCase) || string.Equals(engine?.Trim(), StateEngineIds.Sqlite, StringComparison.OrdinalIgnoreCase);

    private static string Where(string service, string? settingsFile)
    {
        var variables = $"{SuiteEnvironment.StateEngineVariableOf(service)} and {SuiteEnvironment.StateConnectionVariableOf(service)} " +
                        $"(or {SuiteEnvironment.StateEngineVariable} and {SuiteEnvironment.StateConnectionVariable})";
        var file = settingsFile is { Length: > 0 } ? $"in the state: section of {settingsFile} (engine: postgres or sqlserver, and connection)" : "with --state-engine postgres|sqlserver and --state-connection";
        return $"{file}, or in {variables}";
    }
}
