using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Apache.Arrow;
using Apache.Arrow.Types;

namespace DbDataKit.Connections.Api.Database;

/// <summary>
/// A connection of the database connection API (<see cref="IDatabaseConnection"/>) as an ADO.NET connection, for code written against <see cref="DbConnection"/> that reads a database the
/// caller did not open itself: an <c>odbc</c> connection with an <c>odbc_proxy</c> section, which the Runner reads through the ODBC proxy for a task. Opening it asks
/// <paramref name="open"/> for the connection; a command's text and its parameters (<c>@name</c>) go to <see cref="IDatabaseConnection.QueryAsync"/> or
/// <see cref="IDatabaseConnection.ExecuteAsync"/> as they are, and a reader hands out the rows of the result's record batches one at a time. There are no transactions.
/// Design: DbDataRunner/README.md#how-a-sync-sets-tasks-open-their-connections
/// </summary>
/// <param name="open">Opens the connection of the connection API; called once, by the first <see cref="OpenAsync(CancellationToken)"/>.</param>
/// <param name="engine">The engine the connection reaches (<c>odbc</c>), which <see cref="DataSource"/> names.</param>
public sealed class DatabaseApiDbConnection(Func<CancellationToken, Task<IDatabaseConnection>> open, string engine) : DbConnection
{
    private IDatabaseConnection? _inner;
    private string _database = "";

    /// <summary>The open connection of the connection API.</summary>
    public IDatabaseConnection Inner => _inner ?? throw new InvalidOperationException("The connection is not open.");

    /// <summary>Always empty: the connection was opened by whoever gave it, and its address and login stay there.</summary>
    [AllowNull]
    public override string ConnectionString
    {
        get => "";
        set
        {
            if (!string.IsNullOrEmpty(value)) throw new NotSupportedException("A connection of the connection API takes no connection string: its address and login are where it was opened.");
        }
    }

    public override string Database => _database;

    public override string DataSource => engine;

    public override string ServerVersion => "";

    public override ConnectionState State => _inner is null ? ConnectionState.Closed : ConnectionState.Open;

    /// <summary>Records the name: the connection reads the database it was opened on, and a source reached through the proxy has one.</summary>
    public override void ChangeDatabase(string databaseName) => _database = databaseName ?? "";

    public override void Open() => OpenAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task OpenAsync(CancellationToken cancellationToken)
    {
        _inner ??= await open(cancellationToken).ConfigureAwait(false);
    }

    public override void Close() => CloseAsync().GetAwaiter().GetResult();

    public override async Task CloseAsync()
    {
        if (_inner is { } inner)
        {
            _inner = null;
            await inner.DisposeAsync().ConfigureAwait(false);
        }
    }

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
        throw new NotSupportedException("A connection of the connection API has no transactions.");

    protected override DbCommand CreateDbCommand() => new DatabaseApiDbCommand { Connection = this };

    protected override void Dispose(bool disposing)
    {
        if (disposing) Close();
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>A command of a <see cref="DatabaseApiDbConnection"/>: its text, its parameters by name and its timeout become a <see cref="DatabaseCommand"/>.</summary>
public sealed class DatabaseApiDbCommand : DbCommand
{
    private readonly DatabaseApiParameterCollection _parameters = new();
    private CancellationTokenSource? _running;

    [AllowNull]
    public override string CommandText { get; set; } = "";

    public override int CommandTimeout { get; set; } = 30;

    public override CommandType CommandType
    {
        get => CommandType.Text;
        set
        {
            if (value != CommandType.Text) throw new NotSupportedException("A connection of the connection API runs text commands only.");
        }
    }

    public override bool DesignTimeVisible { get; set; }

    public override UpdateRowSource UpdatedRowSource { get; set; }

    protected override DbConnection? DbConnection { get; set; }

    protected override DbParameterCollection DbParameterCollection => _parameters;

    protected override DbTransaction? DbTransaction { get; set; }

    public override void Cancel() => _running?.Cancel();

    public override void Prepare() { }

    protected override DbParameter CreateDbParameter() => new DatabaseApiParameter();

    private IDatabaseConnection Inner => (DbConnection as DatabaseApiDbConnection ?? throw new InvalidOperationException("The command has no connection of the connection API.")).Inner;

    /// <summary>The command as the connection API takes it: each parameter by its name without its sign.</summary>
    public DatabaseCommand ToDatabaseCommand()
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (DbParameter p in _parameters)
        {
            var name = p.ParameterName.TrimStart('@', ':', '$', '?');
            if (name.Length == 0) throw new InvalidOperationException("A parameter of a command of the connection API needs a name.");
            values[name] = p.Value is DBNull ? null : p.Value;
        }

        return new DatabaseCommand(CommandText, values.Count == 0 ? null : values, CommandTimeout > 0 ? TimeSpan.FromSeconds(CommandTimeout) : null);
    }

    private CancellationTokenSource Running(CancellationToken cancellationToken)
    {
        _running?.Dispose();
        _running = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        return _running;
    }

    public override int ExecuteNonQuery() => ExecuteNonQueryAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        var changed = await Inner.ExecuteAsync(ToDatabaseCommand(), Running(cancellationToken).Token).ConfigureAwait(false);
        return changed > int.MaxValue ? int.MaxValue : (int)changed;
    }

    public override object? ExecuteScalar() => ExecuteScalarAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
    {
        await using var reader = await ExecuteDbDataReaderAsync(CommandBehavior.Default, cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) && reader.FieldCount > 0 ? reader.GetValue(0) : null;
    }

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => ExecuteDbDataReaderAsync(behavior, CancellationToken.None).GetAwaiter().GetResult();

    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
    {
        var token = Running(cancellationToken).Token;
        var result = await Inner.QueryAsync(ToDatabaseCommand(), cancellationToken: token).ConfigureAwait(false);
        var reader = new DatabaseApiDataReader(result, token);
        try
        {
            await reader.FirstBatchAsync().ConfigureAwait(false);
            return reader;
        }
        catch
        {
            await reader.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _running?.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>A parameter of a <see cref="DatabaseApiDbCommand"/>: a name and a .NET value.</summary>
public sealed class DatabaseApiParameter : DbParameter
{
    public override DbType DbType { get; set; } = DbType.Object;

    public override ParameterDirection Direction
    {
        get => ParameterDirection.Input;
        set
        {
            if (value != ParameterDirection.Input) throw new NotSupportedException("A parameter of the connection API is an input.");
        }
    }

    public override bool IsNullable { get; set; } = true;

    [AllowNull]
    public override string ParameterName { get; set; } = "";

    [AllowNull]
    public override string SourceColumn { get; set; } = "";

    public override object? Value { get; set; }

    public override bool SourceColumnNullMapping { get; set; }

    public override int Size { get; set; }

    public override void ResetDbType() => DbType = DbType.Object;
}

/// <summary>The parameters of a <see cref="DatabaseApiDbCommand"/>, in the order they were added.</summary>
public sealed class DatabaseApiParameterCollection : DbParameterCollection
{
    private readonly List<DbParameter> _items = [];

    public override int Count => _items.Count;

    public override object SyncRoot => ((ICollection)_items).SyncRoot;

    public override int Add(object value)
    {
        _items.Add(Of(value));
        return _items.Count - 1;
    }

    public override void AddRange(System.Array values)
    {
        foreach (var value in values) Add(value);
    }

    public override void Clear() => _items.Clear();

    public override bool Contains(object value) => value is DbParameter p && _items.Contains(p);

    public override bool Contains(string value) => IndexOf(value) >= 0;

    public override void CopyTo(System.Array array, int index) => ((ICollection)_items).CopyTo(array, index);

    public override IEnumerator GetEnumerator() => _items.GetEnumerator();

    public override int IndexOf(object value) => value is DbParameter p ? _items.IndexOf(p) : -1;

    public override int IndexOf(string parameterName) => _items.FindIndex(p => string.Equals(p.ParameterName, parameterName, StringComparison.Ordinal));

    public override void Insert(int index, object value) => _items.Insert(index, Of(value));

    public override void Remove(object value) => _items.Remove(Of(value));

    public override void RemoveAt(int index) => _items.RemoveAt(index);

    public override void RemoveAt(string parameterName) => _items.RemoveAt(IndexOf(parameterName));

    protected override DbParameter GetParameter(int index) => _items[index];

    protected override DbParameter GetParameter(string parameterName) => _items[IndexOf(parameterName)];

    protected override void SetParameter(int index, DbParameter value) => _items[index] = value;

    protected override void SetParameter(string parameterName, DbParameter value) => _items[IndexOf(parameterName)] = value;

    private static DbParameter Of(object value) => value as DbParameter ?? throw new ArgumentException("A parameter of the connection API is a DbParameter.", nameof(value));
}

/// <summary>
/// The rows of a query of the connection API, one at a time: the current record batch is read row by row and the next is asked for when it ends, so nothing is held beyond one batch. A
/// column's value is the .NET value of its Arrow type (<see cref="ValueOf"/>).
/// </summary>
public sealed class DatabaseApiDataReader : DbDataReader
{
    private readonly IDatabaseResult _result;
    private readonly IAsyncEnumerator<RecordBatch> _batches;
    private RecordBatch? _current;
    private int _row = -1;
    private bool _pending;
    private bool _closed;

    internal DatabaseApiDataReader(IDatabaseResult result, CancellationToken cancellationToken)
    {
        _result = result;
        _batches = result.ReadBatchesAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
    }

    /// <summary>Reads the first batch that has rows, so <see cref="HasRows"/> is known before the first row is read.</summary>
    internal async Task FirstBatchAsync() => _pending = await NextBatchAsync().ConfigureAwait(false);

    private async Task<bool> NextBatchAsync()
    {
        while (await _batches.MoveNextAsync().ConfigureAwait(false))
        {
            _current = _batches.Current;
            _row = -1;
            if (_current.Length > 0) return true;
        }

        _current = null;
        return false;
    }

    public override int Depth => 0;

    public override int FieldCount => _result.Schema.FieldsList.Count;

    public override bool HasRows => _pending || _current is not null;

    public override bool IsClosed => _closed;

    public override int RecordsAffected => -1;

    public override object this[int ordinal] => GetValue(ordinal);

    public override object this[string name] => GetValue(GetOrdinal(name));

    public override bool Read() => ReadAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
    {
        if (_closed) return false;
        if (_pending)
        {
            _pending = false;
            _row = 0;
            return true;
        }

        if (_current is null) return false;
        if (_row + 1 < _current.Length)
        {
            _row++;
            return true;
        }

        if (!await NextBatchAsync().ConfigureAwait(false)) return false;
        _row = 0;
        return true;
    }

    public override bool NextResult() => false;

    public override void Close() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public override async ValueTask DisposeAsync()
    {
        if (_closed) return;
        _closed = true;
        try { await _batches.DisposeAsync().ConfigureAwait(false); }
        finally { await _result.DisposeAsync().ConfigureAwait(false); }
        await base.DisposeAsync().ConfigureAwait(false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_closed) Close();
        base.Dispose(disposing);
    }

    private object? Cell(int ordinal)
    {
        if (_current is null || _row < 0) throw new InvalidOperationException("No current row.");
        return ValueOf(_current.Column(ordinal), _row);
    }

    public override string GetName(int ordinal) => _result.Schema.GetFieldByIndex(ordinal).Name;

    public override int GetOrdinal(string name)
    {
        var fields = _result.Schema.FieldsList;
        for (var i = 0; i < fields.Count; i++)
            if (string.Equals(fields[i].Name, name, StringComparison.Ordinal)) return i;
        for (var i = 0; i < fields.Count; i++)
            if (string.Equals(fields[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
        throw new IndexOutOfRangeException($"The result has no column '{name}'.");
    }

    public override string GetDataTypeName(int ordinal)
    {
        var field = _result.Schema.GetFieldByIndex(ordinal);
        return field.Metadata is { } metadata && metadata.TryGetValue(DatabaseApi.NativeTypeKey, out var native) ? native : field.DataType.Name;
    }

    public override Type GetFieldType(int ordinal) => ClrTypeOf(_result.Schema.GetFieldByIndex(ordinal).DataType);

    public override bool IsDBNull(int ordinal) => Cell(ordinal) is null;

    public override object GetValue(int ordinal) => Cell(ordinal) ?? DBNull.Value;

    public override int GetValues(object[] values)
    {
        var n = Math.Min(values.Length, FieldCount);
        for (var i = 0; i < n; i++) values[i] = GetValue(i);
        return n;
    }

    public override bool GetBoolean(int ordinal) => Convert.ToBoolean(Cell(ordinal), CultureInfo.InvariantCulture);

    public override byte GetByte(int ordinal) => Convert.ToByte(Cell(ordinal), CultureInfo.InvariantCulture);

    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length)
    {
        var bytes = (byte[])Cell(ordinal)!;
        if (buffer is null) return bytes.Length;
        var n = (int)Math.Max(0, Math.Min(length, bytes.Length - dataOffset));
        System.Array.Copy(bytes, dataOffset, buffer, bufferOffset, n);
        return n;
    }

    public override char GetChar(int ordinal) => Convert.ToChar(Cell(ordinal), CultureInfo.InvariantCulture);

    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length)
    {
        var text = GetString(ordinal);
        if (buffer is null) return text.Length;
        var n = (int)Math.Max(0, Math.Min(length, text.Length - dataOffset));
        text.CopyTo((int)dataOffset, buffer, bufferOffset, n);
        return n;
    }

    public override DateTime GetDateTime(int ordinal) => Cell(ordinal) switch
    {
        DateTime d => d,
        DateTimeOffset o => o.UtcDateTime,
        DateOnly d => d.ToDateTime(TimeOnly.MinValue),
        var v => Convert.ToDateTime(v, CultureInfo.InvariantCulture),
    };

    public override decimal GetDecimal(int ordinal) => Convert.ToDecimal(Cell(ordinal), CultureInfo.InvariantCulture);

    public override double GetDouble(int ordinal) => Convert.ToDouble(Cell(ordinal), CultureInfo.InvariantCulture);

    public override float GetFloat(int ordinal) => Convert.ToSingle(Cell(ordinal), CultureInfo.InvariantCulture);

    public override Guid GetGuid(int ordinal) => Cell(ordinal) is Guid g ? g : Guid.Parse(GetString(ordinal));

    public override short GetInt16(int ordinal) => Convert.ToInt16(Cell(ordinal), CultureInfo.InvariantCulture);

    public override int GetInt32(int ordinal) => Convert.ToInt32(Cell(ordinal), CultureInfo.InvariantCulture);

    public override long GetInt64(int ordinal) => Convert.ToInt64(Cell(ordinal), CultureInfo.InvariantCulture);

    public override string GetString(int ordinal) => Convert.ToString(Cell(ordinal), CultureInfo.InvariantCulture) ?? "";

    public override IEnumerator GetEnumerator() => new DbEnumerator(this, closeReader: false);

    /// <summary>The .NET type a column of <paramref name="type"/> is read as by <see cref="ValueOf"/>.</summary>
    public static Type ClrTypeOf(IArrowType type) => type switch
    {
        BooleanType => typeof(bool),
        Int8Type => typeof(sbyte),
        Int16Type => typeof(short),
        Int32Type => typeof(int),
        Int64Type => typeof(long),
        UInt8Type => typeof(byte),
        UInt16Type => typeof(ushort),
        UInt32Type => typeof(uint),
        UInt64Type => typeof(ulong),
        HalfFloatType or FloatType => typeof(float),
        DoubleType => typeof(double),
        Decimal128Type or Decimal256Type => typeof(decimal),
        Date32Type or Date64Type => typeof(DateTime),
        Time32Type or Time64Type => typeof(TimeSpan),
        TimestampType t => t.Timezone is null ? typeof(DateTime) : typeof(DateTimeOffset),
        BinaryType or LargeBinaryType or FixedSizeBinaryType => typeof(byte[]),
        _ => typeof(string),
    };

    /// <summary>
    /// The value at <paramref name="row"/> of <paramref name="array"/> as .NET has it, or null: whole numbers as their own width, <c>Decimal128</c> as <see cref="decimal"/>, dates as
    /// <see cref="DateTime"/>, times as <see cref="TimeSpan"/>, a timestamp as <see cref="DateTime"/> (<see cref="DateTimeOffset"/> when it has a time zone), binary as bytes and anything else as text.
    /// </summary>
    public static object? ValueOf(IArrowArray array, int row)
    {
        if (array.IsNull(row)) return null;
        return array switch
        {
            BooleanArray a => a.GetValue(row),
            Int8Array a => a.GetValue(row),
            Int16Array a => a.GetValue(row),
            Int32Array a => a.GetValue(row),
            Int64Array a => a.GetValue(row),
            UInt8Array a => a.GetValue(row),
            UInt16Array a => a.GetValue(row),
            UInt32Array a => a.GetValue(row),
            UInt64Array a => a.GetValue(row),
            FloatArray a => a.GetValue(row),
            DoubleArray a => a.GetValue(row),
            Decimal128Array a => a.GetValue(row),
            Decimal256Array a => a.GetValue(row),
            Date32Array a => a.GetDateTime(row),
            Date64Array a => a.GetDateTime(row),
            Time32Array a => a.GetTime(row)?.ToTimeSpan(),
            Time64Array a => a.GetTime(row)?.ToTimeSpan(),
            TimestampArray a => ((TimestampType)a.Data.DataType).Timezone is null ? a.GetTimestamp(row)?.UtcDateTime : a.GetTimestamp(row),
            StringArray a => a.GetString(row),
            LargeStringArray a => a.GetString(row),
            BinaryArray a => a.GetBytes(row).ToArray(),
            _ => array.ToString(),
        };
    }
}

/// <summary>The factory of <see cref="DatabaseApiDbConnection"/>'s parameters and commands, for code that makes them through a <see cref="DbProviderFactory"/>. It makes no connection: one is opened by whoever holds it.</summary>
public sealed class DatabaseApiProviderFactory : DbProviderFactory
{
    public static DatabaseApiProviderFactory Instance { get; } = new();

    private DatabaseApiProviderFactory() { }

    public override DbCommand CreateCommand() => new DatabaseApiDbCommand();

    public override DbParameter CreateParameter() => new DatabaseApiParameter();
}
