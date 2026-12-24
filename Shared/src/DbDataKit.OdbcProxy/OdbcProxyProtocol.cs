using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DbDataKit.OdbcProxy;

/// <summary>
/// The wire contract of the ODBC proxy, an Arrow Flight server that reads data sources through the ODBC drivers of the machine it runs on. A query is a
/// <c>DoGet</c> whose ticket is a JSON <see cref="OdbcProxyQuery"/>; the catalog is the action <see cref="CatalogAction"/> and the server's facts the action <see cref="ServerFactsAction"/>. Nothing else is served: no
/// statement that changes data, no upload. Every call carries <see cref="VersionHeader"/>, and the caller's suite certificate in the TLS handshake, which
/// is all the proxy knows the caller by (<see cref="OdbcProxyAccess"/>).
/// Design: docs/odbc-proxy.md#the-protocol
/// </summary>
public static class OdbcProxyProtocol
{
    /// <summary>The protocol's version; a call that names another is refused naming both.</summary>
    public const int Version = 2;

    public const string VersionHeader = "x-odbc-proxy-version";

    /// <summary>
    /// Whom the caller reads for, as the caller states it: <c>run:&lt;id&gt;</c> for a run of a task, <c>person:&lt;id&gt;</c> for a person at a screen. The
    /// proxy records it with each read beside the caller's suite name; it is not checked, since only the caller's certificate is vouched for. Optional; at most
    /// <see cref="MaxOnBehalfOfLength"/> printable characters.
    /// </summary>
    public const string OnBehalfOfHeader = "x-odbc-proxy-for";

    /// <summary>The longest value of <see cref="OnBehalfOfHeader"/>; a longer one is cut to it in the record.</summary>
    public const int MaxOnBehalfOfLength = 200;

    /// <summary>The rule a refusal names, in the refusal's trailers (<see cref="OdbcProxyRules"/>).</summary>
    public const string RuleHeader = "x-odbc-proxy-rule";

    /// <summary>The compression a caller asks for: <c>zstd</c> (the default), <c>lz4</c>, <c>gzip</c> or <c>none</c>.</summary>
    public const string CompressionHeader = DbDataKit.Serving.FlightSql.CompressionPlan.ClientHeader;

    /// <summary>The action that describes the tables and views of a source (<see cref="OdbcProxyCatalogRequest"/>), one result per table.</summary>
    public const string CatalogAction = "catalog";

    /// <summary>The action that answers what a source's database says about itself (<see cref="OdbcProxyFactsRequest"/>): one result, the source's <c>ServerFacts</c> as JSON.</summary>
    public const string ServerFactsAction = "server-facts";

    /// <summary>The most rows a record batch holds; a query that asks for more gets batches of this size.</summary>
    public const int MaxBatchRows = 65536;

    /// <summary>The most rows the proxy reads from one Analysis Services query.</summary>
    public const int MaxSsasRows = 1_000_000;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Json);

    /// <summary>The request a ticket or an action body carries; <see cref="InvalidDataException"/> when it is not one.</summary>
    public static T Deserialize<T>(ReadOnlySpan<byte> bytes) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException($"The request is empty; it is a {typeof(T).Name}.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The request is not a {typeof(T).Name}: {ex.Message}", ex);
        }
    }
}

/// <summary>The rules a refusal of the proxy names, so a caller can tell them apart without reading the words.</summary>
public static class OdbcProxyRules
{
    /// <summary>The call named another protocol version.</summary>
    public const string Version = "protocol-version";

    /// <summary>The call presented no suite certificate, or one that does not chain to the suite's root or is revoked.</summary>
    public const string NoCertificate = "no-certificate";

    /// <summary>The published policy does not let the caller's kind and group read the source here (or the proxy holds no policy that is in date).</summary>
    public const string NotAllowed = "not-allowed";

    /// <summary>The proxy serves no source of that name.</summary>
    public const string UnknownSource = "unknown-source";

    /// <summary>The statement is not one <c>SELECT</c>.</summary>
    public const string NotASelect = "not-a-select";

    /// <summary>The text is not a DAX, MDX or DMV query (an XMLA or TMSL command, say), on an Analysis Services source.</summary>
    public const string NotAQuery = "not-a-query";

    /// <summary>The call would change data or send data to the proxy: the proxy only reads.</summary>
    public const string ReadOnly = "read-only";

    /// <summary>The request is not one the protocol describes.</summary>
    public const string BadRequest = "bad-request";

    /// <summary>The code of a failure of the proxy's own (not a source's classified failure), sent with the id of its detail.</summary>
    public const string Failed = "odbc-proxy-failed";
}

/// <summary>One query: the source, the statement in the source's own SQL with its parameters by name (written <c>@name</c> in the text), and how the rows come back.</summary>
/// <param name="BatchRows">The most rows a record batch holds, 1 to <see cref="OdbcProxyProtocol.MaxBatchRows"/>.</param>
/// <param name="TimeoutSeconds">How long the source may take; null is the source's own command timeout.</param>
public sealed record OdbcProxyQuery(
    string Source, string Sql, IReadOnlyList<OdbcProxyParameter>? Parameters = null, int BatchRows = 8192, int? TimeoutSeconds = null);

/// <summary>Asks for the tables and views of a source; a null part matches every name.</summary>
public sealed record OdbcProxyCatalogRequest(string Source, string? Schema = null, string? Table = null);

/// <summary>Asks what a source's database says about itself: product, version, and how its driver quotes identifiers and cases names.</summary>
public sealed record OdbcProxyFactsRequest(string Source);

/// <summary>
/// A table or view of a source's catalog: <paramref name="Columns"/> is its columns as an Arrow schema in the IPC stream format (base64), each field
/// with the database's own type under <c>dbdatakit.native_type</c>.
/// </summary>
public sealed record OdbcProxyCatalogEntry(string? Catalog, string? Schema, string Name, string Kind, string Columns, IReadOnlyList<string> PrimaryKey);

/// <summary>
/// A parameter of a query as it travels: its name without the sign, its type and its value as invariant text (null for SQL NULL). The types are those of
/// the database connection API's values: <see cref="Types"/>.
/// </summary>
public sealed record OdbcProxyParameter(string Name, string Type, string? Value)
{
    public const string Null = "null", Int = "int", Long = "long", Decimal = "decimal", Double = "double", Boolean = "boolean", String = "string",
        Date = "date", DateTime = "datetime", Bytes = "bytes";

    /// <summary>Every type a parameter can have.</summary>
    public static IReadOnlyList<string> Types { get; } = [Null, Int, Long, Decimal, Double, Boolean, String, Date, DateTime, Bytes];

    /// <summary>The parameter that carries a .NET value; <see cref="ArgumentException"/> for a value of another type.</summary>
    public static OdbcProxyParameter From(string name, object? value) => value switch
    {
        null or DBNull => new(name, Null, null),
        int i => new(name, Int, i.ToString(CultureInfo.InvariantCulture)),
        long l => new(name, Long, l.ToString(CultureInfo.InvariantCulture)),
        decimal d => new(name, Decimal, d.ToString(CultureInfo.InvariantCulture)),
        double d => new(name, Double, d.ToString("R", CultureInfo.InvariantCulture)),
        bool b => new(name, Boolean, b ? "true" : "false"),
        string s => new(name, String, s),
        DateOnly d => new(name, Date, d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        System.DateTime t => new(name, DateTime, t.ToString("O", CultureInfo.InvariantCulture)),
        byte[] b => new(name, Bytes, Convert.ToBase64String(b)),
        _ => throw new ArgumentException($"The parameter '{name}' is a {value.GetType().Name}; a query's parameters are {string.Join(", ", Types)}.", nameof(value)),
    };

    /// <summary>The .NET value; <see cref="InvalidDataException"/> for a type the protocol does not have or a value that is not of its type.</summary>
    public object? ToValue()
    {
        if (Type == Null) return null;
        if (Value is null) throw new InvalidDataException($"The parameter '{Name}' of type {Type} has no value.");
        try
        {
            return Type switch
            {
                Int => int.Parse(Value, NumberStyles.Integer, CultureInfo.InvariantCulture),
                Long => long.Parse(Value, NumberStyles.Integer, CultureInfo.InvariantCulture),
                Decimal => decimal.Parse(Value, NumberStyles.Number, CultureInfo.InvariantCulture),
                Double => double.Parse(Value, NumberStyles.Float, CultureInfo.InvariantCulture),
                Boolean => bool.Parse(Value),
                String => Value,
                Date => DateOnly.ParseExact(Value, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateTime => System.DateTime.Parse(Value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Bytes => Convert.FromBase64String(Value),
                _ => throw new InvalidDataException($"The parameter '{Name}' has the type '{Type}'; the types are {string.Join(", ", Types)}."),
            };
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException($"The parameter '{Name}' is not a {Type}.", ex);
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException($"The parameter '{Name}' is out of the range of a {Type}.", ex);
        }
    }
}
