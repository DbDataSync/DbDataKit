using System.Globalization;
using DbDataKit.Dialect;
using DbDataKit.Odbc.Metadata;

namespace DbDataKit.Connections;

/// <summary>What the composer knows about a few ODBC drivers: how they spell encryption, ports and read-only intent.</summary>
public enum OdbcDriverProfile { Unknown, SqlServer, Postgres, DuckDb }

/// <summary>
/// ODBC composer: values are brace quoted by the <see cref="OdbcConnectionString"/> writer (never double quoted), user authored
/// strings go through <see cref="OdbcConnectionPolicy"/> (driver and DSN allow-lists, no FILEDSN or SAVEFILE) before they are read,
/// credentials are written last, and the driver profile decides TLS and read-only keys.
/// </summary>
public sealed class OdbcComposer(string? fixedDriver = null) : ComposerBase(new EngineId(EngineNames.Odbc))
{
    /// <summary>A driver name supplied by the engine descriptor, used when the string names neither a driver nor a DSN.</summary>
    protected override void ApplyFixed(IKeyBag bag, ConnectionContext ctx)
    {
        if (fixedDriver is not null && !bag.TryGet("Driver", out _) && !bag.TryGet("DSN", out _)) bag.Set("Driver", fixedDriver);
    }

    protected override string UserKey => "UID";
    protected override string PasswordKey => "PWD";

    protected override IKeyBag NewBag() => new OdbcBag();

    protected override IKeyBag ParseText(string text)
    {
        if (!OdbcConnectionString.TryParseStrict(OdbcConnectionString.Normalize(text), out _, out _))
            throw new ConnectionPolicyException("the ODBC connection string is malformed");
        return OdbcBag.Parse(text);
    }

    protected override void CheckBaseText(string text, ConnectionContext? ctx)
    {
        var policy = new OdbcConnectionPolicy
        {
            AllowedDrivers = ctx?.Policy.AllowedOdbcDrivers,
            AllowedDsns = ctx?.Policy.AllowedOdbcDsns,
        };
        if (!policy.TryValidate(text, out string? reason)) throw new ConnectionPolicyException("ODBC policy: " + reason);
    }

    /// <summary>The profile of the driver named in the bag (or the DSN's, which is unknown).</summary>
    public static OdbcDriverProfile ProfileOf(IKeyBag bag)
    {
        if (!bag.TryGet("Driver", out var driver)) return OdbcDriverProfile.Unknown;
        return ProfileOfDriverName(driver);
    }

    public static OdbcDriverProfile ProfileOfDriverName(string driver)
    {
        // The legacy driver that ships with Windows is literally named "SQL Server": it knows neither Encrypt/TrustServerCertificate (TLS 1.0 at best)
        // nor ApplicationIntent, so writing them would only break connections. Every later driver ("ODBC Driver 17 for SQL Server", "SQL Server Native Client 11.0") has the keys.
        if (driver.Trim().Equals("SQL Server", StringComparison.OrdinalIgnoreCase)) return OdbcDriverProfile.Unknown;
        if (driver.Contains("SQL Server", StringComparison.OrdinalIgnoreCase)) return OdbcDriverProfile.SqlServer;
        if (driver.Contains("PostgreSQL", StringComparison.OrdinalIgnoreCase)) return OdbcDriverProfile.Postgres;
        if (driver.Contains("DuckDB", StringComparison.OrdinalIgnoreCase)) return OdbcDriverProfile.DuckDb;
        return OdbcDriverProfile.Unknown;
    }

    /// <summary>
    /// The server a driver string connects to. Microsoft's SQL Server drivers write it as SqlClient does (<c>Server=tcp:host,port</c>, 1433 when no port is given), the PostgreSQL driver as <c>Server</c> (or <c>Servername</c>) and
    /// <c>Port</c> (5432 when none is given); any other driver needs both a server and a port. Null for a string that names a DSN (its server is in the driver manager's settings, not in the string) or does not parse.
    /// </summary>
    public override ConnectionEndpoint? ReadEndpoint(string connectionString)
    {
        ArgumentNullException.ThrowIfNull(connectionString);
        if (!OdbcConnectionString.TryParseStrict(OdbcConnectionString.Normalize(connectionString), out var pairs, out _)) return null;
        string? Value(params string[] keys) => pairs.Where(p => keys.Contains(p.Key, StringComparer.OrdinalIgnoreCase)).Select(p => p.Value.Trim()).LastOrDefault(v => v.Length > 0);
        if (Value("dsn", "filedsn") is not null) return null;
        var profile = Value("driver") is { } driver ? ProfileOfDriverName(driver) : OdbcDriverProfile.Unknown;
        if (Value("server", "servername", "host") is not { } server) return null;
        if (profile == OdbcDriverProfile.SqlServer) return SqlServerDataSource.ReadEndpoint(server);
        int port;
        if (Value("port") is { } text)
        {
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535) return null;
        }
        else if (profile == OdbcDriverProfile.Postgres) port = DbDataKit.Dialect.EnginePorts.Postgres;
        else return null;
        server = server.Trim('[', ']');
        return server.Length == 0 ? null : new ConnectionEndpoint(server.ToLowerInvariant(), port);
    }

    protected override void SetIntegrated(IKeyBag bag) => bag.Set("Trusted_Connection", "yes");

    protected override void ApplyAddress(IKeyBag bag, AddressSpec a, ConnectionContext ctx)
    {
        var profile = ProfileOf(bag);
        if (a.Host is not null)
        {
            // the Microsoft driver has no separate port keyword
            bag.Set("Server", profile == OdbcDriverProfile.SqlServer && a.Port is int p ? a.Host + "," + p.ToString(CultureInfo.InvariantCulture) : a.Host);
            if (profile != OdbcDriverProfile.SqlServer && a.Port is int port) bag.Set("Port", port.ToString(CultureInfo.InvariantCulture));
        }
        if (a.Database is not null) bag.Set("Database", a.Database);
    }

    protected override void ApplyTls(IKeyBag bag, TlsSpec tls, ConnectionContext ctx)
    {
        switch (ProfileOf(bag))
        {
            case OdbcDriverProfile.SqlServer:
                bag.Set("Encrypt", tls.Encrypt ? "yes" : "no");
                bag.Set("TrustServerCertificate", tls.EffectiveVerify ? "no" : "yes");
                break;
            case OdbcDriverProfile.Postgres:
                bag.Set("sslmode", !tls.Encrypt ? "disable" : tls.EffectiveVerify ? "verify-full" : "require");
                if (tls.CaFile is not null && tls.Encrypt) bag.Set("sslrootcert", tls.CaFile);
                break;
        }
    }

    protected override void ApplyTimeouts(IKeyBag bag, TimeoutSpec t, ConnectionContext ctx)
    {
        if (ProfileOf(bag) == OdbcDriverProfile.SqlServer) bag.Set("Login Timeout", t.ConnectS.ToString(CultureInfo.InvariantCulture));
    }

    protected override IEnumerable<KeyValuePair<string, string>> ReadOnlyKeys(IKeyBag bag, ConnectionContext ctx) => ProfileOf(bag) switch
    {
        OdbcDriverProfile.SqlServer => [new("ApplicationIntent", "ReadOnly")],
        OdbcDriverProfile.Postgres => [new("ReadOnly", "1")],
        OdbcDriverProfile.DuckDb => [new("access_mode", "READ_ONLY")],
        _ => [],
    };
}
