using DbDataKit.Connections;
using DbDataKit.Outbound;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Runner.Connectors;

/// <summary>Where a connection goes, as its definition stores it: what the outbound list is checked against before the connector runtime opens it.</summary>
public static class HostedDestinations
{
    /// <summary>
    /// A database's stored address: the host of its <c>address:</c> (a SQL Server instance name after <c>\</c> is left out) and its port, or the engine's usual port. Null when the connection stores no host (a DuckDB file, a
    /// connection given only as a string).
    /// </summary>
    public static OutboundDestination? Database(ConnectionDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.OdbcProxy is not null) return OdbcProxy(definition);
        if (definition.Address?.Host is not { Length: > 0 } host) return null;
        var slash = host.IndexOf('\\');
        if (slash > 0) host = host[..slash];
        int? port = definition.Address.Port ?? definition.Engine?.ToLowerInvariant() switch
        {
            EngineNames.SqlServer => 1433,
            EngineNames.Postgres => 5432,
            EngineNames.MySql or EngineNames.MariaDb => 3306,
            EngineNames.Oracle => 1521,
            _ => null,
        };
        return port is { } p ? new OutboundDestination(host.Trim().ToLowerInvariant(), p) : null;
    }

    /// <summary>
    /// A file store's server: the <c>file_server</c> host and port (22 for SFTP and SCP, 21 for explicit FTPS, 990 for implicit, 445 for SMB), or the endpoint of an S3 or Azure Blob store, with the bucket in the host when an S3
    /// store does not put it in the path. Null when the definition names none.
    /// </summary>
    public static OutboundDestination? FileStore(ConnectionDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.FileServer is { Host.Length: > 0 } server)
        {
            var port = server.Port ?? definition.KindName switch
            {
                ConnectionKinds.Sftp or ConnectionKinds.Scp => 22,
                ConnectionKinds.Ftps => server.FtpsMode == "implicit" ? 990 : 21,
                ConnectionKinds.Smb => 445,
                _ => 0,
            };
            return port > 0 ? new OutboundDestination(server.Host.Trim().ToLowerInvariant(), port) : null;
        }

        if (definition.Endpoint is { } endpoint && Uri.TryCreate(endpoint.TrimEnd('/'), UriKind.Absolute, out var uri) && OutboundDestination.FromUri(uri) is { } destination)
            return definition.KindName == ConnectionKinds.S3 && definition.ObjectStore is { PathStyle: false, Bucket.Length: > 0 } store
                ? destination with { Host = $"{store.Bucket}.{destination.Host}".ToLowerInvariant() }
                : destination;
        return null;
    }

    /// <summary>The proxy a connection with an <c>odbc_proxy</c> section reads through: the host and port of <c>odbc_proxy.address</c> (443 when it names none).</summary>
    public static OutboundDestination? OdbcProxy(ConnectionDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.OdbcProxy is { Address.Length: > 0 } proxy && Uri.TryCreate(proxy.Address, UriKind.Absolute, out var uri) ? OutboundDestination.FromUri(uri) : null;
    }

    /// <summary>An HTTP connection's address, or null when it is hidden in a secret (every connection the client opens is checked by the outbound gate all the same).</summary>
    public static OutboundDestination? Http(ConnectionDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.Endpoint is { } endpoint && !EndpointTemplate.IsHidden(endpoint) && Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ? OutboundDestination.FromUri(uri) : null;
    }
}
