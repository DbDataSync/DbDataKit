using DbDataKit.Sync.Core.Secrets;

namespace DbDataKit.Sync.Core.Config;

/// <summary>
/// Where a connection of a published replication set is and who signs in to it, as a Runner's channel binds the connection's slot: the address and the login of the
/// connection the binding names, in place of those the definition's file has. The definition keeps everything else (the driver, timeouts, properties, scripts, hooks).
/// The password is not here: it is in the secret store under the definition's own name (<see cref="SecretRefs.ForConnection"/>).
/// <para>
/// A table mapping names its database itself. An endpoint whose database is the database of the definition's connection follows the binding to the database the bound
/// connection names (<see cref="DatabaseFor"/>), so a mapping that writes <c>dw</c> on a connection whose database is <c>dw</c> writes <c>dw_test</c> when the slot is bound to a
/// connection whose database is <c>dw_test</c>. An endpoint that names another database of the same server keeps it.
/// </para>
/// Design: docs/integrations.md#a-sync-task-opens-the-connections-its-channel-binds
/// </summary>
public sealed record ChannelBoundConnection(string? Host, int? Port, string? Database, string? ConnectionString, AuthMode AuthMode, string? UserId)
{
    /// <summary>The definition's connection with this address and login: one login (no second run login), its password under the connection's own secret name.</summary>
    public ConnectionConfig Apply(ConnectionConfig definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var bound = definition.ForRole(CredentialRole.Read);
        bound.Host = Host;
        bound.Port = Port;
        bound.ConnectionString = ConnectionString;
        bound.Database = string.IsNullOrWhiteSpace(Database) ? definition.Database : Database;
        bound.AuthMode = AuthMode;
        bound.UserId = AuthMode == AuthMode.SqlAuth ? UserId : null;
        bound.CredentialSecretRef = AuthMode == AuthMode.SqlAuth ? SecretRefs.ForConnection(definition.Name) : null;
        return bound;
    }

    /// <summary>
    /// The database an endpoint on this connection uses: the bound connection's when the endpoint names the definition's connection's database and the bound connection names
    /// another; else the endpoint's own.
    /// </summary>
    public string? DatabaseFor(string? endpointDatabase, string? definitionDatabase) =>
        !string.IsNullOrWhiteSpace(endpointDatabase) && !string.IsNullOrWhiteSpace(definitionDatabase) && !string.IsNullOrWhiteSpace(Database)
            && string.Equals(endpointDatabase, definitionDatabase, StringComparison.OrdinalIgnoreCase)
            ? Database
            : endpointDatabase;
}
