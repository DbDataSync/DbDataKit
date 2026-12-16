using System.Data.Common;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.State.Cli;

/// <summary>
/// A service in a container the host service started takes its state database from the host: at its first start, when nothing names its state
/// engine or connection, it asks the host through its endpoint (the call <c>state</c>), adds its own login and the reference to its login's password,
/// and writes its <c>state:</c> section as <c>state init --topology install</c> does: one database for every service of the machine, each service
/// with its login <c>dbdatakit_&lt;service&gt;[_&lt;group&gt;]</c> and the schemas and registry that start with that name. The password is never in
/// the settings: the connection refers to the secret <see cref="PasswordSecret"/> in the service's own store, which the service waits for at its
/// start until it is there.
/// Design: docs/host-service.md#the-state-database
/// </summary>
public static class HostStateSettings
{
    /// <summary>The secret in the service's own store that holds its login's password.</summary>
    public const string PasswordSecret = DbDataKit.Secrets.ServerOwnedSecrets.StatePasswordName;

    /// <summary>How long the start waits for the host's endpoint to answer.</summary>
    public static readonly TimeSpan EndpointWait = TimeSpan.FromMinutes(1);

    /// <summary>How long the start waits for the login's password to be in the service's store.</summary>
    public static readonly TimeSpan PasswordWait = TimeSpan.FromMinutes(3);

    // the keys of a connection string that name a login or its password, in the spellings SqlClient and Npgsql take
    private static readonly string[] LoginKeys = ["user id", "userid", "uid", "user", "username", "user name"];
    private static readonly string[] PasswordKeys = ["password", "pwd"];

    /// <summary>The host's endpoint in this container (<see cref="HostApiProtocol.VariableName"/>), or null when the service does not run in one the host started.</summary>
    public static string? Endpoint(Func<string, string?>? environment) =>
        (environment ?? Environment.GetEnvironmentVariable)(HostApiProtocol.VariableName) is { Length: > 0 } endpoint ? endpoint : null;

    /// <summary>
    /// Writes the <c>state:</c> section of <paramref name="settingsFile"/> from the state database the host names, when the service runs in a host's
    /// container and <paramref name="named"/> (what the flags, the variables and the file name) has no engine and no connection. Returns true when it
    /// wrote the section, and the caller reads its settings again. Nothing is written when the host's settings name no state database: the start then
    /// stops as it does with nothing named.
    /// </summary>
    /// <param name="named">The state settings the service resolved from its flags, its variables and its settings file.</param>
    /// <param name="settingsFile">The file whose <c>state:</c> section the service reads.</param>
    /// <param name="scope">The service and group the login is named from, as <c>state init</c> names it.</param>
    /// <param name="program">The service's program, which names the login when the scope names no service.</param>
    /// <param name="environment">The variables; null: the process's.</param>
    /// <param name="log">Where the start says what it wrote.</param>
    /// <param name="ask">The call to the host; null: the endpoint's <c>state</c> call. A seam for tests.</param>
    /// <exception cref="StateTopologyException">The host gave a connection that names a login or a password.</exception>
    public static bool WriteIfMissing(StateSettings named, string settingsFile, StateScope scope, string program, Func<string, string?>? environment, Action<string> log, Func<HostGivenState?>? ask = null)
    {
        if (!string.IsNullOrWhiteSpace(named.Engine) || !string.IsNullOrWhiteSpace(named.ConnectionString)) return false;
        var endpoint = Endpoint(environment);
        if (endpoint is null && ask is null) return false;
        var given = (ask ?? (() => HostApiProtocol.GetState(endpoint!, EndpointWait)))();
        if (given is null)
        {
            log($"The host service's settings name no state database, so {settingsFile} has to name it in its state: section.");
            return false;
        }

        var current = File.Exists(settingsFile) ? StateSettingsWriter.Load(settingsFile) : new StateSettings();
        var settings = SettingsFor(given, current, scope, program);
        new StateSettingsWriter().Write(settingsFile, settings);
        log($"Wrote the state: section of {settingsFile} from the host service's settings: {StateTopology.EngineName(settings.EngineId)}, {ConnectionStringReferences.Mask(settings.ConnectionString)}.");
        return true;
    }

    /// <summary>
    /// The settings a service writes from what the host gave: the host's engine, its connection with the service's login and the reference to the
    /// login's password added, and the namespaces of that login (<see cref="StateLogins.Namespaces"/>), exactly as <c>state init --topology install</c>
    /// writes them. Retention and housekeeping already in <paramref name="current"/> are kept.
    /// </summary>
    /// <exception cref="StateTopologyException">The host's connection names a login or a password.</exception>
    public static StateSettings SettingsFor(HostGivenState given, StateSettings current, StateScope scope, string program)
    {
        var login = StateLogins.Name(scope.Service, scope.Group, program);
        var builder = new DbConnectionStringBuilder();
        try
        {
            builder.ConnectionString = given.Connection;
        }
        catch (ArgumentException e)
        {
            throw new StateTopologyException($"The host service gave a state connection that is not a connection string ({e.Message}).", e);
        }
        var keys = builder.Keys.Cast<string>().Select(k => k.Trim().ToLowerInvariant()).ToList();
        if (keys.FirstOrDefault(k => PasswordKeys.Contains(k)) is { } password)
            throw new StateTopologyException($"The host service gave a state connection with a password in it ({password}=...), and a password is never written into a settings file: " +
                $"the service reads its login's password from its own secret store ({PasswordSecret}). Remove it from the host's settings.");
        if (keys.FirstOrDefault(k => LoginKeys.Contains(k)) is { } named)
            throw new StateTopologyException($"The host service gave a state connection that names a login ({named}=...); each service connects with its own login, here {login}, which it adds itself. Remove it from the host's settings.");

        // added to the text as the host's settings wrote it, so the settings file shows the administrator's own spelling
        var engine = StateTopology.EngineName(new StateSettings(given.Engine).EngineId);
        var connection = $"{given.Connection.Trim().TrimEnd(';')};{(engine == EngineNames.SqlServer ? "User ID" : "Username")}={login};Password=secret:{PasswordSecret}";
        return StateTopology.Settings(StateTopologyKind.Install, current, engine, connection, program, StateLogins.Namespaces(login));
    }

    /// <summary>
    /// Waits, in a host's container, until the service's store holds the password the host's state connection refers to
    /// (<see cref="PasswordSecret"/>): the host puts it there through the service's <c>secret set</c> in the running container, so at a first start
    /// it may come a moment after the service started. Settings that do not refer to it, and a service outside a host's container, do not wait.
    /// After <paramref name="wait"/> the start goes on, and opening the state names the secret it could not read.
    /// </summary>
    /// <param name="settings">The state settings the service opens.</param>
    /// <param name="secrets">Makes the resolver the service opens its state with; made again at each look, so a value stored meanwhile is read.</param>
    /// <param name="program">The service's program, named in the line that says what it waits for.</param>
    /// <param name="environment">The variables; null: the process's.</param>
    /// <param name="log">Where the start says that it waits.</param>
    /// <param name="wait">How long to wait; null: <see cref="PasswordWait"/>.</param>
    /// <param name="cancellation">Stops the wait.</param>
    /// <returns>True when the password is there (or nothing waits for it), false when the wait ran out.</returns>
    public static bool WaitForPassword(StateSettings settings, Func<ISecretResolver> secrets, string program, Func<string, string?>? environment, Action<string> log, TimeSpan? wait = null, CancellationToken cancellation = default)
    {
        if (Endpoint(environment) is null) return true;
        if (settings.ConnectionString is not { Length: > 0 } connection || !connection.Contains("secret:" + PasswordSecret, StringComparison.Ordinal)) return true;
        var until = DateTime.UtcNow + (wait ?? PasswordWait);
        var said = false;
        while (true)
        {
            try
            {
                StateOpener.ResolveConnectionString(connection, secrets());
                return true;
            }
            catch (InvalidOperationException) when (DateTime.UtcNow < until)
            {
                // not stored yet: the host stores it in the running container
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            if (!said)
            {
                log($"The state connection refers to the secret {PasswordSecret}, which is not in this service's store yet; the start waits up to {(wait ?? PasswordWait).TotalMinutes:0} minutes for it " +
                    $"(`{program} secret set {PasswordSecret} --stdin` in this container stores it).");
                said = true;
            }
            if (cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(1))) return false;
        }
    }
}
