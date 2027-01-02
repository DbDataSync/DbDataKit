using DbDataKit.Connections.Api.Database;
using DbDataKit.Dialect;
using Connections = DbDataKit.Connections;
using DbDataKit.Jobs;
using DbDataKit.Jobs.Api;
using DbDataKit.Runner;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Core.Sql;
using YamlDotNet.RepresentationModel;

namespace DbDataKit.Sync.Engine.Runner;

/// <summary>
/// The connections of a replication set opened where the run's channel binds them: the task asks the Runner for each connection's slot (<c>ResolveConnection</c>) and gets the connection the channel binds it
/// to: its shared definition (engine, address, TLS, timeouts and properties) and its login. The definition is read with those in place of its own connections' (<see cref="ConfigRepository.ReadOnly(string, SecretStore, IReadOnlyDictionary{string, ConnectionConfig})"/>),
/// the shared providers open them, and the logins are kept in this process's memory for the run, under each connection's own secret name. A connection read through the ODBC proxy (an <c>odbc</c> connection with an
/// <c>odbc_proxy</c> section) is opened by the Runner itself, as a hosted connection. A slot the Runner refuses fails the run, naming the connection, the slot and the Runner's words.
/// Design: DbDataRunner/README.md#how-a-sync-sets-tasks-open-their-connections
/// </summary>
internal static class ChannelConnections
{
    /// <summary>Opens a slot by name: <see cref="Slots.OpenAsync{TConnection}"/> of the running job.</summary>
    public delegate Task<ConnectionGrant> SlotOpener(string slot, CancellationToken ct);

    /// <summary>Opens a slot by name as a hosted database connection, which the Runner opens and serves: <see cref="Slots.OpenAsync{TConnection}"/> with <see cref="IDatabaseConnection"/>.</summary>
    public delegate Task<IDatabaseConnection> HostedOpener(string slot, CancellationToken ct);

    /// <summary>
    /// The definition at <paramref name="configRoot"/> with <paramref name="connections"/> as the channel binds them, and the secret store that holds their logins. Each connection's slot is
    /// <see cref="ConnectionSlots.NameOf"/> of its name, as the package declares it. <paramref name="hosted"/> opens a slot the Runner routes itself; null refuses such a slot.
    /// </summary>
    public static async Task<(ConfigRepository Config, SecretStore Secrets)> OpenAsync(string configRoot, IEnumerable<string> connections, SlotOpener open, CancellationToken ct, HostedOpener? hosted = null)
    {
        var logins = new InMemorySecretProvider();
        var secrets = SecretStore.ForProviders(logins);
        var definition = ConfigRepository.ReadOnly(configRoot, secrets);
        var bound = new Dictionary<string, ConnectionConfig>(StringComparer.Ordinal);
        foreach (var name in connections.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var defined = definition.LoadConnection(name);
            var slot = ConnectionSlots.NameOf(name);
            ConnectionGrant grant;
            try
            {
                grant = await open(slot, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is RunnerProtocolException or InvalidOperationException)
            {
                throw new TaskFailureException(TaskFailureKind.Permanent, $"The connection '{name}' (slot '{slot}') could not be opened as the channel binds it: {ex.Message}", name, ex);
            }

            bound[name] = Bound(name, slot, defined, grant, hosted);
            if (grant.Password is { } password && bound[name].AuthMode == AuthMode.SqlAuth) secrets.Store(SecretRefs.ForConnection(name), password);
        }

        return (ConfigRepository.ReadOnly(configRoot, secrets, bound), secrets);
    }

    /// <summary><see cref="OpenAsync(string, IEnumerable{string}, SlotOpener, CancellationToken, HostedOpener?)"/> through the slots of the running job.</summary>
    public static Task<(ConfigRepository Config, SecretStore Secrets)> OpenAsync(Slots slots, string configRoot, IEnumerable<string> connections, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(slots);
        return OpenAsync(configRoot, connections, (slot, token) => slots.OpenAsync<ConnectionGrant>(slot, token), ct, (slot, token) => slots.OpenAsync<IDatabaseConnection>(slot, token));
    }

    /// <summary>
    /// The connections <paramref name="task"/> reads and writes through <paramref name="mappings"/>: each mapping's sides, as they resolve. These are the connections the set's package declares a slot for
    /// (<c>ReplicationSetPackage</c>); an endpoint no mapping uses has none.
    /// </summary>
    public static IEnumerable<string> Of(ReplicationTaskConfig task, IEnumerable<TableMappingConfig> mappings)
    {
        ArgumentNullException.ThrowIfNull(task);
        foreach (var mapping in mappings)
        {
            foreach (var source in mapping.Sources) yield return EndpointResolution.SourceConnectionName(task, source);
            foreach (var target in mapping.Targets) yield return EndpointResolution.TargetConnectionName(task, target);
        }
    }

    /// <summary>
    /// The connections of the replications named (with <paramref name="enabledOnly"/>, those that are on), every mapping of each, read from the definition's files. A replication or a mapping that does not read adds none: the task reads it again and fails or reports it
    /// in its own words, as it would with no channel binding.
    /// </summary>
    public static IReadOnlyList<string> OfReplications(ConfigRepository definition, IEnumerable<string> replications, bool enabledOnly = false)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var connections = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in replications.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()))
        {
            ReplicationTaskConfig task;
            try { task = definition.LoadReplicationTask(name); }
            catch (Exception ex) when (SetPreflight.IsConfig(ex))
            {
                // recovery: the task reads the replication itself and fails or reports with this reason
                _ = ex;
                continue;
            }

            if (enabledOnly && !task.Enabled) continue;   // a replication that is off is not published, so the package has no slot for what only it uses
            IReadOnlyList<string> mappings;
            try { mappings = definition.ListTableMappings(task.Name); }
            catch (Exception ex) when (SetPreflight.IsConfig(ex))
            {
                // recovery: the task lists the mappings itself and fails or reports with this reason
                _ = ex;
                continue;
            }

            foreach (var mapping in mappings)
            {
                try { connections.UnionWith(Of(task, [definition.LoadTableMapping(task.Name, mapping)]).Where(c => c.Length > 0)); }
                catch (Exception ex) when (SetPreflight.IsConfig(ex))
                {
                    // recovery: the task reads the mapping again and fails or reports with this reason
                    _ = ex;
                }
            }
        }

        return [.. connections];
    }

    /// <summary>The connection an input names, when the definition has it; none when it does not, so the task says so in its own words.</summary>
    public static IReadOnlyList<string> Named(ConfigRepository definition, string name)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (string.IsNullOrWhiteSpace(name)) return [];
        try
        {
            definition.LoadConnection(name.Trim());
            return [name.Trim()];
        }
        catch (Exception ex) when (SetPreflight.IsConfig(ex) || ex is ArgumentException)
        {
            // recovery: the task loads the connection itself and fails with this reason, in its own words
            _ = ex;
            return [];
        }
    }

    /// <summary>
    /// The definition's connection <paramref name="name"/> as the channel binds it: the bound connection's shared definition (<see cref="ConnectionConfig.Bound"/>, from the definition text the grant carries,
    /// else from the grant's address), its address, timeouts and properties (over the file's), and the grant's login; Sync's own settings (scripts, hooks, segment order, test query) stay the file's. Refused, naming the slot, where the
    /// bound connection cannot stand in for it: another engine, no address, a login Sync cannot sign in with, or a proxy connection with no way to open it.
    /// </summary>
    internal static ConnectionConfig Bound(string name, string slot, ConnectionConfig defined, ConnectionGrant grant, HostedOpener? hosted = null)
    {
        var engine = DriverIds.EngineOf(defined.DriverType);
        var shared = SharedOf(name, slot, grant);
        if (shared.Engine.Length > 0 && !string.Equals(shared.Engine, engine, StringComparison.OrdinalIgnoreCase))
            throw Refused(name, slot, grant, $"it is a {shared.Engine} connection, and the replication's connection is {engine}");

        var bound = defined.ForRole(CredentialRole.Read);
        bound.Bound = shared;
        bound.Properties = new Dictionary<string, string>(bound.Properties);   // a copy: the definition's connection keeps its own
        foreach (var (key, value) in shared.Properties) bound.Properties[key] = value;   // the bound connection's own properties, over the file's
        var written = Sections(grant.Definition);
        bound.BoundTls = written.Contains("tls");
        (bound.ConnectTimeoutSeconds, bound.CommandTimeoutSeconds) = TimeoutsOf(written, shared);
        if (shared.OdbcProxy is not null)
        {
            // the proxy holds the source's address and login, and the Runner reads it with its own certificate: the task gets the open connection, never an address or a login
            if (hosted is null) throw Refused(name, slot, grant, "it is read through the ODBC proxy, which only the Runner opens, and this task cannot ask it to");
            bound.Hosted = ct => hosted(slot, ct);
            (bound.Host, bound.Port, bound.ConnectionString, bound.OdbcProxy) = (null, null, null, shared.OdbcProxy);
            (bound.AuthMode, bound.UserId, bound.CredentialSecretRef) = (AuthMode.None, null, null);
            return bound;
        }

        if (string.IsNullOrWhiteSpace(grant.Host) && string.IsNullOrWhiteSpace(grant.ConnectionString))
            throw Refused(name, slot, grant, "it names no host and no connection string");
        var mode = grant.AuthMode.Length == 0 ? Connections.AuthMode.None
            : Enum.TryParse<Connections.AuthMode>(grant.AuthMode, ignoreCase: true, out var parsed) ? parsed
            : throw Refused(name, slot, grant, $"it signs in with '{grant.AuthMode}', which this Sync engine does not know");
        var auth = mode switch
        {
            Connections.AuthMode.Sql when !string.IsNullOrEmpty(grant.User) && grant.Password is not null => AuthMode.SqlAuth,
            Connections.AuthMode.Sql => throw Refused(name, slot, grant, "its login has no user and password the Runner could resolve"),
            Connections.AuthMode.Integrated => AuthMode.IntegratedAuth,
            Connections.AuthMode.None => AuthMode.None,
            _ => throw Refused(name, slot, grant, $"it signs in with a {grant.AuthMode} login, and a Sync connection signs in with a user and password, as the process, or not at all"),
        };
        bound.Host = string.IsNullOrWhiteSpace(grant.Host) ? null : grant.Host;
        bound.Port = grant.Port;
        bound.ConnectionString = string.IsNullOrWhiteSpace(grant.Host) ? grant.ConnectionString : null;
        // a bound connection that names its database itself, in its connection string, keeps it: the definition's must never stand in for it
        bound.Database = !string.IsNullOrWhiteSpace(grant.Database) ? grant.Database : bound.ConnectionString is null ? defined.Database : null;
        bound.AuthMode = auth;
        bound.UserId = auth == AuthMode.SqlAuth ? grant.User : null;
        bound.CredentialSecretRef = auth == AuthMode.SqlAuth ? SecretRefs.ForConnection(name) : null;
        return bound;
    }

    /// <summary>The bound connection's shared definition: the text the Runner keeps for it, read as the shared code reads a connection; else what the grant says of it (its engine and address).</summary>
    private static Connections.ConnectionDefinition SharedOf(string name, string slot, ConnectionGrant grant)
    {
        if (grant.Definition is { } text)
        {
            var loaded = Connections.ConnectionDefinitionLoader.Load(text, $"connection '{grant.Connection}' as the Runner keeps it",
                Connections.ConnectionKindGroup.Database | Connections.ConnectionKindGroup.OdbcProxy, addressRequired: false);
            if (!loaded.Ok)
                throw Refused(name, slot, grant, "the Runner's copy of it cannot be read: " + string.Join(" ", loaded.Diagnostics.Where(d => d.Severity == DbDataKit.Config.Yaml.ConfigSeverity.Error).Select(d => d.Message)));
            return loaded.Definition!;
        }

        return new Connections.ConnectionDefinition
        {
            Name = grant.Connection,
            Engine = grant.Engine,
            Access = grant.ReadOnly ? Connections.AccessMode.Readonly : Connections.AccessMode.Readwrite,
            Address = string.IsNullOrWhiteSpace(grant.Host) ? null : new Connections.AddressSpec { Host = grant.Host, Port = grant.Port, Database = grant.Database },
            ConnectionString = grant.ConnectionString,
        };
    }

    /// <summary>
    /// The connect and command seconds the bound connection's <c>timeouts</c> section writes; null for each it leaves out, which is Sync's own default (<see cref="ConnectionTimeouts"/>), not the shared
    /// type's: a replication's reads and writes run longer than a query.
    /// </summary>
    private static (int? Connect, int? Command) TimeoutsOf(IReadOnlySet<string> written, Connections.ConnectionDefinition shared) =>
        (written.Contains("timeouts.connect_s") ? shared.Timeouts.ConnectS : null, written.Contains("timeouts.command_s") ? shared.Timeouts.CommandS : null);

    /// <summary>The sections and the keys of <c>timeouts</c> the bound connection's text writes (<c>tls</c>, <c>timeouts.command_s</c>): what it says itself, as against the shared type's defaults.</summary>
    private static HashSet<string> Sections(string? text)
    {
        var written = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text)) return written;
        var yaml = new YamlStream();
        using (var reader = new StringReader(text)) yaml.Load(reader);
        if (yaml.Documents.Count == 0 || yaml.Documents[0].RootNode is not YamlMappingNode root) return written;
        foreach (var (key, value) in root.Children)
        {
            if (key is not YamlScalarNode { Value: { } name }) continue;
            written.Add(name);
            if (name == "timeouts" && value is YamlMappingNode timeouts)
                foreach (var inner in timeouts.Children.Keys.OfType<YamlScalarNode>()) written.Add("timeouts." + inner.Value);
        }

        return written;
    }

    private static TaskFailureException Refused(string name, string slot, ConnectionGrant grant, string why) =>
        new(TaskFailureKind.Permanent, $"The connection '{name}' (slot '{slot}') is bound to '{grant.Connection}' in this channel, and {why}.", name);
}
