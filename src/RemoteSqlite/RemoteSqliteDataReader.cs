using System.Collections;
using System.Data;
using System.Data.Common;
using System.Globalization;
using RemoteSqlite.Protocol;

namespace RemoteSqlite;

/// <summary>
/// Reads rows streamed from the server in blocks: schema, one or more row blocks, end-of-data.
/// </summary>
public sealed class RemoteSqliteDataReader : DbDataReader
{
    private readonly RemoteSqliteConnection _connection;
    private readonly ColumnInfo[] _columns;
    private readonly Dictionary<string, int> _ordinals;
    private readonly Type[] _types;
    private readonly int _commandTimeout;
    private readonly CommandBehavior _behavior;

    private List<List<ValueData>> _rows = new();
    private int _rowIndex = -1;
    private int _rowCount;
    private bool _endOfData;
    private bool _closed;

    internal RemoteSqliteDataReader(
        RemoteSqliteConnection connection,
        RemoteSqliteCommand command,
        IReadOnlyList<ColumnInfo> columns,
        int commandTimeout,
        CommandBehavior behavior)
    {
        _connection = connection;
        _commandTimeout = commandTimeout;
        _behavior = behavior;
        _columns = columns.ToArray();
        _ordinals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        _types = new Type[_columns.Length];

        for (int index = 0; index < _columns.Length; index++)
        {
            _ordinals.TryAdd(_columns[index].Name, index);
            _types[index] = ResolveType(_columns[index].ClrTypeName);
        }

        _ = command;
    }

    public override int Depth => 0;

    public override int FieldCount => _columns.Length;

    public override int VisibleFieldCount => _columns.Length;

    public override bool HasRows => _rows.Count > 0 || _rowCount > 0;

    public override bool IsClosed => _closed;

    public override int RecordsAffected => 0;

    public override object this[int ordinal] => GetValue(ordinal);

    public override object this[string name] => GetValue(GetOrdinal(name));

    public override string GetName(int ordinal) => Column(ordinal).Name;

    public override string GetDataTypeName(int ordinal) => Column(ordinal).DataTypeName;

    public override Type GetFieldType(int ordinal) => _types[ordinal];

    public override int GetOrdinal(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_ordinals.TryGetValue(name, out int ordinal))
        {
            return ordinal;
        }

        throw new IndexOutOfRangeException($"No column named '{name}' exists.");
    }

    public override object GetValue(int ordinal) => CurrentValue(ordinal);

    public override T GetFieldValue<T>(int ordinal)
    {
        object value = CurrentValue(ordinal);
        if (value is T typed)
        {
            return typed;
        }

        if (value is DBNull)
        {
            Type target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
            if (target.IsValueType && Nullable.GetUnderlyingType(typeof(T)) is null)
            {
                throw new InvalidCastException($"Cannot convert a NULL value to {typeof(T)}.");
            }

            return default!;
        }

        return ConvertValue<T>(value);
    }

    public override Task<T> GetFieldValueAsync<T>(int ordinal, CancellationToken cancellationToken) =>
        Task.FromResult(GetFieldValue<T>(ordinal));

    private static T ConvertValue<T>(object value)
    {
        Type target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        object converted;

        if (target == typeof(DateTime) && value is string dateText)
        {
            converted = DateTime.Parse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        }
        else if (target == typeof(Guid) && value is string guidText)
        {
            converted = Guid.Parse(guidText);
        }
        else if (target == typeof(TimeSpan) && value is string timeSpanText)
        {
            converted = TimeSpan.Parse(timeSpanText, CultureInfo.InvariantCulture);
        }
        else if (target == typeof(bool) && value is long integer)
        {
            converted = integer != 0;
        }
        else if (target.IsEnum)
        {
            converted = Enum.Parse(target, value.ToString()!, ignoreCase: true);
        }
        else
        {
            converted = Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
        }

        return (T)converted;
    }

    public override int GetValues(object[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        ThrowIfClosed();
        EnsureCurrentRow();

        int count = Math.Min(values.Length, _rows[_rowIndex].Count);
        for (int index = 0; index < count; index++)
        {
            values[index] = _rows[_rowIndex][index].ToObject();
        }

        return count;
    }

    public override bool IsDBNull(int ordinal) => CurrentValue(ordinal) is DBNull;

    public override bool GetBoolean(int ordinal)
    {
        object value = CurrentValue(ordinal);
        return value is long integer
            ? integer != 0
            : Convert.ToBoolean(value, CultureInfo.InvariantCulture);
    }

    public override byte GetByte(int ordinal) => Convert.ToByte(CurrentValue(ordinal));

    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length)
    {
        object value = CurrentValue(ordinal);
        if (value is DBNull)
        {
            return 0;
        }

        byte[] bytes = (byte[])value;
        if (buffer is null)
        {
            return bytes.Length;
        }

        if (dataOffset < 0 || dataOffset > bytes.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(dataOffset));
        }

        if (bufferOffset < 0 || bufferOffset >= buffer.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(bufferOffset));
        }

        int count = Math.Min(length, bytes.Length - (int)dataOffset);
        count = Math.Min(count, buffer.Length - bufferOffset);
        if (count > 0)
        {
            Buffer.BlockCopy(bytes, (int)dataOffset, buffer, bufferOffset, count);
        }

        return count;
    }

    public override char GetChar(int ordinal) => Convert.ToChar(CurrentValue(ordinal));

    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length)
    {
        object value = CurrentValue(ordinal);
        if (value is DBNull)
        {
            return 0;
        }

        string text = (string)value;
        if (buffer is null)
        {
            return text.Length;
        }

        if (dataOffset < 0 || dataOffset > text.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(dataOffset));
        }

        if (bufferOffset < 0 || bufferOffset >= buffer.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(bufferOffset));
        }

        int count = Math.Min(length, text.Length - (int)dataOffset);
        count = Math.Min(count, buffer.Length - bufferOffset);
        if (count > 0)
        {
            text.CopyTo((int)dataOffset, buffer, bufferOffset, count);
        }

        return count;
    }

    public override DateTime GetDateTime(int ordinal)
    {
        object value = CurrentValue(ordinal);
        return value is DateTime dateTime
            ? dateTime
            : DateTime.Parse((string)value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    }

    public override decimal GetDecimal(int ordinal) =>
        Convert.ToDecimal(CurrentValue(ordinal), CultureInfo.InvariantCulture);

    public override double GetDouble(int ordinal) => Convert.ToDouble(CurrentValue(ordinal));

    public override float GetFloat(int ordinal) => Convert.ToSingle(CurrentValue(ordinal));

    public override Guid GetGuid(int ordinal)
    {
        object value = CurrentValue(ordinal);
        return value is Guid guid ? guid : Guid.Parse(Convert.ToString(value)!);
    }

    public override short GetInt16(int ordinal) => Convert.ToInt16(CurrentValue(ordinal));

    public override int GetInt32(int ordinal) => Convert.ToInt32(CurrentValue(ordinal));

    public override long GetInt64(int ordinal) => Convert.ToInt64(CurrentValue(ordinal));

    public override string GetString(int ordinal) => (string)CurrentValue(ordinal);

    public override IEnumerator GetEnumerator() => new DbEnumerator(this, false);

    public override bool NextResult() => false;

    public override bool Read() => ReadAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
    {
        ThrowIfClosed();
        if (_endOfData)
        {
            return false;
        }

        if (_rowIndex + 1 < _rows.Count)
        {
            _rowIndex++;
            return true;
        }

        using CancellationTokenSource timeout = CreateTimeoutSource(cancellationToken);
        while (true)
        {
            ProtocolMessage message = await _connection.ReadForActiveReaderAsync(this, timeout.Token).ConfigureAwait(false);
            switch (message)
            {
                case RowBlockResponse block:
                    if (block.Rows.Count == 0)
                    {
                        continue;
                    }

                    _rows = block.Rows;
                    _rowIndex = 0;
                    return true;

                case EndOfDataResponse end:
                    FinishReading(end.RowCount);
                    return false;

                default:
                    throw new ProtocolException($"Unexpected message '{message.GetType().Name}' while reading rows.");
            }
        }
    }

    public override void Close() => CloseAsync().GetAwaiter().GetResult();

    public override async Task CloseAsync()
    {
        if (_closed)
        {
            return;
        }

        try
        {
            if (!_endOfData)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(_commandTimeout, 5)));
                while (true)
                {
                    ProtocolMessage message = await _connection.ReadForActiveReaderAsync(this, timeout.Token).ConfigureAwait(false);
                    switch (message)
                    {
                        case EndOfDataResponse end:
                            FinishReading(end.RowCount);
                            break;
                        case RowBlockResponse:
                            continue;
                        default:
                            throw new ProtocolException($"Unexpected message '{message.GetType().Name}' while closing the reader.");
                    }

                    break;
                }
            }
        }
        catch (Exception exception) when (exception is not ObjectDisposedException)
        {
            // A broken channel must not prevent cleanup of the connection's request gate.
        }
        finally
        {
            _endOfData = true;
            _closed = true;
            _connection.ReleaseReader(this);

            if ((_behavior & CommandBehavior.CloseConnection) != 0)
            {
                await _connection.CloseAsync().ConfigureAwait(false);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_closed)
        {
            Close();
        }

        base.Dispose(disposing);
    }

    private void FinishReading(int rowCount)
    {
        _rowCount = rowCount;
        _endOfData = true;
        _rows.Clear();
        _rowIndex = -1;
        _connection.ReleaseReader(this);
    }

    private ColumnInfo Column(int ordinal)
    {
        if ((uint)ordinal >= (uint)_columns.Length)
        {
            throw new IndexOutOfRangeException(nameof(ordinal));
        }

        return _columns[ordinal];
    }

    private object CurrentValue(int ordinal)
    {
        ThrowIfClosed();
        EnsureCurrentRow();
        if ((uint)ordinal >= (uint)_rows[_rowIndex].Count)
        {
            throw new IndexOutOfRangeException(nameof(ordinal));
        }

        return _rows[_rowIndex][ordinal].ToObject();
    }

    private void EnsureCurrentRow()
    {
        if (_rowIndex < 0 || _rowIndex >= _rows.Count)
        {
            throw new InvalidOperationException("The data reader is not positioned on a row. Call Read first.");
        }
    }

    private void ThrowIfClosed()
    {
        if (_closed)
        {
            throw new InvalidOperationException("The data reader is closed.");
        }
    }

    private CancellationTokenSource CreateTimeoutSource(CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (_commandTimeout > 0)
        {
            source.CancelAfter(TimeSpan.FromSeconds(_commandTimeout));
        }

        return source;
    }

    private static Type ResolveType(string? assemblyQualifiedName)
    {
        if (string.IsNullOrEmpty(assemblyQualifiedName))
        {
            return typeof(object);
        }

        return Type.GetType(assemblyQualifiedName, throwOnError: false) ?? typeof(object);
    }
}
