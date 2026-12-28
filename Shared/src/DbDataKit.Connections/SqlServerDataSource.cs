using System.Globalization;

namespace DbDataKit.Connections;

/// <summary>The server part of a SQL Server connection string, shared by SqlClient's <c>Data Source</c> and the <c>Server</c> keyword of Microsoft's ODBC drivers, which write it the same way.</summary>
public static class SqlServerDataSource
{
    /// <summary>
    /// The host and port of <c>tcp:host,port</c>, <c>host\instance</c> (the instance's port is the browser's to tell, so 1433 is assumed) or <c>(local)</c>; 1433 when no port is given. Null for a named pipe, shared memory
    /// or a port that is not a number.
    /// </summary>
    public static ConnectionEndpoint? ReadEndpoint(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        source = source.Trim();
        if (source.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) source = source[4..];
        else if (source.Contains(':', StringComparison.Ordinal) && !source.StartsWith('[')) return null;   // np:, lpc:, admin: name a pipe or this machine's memory
        var port = DbDataKit.Dialect.EnginePorts.SqlServer;
        var comma = source.LastIndexOf(',');
        if (comma >= 0)
        {
            if (!int.TryParse(source[(comma + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535) return null;
            source = source[..comma];
        }
        var slash = source.IndexOf('\\');
        if (slash >= 0) source = source[..slash];
        source = source.Trim().Trim('[', ']');
        if (source is "" or "." or "(local)" or "(localdb)") source = "localhost";
        return new ConnectionEndpoint(source.ToLowerInvariant(), port);
    }
}
