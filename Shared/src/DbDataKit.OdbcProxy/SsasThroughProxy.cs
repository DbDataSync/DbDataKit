using System.Globalization;
using Apache.Arrow;
using Apache.Arrow.Types;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Semantic;
using DbDataKit.Semantic.Abstractions;
using DbDataKit.Semantic.Ssas;

namespace DbDataKit.OdbcProxy;

/// <summary>
/// An Analysis Services source of a proxy as a model's connection names it: <c>proxy=&lt;joined proxy&gt;;source=&lt;name&gt;</c>. The proxy is named as the
/// console lists it (its name, or its instance id), and the caller finds its address and the peer its certificate names in the list of joined proxies the
/// console publishes with the trust policy (<see cref="DbDataKit.Trust.JoinedProxy.Find"/>). A connection that still gives the proxy's address, its group or
/// the pin of its certificate is refused naming the key.
/// Design: docs/odbc-proxy.md#analysis-services-through-the-proxy
/// </summary>
public sealed record OdbcProxyTarget(string Proxy, string Source)
{
    public const string Key = "proxy=";

    /// <summary>True when the text names a proxy (it starts with <c>proxy=</c>); <see cref="Parse"/> says whether it names one that reads.</summary>
    public static bool IsProxy(string connection) => connection.TrimStart().StartsWith(Key, StringComparison.OrdinalIgnoreCase);

    /// <summary>The target the text names; a <see cref="FormatException"/> naming the key when it does not read.</summary>
    public static OdbcProxyTarget Parse(string connection)
    {
        string? proxy = null, source = null;
        foreach (var part in connection.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = part.IndexOf('=');
            if (at <= 0) throw new FormatException($"'{part.Trim()}' is not a key=value part of a proxy connection (proxy=<joined proxy>;source=<name>).");
            var (key, value) = (part[..at].Trim().ToLowerInvariant(), part[(at + 1)..].Trim());
            switch (key)
            {
                case "proxy": proxy = value; break;
                case "source": source = value; break;
                case "group":
                case "certificate":
                    throw new FormatException($"`{key}` is no longer read in a proxy connection: name the joined proxy with proxy=<name> (its name on the console's Servers page), and the Gateway takes its address and its certificate from the console's list of joined proxies. Remove `{key}`.");
                default: throw new FormatException($"`{key}` is not a part of a proxy connection (proxy, source).");
            }
        }
        if (string.IsNullOrWhiteSpace(proxy)) throw new FormatException("`proxy` names the joined proxy (proxy=<name>), as the console's Servers page lists it.");
        if (proxy.Contains("://", StringComparison.Ordinal) || proxy.Contains(':', StringComparison.Ordinal) || proxy.Contains('/', StringComparison.Ordinal))
            throw new FormatException($"`proxy` is no longer an address ({proxy}): name the joined proxy with proxy=<name> (its name on the console's Servers page), and the Gateway takes its address from the console's list of joined proxies.");
        if (string.IsNullOrWhiteSpace(source)) throw new FormatException("`source` names the source on the proxy (source=<name>).");
        return new OdbcProxyTarget(proxy, source);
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
/// <param name="target">The joined proxy and the source the model's connection names.</param>
/// <param name="client">This host's suite client, which presents its suite certificate to the proxy; null when it has not joined a console.</param>
/// <param name="proxies">The joined proxies of the policy this host holds; null when it holds none.</param>
/// <param name="fallback">The executor of what is not DAX.</param>
/// <param name="commandTimeoutSeconds">How long a query may run on the proxy.</param>
/// <param name="onBehalfOf">The person the query runs for, which the proxy writes into its audit; null names none.</param>
public sealed class ProxySsasExecutor(OdbcProxyTarget target, Func<DbDataKit.Trust.SuiteClient?> client, Func<IReadOnlyList<DbDataKit.Trust.JoinedProxy>?> proxies, ISourceExecutor fallback,
    int commandTimeoutSeconds = 60, string? onBehalfOf = null) : ISourceExecutor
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
        var caller = client() ?? throw new InvalidOperationException(
            $"This host holds no suite certificate to call the ODBC proxy '{target.Proxy}' with, which serves the Analysis Services source '{target.Source}': it has not joined a console.");
        var (proxy, problem) = DbDataKit.Trust.JoinedProxy.Find(proxies(), target.Proxy);
        if (proxy is null)
            throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.NotFound, OdbcProxyEndpoint.UnknownProxy),
                $"The Analysis Services source '{target.Source}' is read through the ODBC proxy '{target.Proxy}', and {problem}.");
        await using var connection = await OdbcProxyConnection.OpenAsync(caller, OdbcProxyEndpoint.Of(proxy), target.Source, onBehalfOf: onBehalfOf).ConfigureAwait(false);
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
