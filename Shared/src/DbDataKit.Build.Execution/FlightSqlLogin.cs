using DbDataKit.Connections.FlightSql;

namespace DbDataKit.Build.Execution;

/// <summary>
/// A Flight SQL login value that cannot be used. The message is ours and says what is wrong with the grammar; it never holds a part of the value (the value carries a token or a password).
/// </summary>
public sealed class FlightSqlLoginException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The value of a Flight SQL connection's login, `DBDATAKIT_BUILD_&lt;NAME&gt;_READ`: a URI and options separated by `;`, written like an ODBC connection string (a value in braces may hold `;` and `=`, and `}}` is a `}`).
/// <code>grpc+tls://proxy.example.com:31337;token=eyJ...
/// grpc://127.0.0.1:31337;user=reader;password={p;w}</code>
/// The schemes are `grpc` and `grpc+tcp` (no TLS) and `grpc+tls`. The options are `token` (a bearer token), `user` and `password` (the server's basic-authentication handshake, which trades them for a bearer token),
/// `tls_skip_verify` (`true`: do not check the server's certificate), `ca_file` (a PEM file of the certificate authority to trust instead of the machine's) and `header.&lt;name&gt;` (a header sent with every call). At most one way to
/// authenticate; none means the server is called without credentials. The value, token included, is the connection's login that the Runner resolves from its `vault:` reference; `token_env` and `token_command` are refused naming the option.
/// The tool only reads the value to connect and to say who the login is and where it goes; it never prints it.
/// </summary>
public sealed record FlightSqlLogin(string Scheme, string Host, int Port, string? Token, string? User, string? Password, bool TlsSkipVerify, string? CaFile, IReadOnlyList<(string Name, string Value)> Headers)
{
    public bool Tls => Scheme == "grpc+tls";

    /// <summary>`host:port`: what the command header and `connection inspect` show of the login.</summary>
    public string HostAndPort => Host.Contains(':') ? $"[{Host}]:{Port}" : $"{Host}:{Port}";

    /// <summary>The address Grpc.Net.Client takes: the scheme is http or https, which is how it is told to use TLS.</summary>
    public Uri Address => new($"{(Tls ? "https" : "http")}://{HostAndPort}");

    /// <summary>How the login authenticates, in words (no secret): `bearer token`, `user bob`, `no credentials`.</summary>
    public string AuthenticationDescription => Token != null ? "bearer token" : User != null ? $"user {User}" : "no credentials";

    /// <summary>Reads the value (the grammar is the shared one, <see cref="FlightSqlLoginValue"/>). Throws <see cref="FlightSqlLoginException"/> (a sentence of ours, no part of the value in it) when it does not follow the grammar.</summary>
    public static FlightSqlLogin Parse(string value)
    {
        try
        {
            var v = FlightSqlLoginValue.Parse(value);
            return new(v.Scheme, v.Host, v.Port, v.Token, v.User, v.Password, v.TlsSkipVerify, v.CaFile, v.Headers);
        }
        catch (FlightSqlLoginValueException ex) { throw new FlightSqlLoginException(ex.Message, ex); }
    }

    /// <summary>The user of a value, or null when it names none or cannot be read (the command header only).</summary>
    public static string? UserOf(string value)
    {
        try { return Parse(value).User; }
        catch (FlightSqlLoginException) { return null; }
    }
}
