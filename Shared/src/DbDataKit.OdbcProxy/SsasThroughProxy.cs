using System.Globalization;
using Apache.Arrow;
using Apache.Arrow.Types;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Semantic;
using DbDataKit.Semantic.Abstractions;
using DbDataKit.Semantic.Ssas;
using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.OdbcProxy;

/// <summary>
/// What the caller of an ODBC proxy presents: its certificate, which the proxy sees in the TLS handshake (the private key stays in the caller's process), and
/// the credential the proxy checks against that certificate. A host takes both as it is given them and stores neither.
/// Design: docs/odbc-proxy.md#reading-through-the-proxy
/// </summary>
public sealed record OdbcProxyCredentials(X509Certificate2 Holder, string Credential);

/// <summary>
/// An Analysis Services source of a proxy as a model's connection names it: <c>proxy=https://host:port;certificate=sha256:&lt;64 hex digits&gt;;source=&lt;name&gt;</c>.
/// Design: docs/odbc-proxy.md#analysis-services-through-the-proxy
/// </summary>
public sealed record OdbcProxyTarget(Uri Address, string Certificate, string Source)
{
    public const string Key = "proxy=";

    /// <summary>True when the text names a proxy (it starts with <c>proxy=</c>); the target is null, and the reason is set, when it names one that does not read.</summary>
    public static bool IsProxy(string connection) => connection.TrimStart().StartsWith(Key, StringComparison.OrdinalIgnoreCase);

    public static OdbcProxyTarget Parse(string connection)
    {
        string? address = null, certificate = null, source = null;
        foreach (var part in connection.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = part.IndexOf('=');
            if (at <= 0) throw new FormatException($"'{part.Trim()}' is not a key=value part of a proxy connection (proxy=https://host:port;certificate=sha256:...;source=name).");
            var (key, value) = (part[..at].Trim().ToLowerInvariant(), part[(at + 1)..].Trim());
            switch (key)
            {
                case "proxy": address = value; break;
                case "certificate": certificate = value; break;
                case "source": source = value; break;
                default: throw new FormatException($"'{key}' is not a part of a proxy connection (proxy, certificate, source).");
            }
        }
        if (address is null || !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.UserInfo.Length > 0)
            throw new FormatException($"proxy={address} is not an https://host:port address.");
        if (certificate is null || !System.Text.RegularExpressions.Regex.IsMatch(certificate, "^sha256:[0-9A-Fa-f]{64}$"))
            throw new FormatException("certificate is the SHA-256 of the proxy's certificate: sha256: and 64 hexadecimal digits.");
        if (string.IsNullOrWhiteSpace(source)) throw new FormatException("source names the source on the proxy.");
        return new OdbcProxyTarget(uri, certificate.ToLowerInvariant(), source);
    }
}

/// <summary>The rows of an Analysis Services query as Arrow record batches.</summary>
public static class SsasArrow
{
    public static (Schema Schema, IReadOnlyList<RecordBatch> Batches) ToBatches(SsasResult result, int batchRows)
    {
        var fields = new List<Field>();
        for (var c = 0; c < result.Columns.Count; c++) fields.Add(new Field(result.Columns[c], TypeOf(result, c), nullable: true));
        var schema = new Schema(fields, null);
        var batches = new List<RecordBatch>();
        for (var start = 0; start < Math.Max(result.Rows.Count, 1); start += batchRows)
        {
            var count = Math.Min(batchRows, result.Rows.Count - start);
            var arrays = new List<IArrowArray>();
            for (var c = 0; c < fields.Count; c++) arrays.Add(Build(fields[c].DataType, result.Rows, start, count, c));
            batches.Add(new RecordBatch(schema, arrays, Math.Max(count, 0)));
        }
        return (schema, batches);
    }

    private static IArrowType TypeOf(SsasResult result, int column)
    {
        IArrowType? type = null;
        foreach (var row in result.Rows)
        {
            if (row[column] is not { } value) continue;
            IArrowType seen = value switch
            {
                bool => BooleanType.Default,
                sbyte or byte or short or ushort or int or uint or long => Int64Type.Default,
                float or double or decimal or ulong => DoubleType.Default,
                DateTime => new TimestampType(TimeUnit.Microsecond, "UTC"),
                _ => StringType.Default,
            };
            if (type is null) type = seen;
            else if (type.TypeId != seen.TypeId) type = type.TypeId == ArrowTypeId.Int64 && seen.TypeId == ArrowTypeId.Double || type.TypeId == ArrowTypeId.Double && seen.TypeId == ArrowTypeId.Int64 ? DoubleType.Default : StringType.Default;
        }
        return type ?? StringType.Default;
    }

    private static IArrowArray Build(IArrowType type, IReadOnlyList<object?[]> rows, int start, int count, int column)
    {
        switch (type.TypeId)
        {
            case ArrowTypeId.Boolean:
            {
                var b = new BooleanArray.Builder();
                for (var r = start; r < start + count; r++) if (rows[r][column] is bool v) b.Append(v); else b.AppendNull();
                return b.Build();
            }
            case ArrowTypeId.Int64:
            {
                var b = new Int64Array.Builder();
                for (var r = start; r < start + count; r++) if (rows[r][column] is { } v) b.Append(Convert.ToInt64(v, CultureInfo.InvariantCulture)); else b.AppendNull();
                return b.Build();
            }
            case ArrowTypeId.Double:
            {
                var b = new DoubleArray.Builder();
                for (var r = start; r < start + count; r++) if (rows[r][column] is { } v) b.Append(Convert.ToDouble(v, CultureInfo.InvariantCulture)); else b.AppendNull();
                return b.Build();
            }
            case ArrowTypeId.Timestamp:
            {
                var b = new TimestampArray.Builder((TimestampType)type);
                for (var r = start; r < start + count; r++) if (rows[r][column] is DateTime v) b.Append(new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc))); else b.AppendNull();
                return b.Build();
            }
            default:
            {
                var b = new StringArray.Builder();
                for (var r = start; r < start + count; r++) if (rows[r][column] is { } v) b.Append(Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""); else b.AppendNull();
                return b.Build();
            }
        }
    }
}

/// <summary>
/// The executor of a model's Analysis Services source that is read through an ODBC proxy: the DAX the engine emits (and agent-written DAX) goes to the proxy as a query of its
/// source and the rows come back as the executor's rows, in the shape <see cref="SsasExecutor"/> gives them. Anything that is not DAX goes to the fallback executor.
/// Design: docs/odbc-proxy.md#analysis-services-through-the-proxy
/// </summary>
public sealed class ProxySsasExecutor(OdbcProxyTarget target, Func<OdbcProxyCredentials?> credentials, ISourceExecutor fallback, int commandTimeoutSeconds = 60) : ISourceExecutor
{
    public bool RunsNativeText => fallback.RunsNativeText;

    public QueryRows Execute(CompiledQuery query, int maxRows) =>
        query.Native.Dialect == "dax" ? RunDax(query.Native.Text, maxRows) : fallback.Execute(query, maxRows);

    public QueryRows ExecuteNativeText(string source, NativeQuery native, int maxRows)
    {
        if (native.Dialect != "dax") return fallback.ExecuteNativeText(source, native, maxRows);
        if (!SsasExecutor.IsDaxQuery(native.Text))
            throw new NotSupportedException("Only a DAX query (DEFINE or EVALUATE) can be run as agent-written text on an Analysis Services source.");
        return RunDax(native.Text, maxRows);
    }

    private QueryRows RunDax(string dax, int maxRows) => RunAsync(dax, maxRows).GetAwaiter().GetResult();

    private async Task<QueryRows> RunAsync(string dax, int maxRows)
    {
        var held = credentials() ?? throw new InvalidOperationException(
            $"This host holds no certificate and credential for the ODBC proxy {target.Address.Authority}, which serves the Analysis Services source '{target.Source}'.");
        await using var connection = new OdbcProxyConnection(new OdbcProxyEndpoint(target.Address, target.Certificate["sha256:".Length..]), target.Source, held.Holder, held.Credential);
        await using var result = await connection.QueryAsync(new DatabaseCommand(dax, null, TimeSpan.FromSeconds(commandTimeoutSeconds))).ConfigureAwait(false);
        var columns = result.Schema.FieldsList.Select(f => f.Name).ToList();
        var rows = new List<Dictionary<string, object?>>();
        await foreach (var batch in result.ReadBatchesAsync().ConfigureAwait(false))
        {
            for (var r = 0; r < batch.Length && rows.Count < maxRows; r++)
            {
                var row = new Dictionary<string, object?>();
                for (var c = 0; c < columns.Count; c++) row[columns[c]] = Plain(batch.Column(c) is TimestampArray stamps ? stamps.GetTimestamp(r)?.UtcDateTime : ArrowRows.Value(batch.Column(c), r));
                rows.Add(row);
            }
            if (rows.Count >= maxRows) break;
        }
        return new QueryRows(columns, rows);
    }

    /// <summary>A value as <see cref="SsasExecutor"/> gives it: whole numbers as long, a date as an ISO string.</summary>
    private static object? Plain(object? value) => value switch
    {
        null => null,
        DateTime d when d.TimeOfDay == TimeSpan.Zero => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTimeOffset d when d.TimeOfDay == TimeSpan.Zero => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        double x when x == Math.Truncate(x) && Math.Abs(x) < 1e15 => (long)x,
        _ => value,
    };
}
