using System.Data.Common;
using System.Text.Json;
using System.Text.RegularExpressions;
using DbDataKit.Dialect;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.State;
using DbDataKit.State.Cli;

namespace DbDataKit.Server;

/// <summary>
/// A state database the console knows by name (plan 29b, C06, M8): where a server's state can be moved to. The connection string never holds a password: it holds the reference <c>Password=secret:dbdatakit:server:state:&lt;name&gt;</c>, and the
/// password itself is in the console's secret store like the key it signs with.
/// </summary>
/// <param name="Name">Lower-case letters, digits and dashes.</param>
/// <param name="Engine"><c>postgres</c> or <c>sqlserver</c>.</param>
/// <param name="Connection">The connection string, with the password as a secret reference.</param>
/// <param name="Note">What it is for, for the list.</param>
public sealed record StateConnection(string Name, string Engine, string? Connection, string? Note);

/// <summary>The state connections of a console, in <c>state-connections.json</c> in its directory (no secret in it: references only) and the passwords in its secret store.</summary>
public sealed partial class ConsoleStateConnections(string directory, EncryptedFileSecretStore secrets)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _lock = new();

    public string File => System.IO.Path.Combine(directory, DbDataKit.Recovery.RecoveryFiles.ConsoleStateConnectionsFile);

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,39}$")]
    private static partial Regex NameRegex();

    public static bool ValidName(string? name) => name is not null && NameRegex().IsMatch(name);

    /// <summary>The secret that holds the password of a connection: the name the console stores it under, and the name a server needs it under (<c>dbdatakit-gateway secret set dbdatakit:server:state:&lt;name&gt;</c>).</summary>
    public static SecretName SecretNameOf(string name) => new("server", "state", name);

    public static string ReferenceOf(string name) => SecretNameOf(name).ToRef().ToString();

    public IReadOnlyList<StateConnection> All()
    {
        lock (_lock)
        {
            if (!System.IO.File.Exists(File)) return [];
            List<StateConnection> list;
            try { list = JsonSerializer.Deserialize<List<StateConnection>>(System.IO.File.ReadAllText(File), Json) ?? []; }
            catch (JsonException ex) { throw new InvalidOperationException($"{File} is not a list of state connections ({ex.Message}); fix or remove the file.", ex); }
            // a connection to a SQLite file, which an earlier release kept: no service's state is on SQLite now
            if (list.FirstOrDefault(c => ServiceStateEngine.IsSqlite(c.Engine)) is { } sqlite)
                throw new InvalidOperationException($"{File} names '{sqlite.Name}', a SQLite state: a service's state is on SQL Server or PostgreSQL, so remove that entry from the file.");
            // an engine written by an earlier release (mssql) or by hand is refused naming the file and the name to write
            foreach (var connection in list)
            {
                try { _ = StateSettings.Id(connection.Engine); }
                catch (InvalidOperationException ex) { throw new InvalidOperationException($"{File}: the connection '{connection.Name}': {ex.Message}", ex); }
            }
            return list;
        }
    }

    public StateConnection? Find(string name) => All().FirstOrDefault(c => c.Name == name);

    /// <summary>Adds or replaces a connection. The password (when given) goes into the secret store and the connection string refers to it.</summary>
    public async Task<StateConnection> SaveAsync(string name, string engine, string? connection, string? password, string? note, CancellationToken ct)
    {
        if (!ValidName(name)) throw new ArgumentException("The name is lower-case letters, digits and dashes, starting with a letter or digit (at most 40).");
        var id = StateEngine(engine);
        var existing = Find(name);
        if (string.IsNullOrWhiteSpace(connection)) throw new ArgumentException("The connection string is needed (server, database and login; the password goes in its own field).");
        DbConnectionStringBuilder builder;
        try { builder = new DbConnectionStringBuilder { ConnectionString = connection }; }
        catch (ArgumentException ex) { throw new ArgumentException("The connection string cannot be read: write it as Key=Value;Key=Value.", ex); }
        foreach (var key in new[] { "Password", "Pwd" })
            if (builder.ContainsKey(key)) throw new ArgumentException("Leave the password out of the connection string: type it in the password field, and the console keeps it in its secret store.");
        // a connection that had a password keeps its reference when the password field is left empty
        var hadPassword = existing?.Connection is { } old && old.Contains(ReferenceOf(name), StringComparison.Ordinal);
        if (!password.IsNullOrEmpty() || hadPassword) builder["Password"] = ReferenceOf(name);

        var entry = new StateConnection(name, id == StateEngineIds.SqlServer ? EngineNames.SqlServer : EngineNames.Postgres, builder.ConnectionString, Clean(note));
        if (!password.IsNullOrEmpty()) await secrets.SetAsync(SecretNameOf(name), SecretValue.From(password!), ct);

        lock (_lock)
        {
            var list = All().Where(c => c.Name != name).Append(entry).OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
            System.IO.Directory.CreateDirectory(directory);
            var temporary = File + ".tmp";
            System.IO.File.WriteAllText(temporary, JsonSerializer.Serialize(list, Json));
            System.IO.File.Move(temporary, File, overwrite: true);
        }

        return entry;
    }

    public async Task<bool> RemoveAsync(string name, CancellationToken ct)
    {
        lock (_lock)
        {
            var list = All().ToList();
            if (list.RemoveAll(c => c.Name == name) == 0) return false;
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(list, Json));
        }

        try { await secrets.DeleteAsync(SecretNameOf(name), ct); }
        catch (Exception ex) when (ex is IOException or KeyNotFoundException) { /* no password was stored */ }
        return true;
    }

    private static string? Clean(string? note) => string.IsNullOrWhiteSpace(note) ? null : note.Trim()[..Math.Min(note.Trim().Length, 200)];

    private static string StateEngine(string engine)
    {
        string id;
        try { id = new StateSettings(engine, null).EngineId; }
        catch (InvalidOperationException ex) { throw new ArgumentException(ex.Message, ex); }
        if (id == StateEngineIds.Sqlite) throw new ArgumentException("The engine is postgres or sqlserver: a service's state is on SQL Server or PostgreSQL, never on SQLite.");
        return id;
    }

    /// <summary>The connection as the state libraries take it: the settings, and the console's secret store then the environment to resolve the password reference.</summary>
    public StateTarget TargetOf(StateConnection connection) => new(
        new StateSettings(connection.Engine, connection.Connection) { Namespaces = StateNamespaceSettings.Defaults },
        System.IO.Path.Combine(directory, "unused-state.db"),
        () => new SecretResolverChain([secrets, new EnvSecretProvider()]));

    /// <summary>What <c>state test</c> finds on this connection, run by the shared library with the console's own modules: connect, the registry readable or empty, the rights to create the tables, the engine version and the features.</summary>
    public StateConnectionReport Test(StateConnection connection) =>
        StateConnectionCheck.Run(TargetOf(connection), ConsoleCli.Program, "the console", ConsoleState.Modules, ConsoleState.Scope, forMove: false);

    /// <summary>A short, comparable identity of a database as a connection string names it: engine, server, port and database. Passwords and references never take part.</summary>
    public static string IdentityOf(string? engine, string? connection)
    {
        var id = EngineNames.Canonical(engine ?? "");
        string? server = null, database = null, port = null;
        try
        {
            var builder = new DbConnectionStringBuilder { ConnectionString = connection ?? "" };
            string? First(params string[] keys) => keys.Select(k => builder.TryGetValue(k, out var v) ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : null).FirstOrDefault(v => !string.IsNullOrEmpty(v));
            server = First("host", "server", "data source", "address", "addr", "network address");
            port = First("port");
            database = First("database", "initial catalog");
        }
        catch (ArgumentException) { return "?" + id; }

        // SQL Server writes the port after a comma: "host,1433"
        if (port is null && server is not null && server.Contains(',')) { var parts = server.Split(',', 2); server = parts[0]; port = parts[1].Trim(); }
        server = (server ?? "").Trim().ToLowerInvariant();
        if (server is "localhost" or "::1" or "(local)" or ".") server = "127.0.0.1";
        port ??= (EnginePorts.Usual(id) ?? EnginePorts.Postgres).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return $"{id}|{server}:{port}|{(database ?? "").ToLowerInvariant()}";
    }
}

internal static class StringExtensions
{
    public static bool IsNullOrEmpty(this string? text) => string.IsNullOrEmpty(text);
}
