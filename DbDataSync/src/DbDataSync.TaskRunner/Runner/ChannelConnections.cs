using DbDataKit.Dialect;
using Connections = DbDataKit.Connections;
using DbDataKit.Jobs;
using DbDataKit.Jobs.Api;
using DbDataKit.Runner;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Core.Sql;

namespace DbDataSync.TaskRunner.Runner;

/// <summary>
/// The connections of a replication set opened where the run's channel binds them: the task asks the Runner for each connection's slot (<c>ResolveConnection</c>) and gets the address and the login of the
/// connection the channel binds it to. The definition is read with those (<see cref="ConfigRepository.ReadOnly(string, SecretStore, IReadOnlyDictionary{string, ChannelBoundConnection})"/>), and the logins are kept in
/// this process's memory for the run, under each connection's own secret name. A slot the Runner refuses fails the run, naming the connection, the slot and the Runner's words.
/// Design: docs/integrations.md#a-sync-task-opens-the-connections-its-channel-binds
/// </summary>
internal static class ChannelConnections
{
    /// <summary>Opens a slot by name: <see cref="Slots.OpenAsync{TConnection}"/> of the running job.</summary>
    public delegate Task<ConnectionGrant> SlotOpener(string slot, CancellationToken ct);

    /// <summary>
    /// The definition at <paramref name="configRoot"/> with <paramref name="connections"/> as the channel binds them, and the secret store that holds their logins. Each connection's slot is
    /// <see cref="ConnectionSlots.NameOf"/> of its name, as the package declares it.
    /// </summary>
    public static async Task<(ConfigRepository Config, SecretStore Secrets)> OpenAsync(string configRoot, IEnumerable<string> connections, SlotOpener open, CancellationToken ct)
    {
        var logins = new InMemorySecretProvider();
        var secrets = SecretStore.ForProviders(logins);
        var definition = ConfigRepository.ReadOnly(configRoot, secrets);
        var bound = new Dictionary<string, ChannelBoundConnection>(StringComparer.Ordinal);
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

            bound[name] = Bound(name, slot, defined, grant);
            if (grant.Password is { } password) secrets.Store(SecretRefs.ForConnection(name), password);
        }

        return (ConfigRepository.ReadOnly(configRoot, secrets, bound), secrets);
    }

    /// <summary>The address and login a grant carries, for the definition's connection <paramref name="name"/>; refused, naming the slot, where the bound connection cannot stand in for it.</summary>
    internal static ChannelBoundConnection Bound(string name, string slot, ConnectionConfig defined, ConnectionGrant grant)
    {
        var engine = DriverFailures.EngineFor(defined.DriverType);
        if (grant.Engine.Length > 0 && new EngineId(grant.Engine) != engine)
            throw Refused(name, slot, grant, $"it is a {grant.Engine} connection, and the replication's connection is {engine.Value}");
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
        return new ChannelBoundConnection(
            string.IsNullOrWhiteSpace(grant.Host) ? null : grant.Host, grant.Port, grant.Database,
            string.IsNullOrWhiteSpace(grant.Host) ? grant.ConnectionString : null, auth, auth == AuthMode.SqlAuth ? grant.User : null);
    }

    private static TaskFailureException Refused(string name, string slot, ConnectionGrant grant, string why) =>
        new(TaskFailureKind.Permanent, $"The connection '{name}' (slot '{slot}') is bound to '{grant.Connection}' in this channel, and {why}.", name);
}
