using System.Collections;
using System.Data.Common;

namespace RemoteSqlite;

public sealed class RemoteSqliteParameterCollection : DbParameterCollection
{
    private readonly List<RemoteSqliteParameter> _items = new();

    public override int Count => _items.Count;

    public override object SyncRoot => ((ICollection)_items).SyncRoot;

    public new RemoteSqliteParameter this[int index]
    {
        get => _items[index];
        set => _items[index] = value ?? throw new ArgumentNullException(nameof(value));
    }

    public new RemoteSqliteParameter this[string parameterName]
    {
        get => (RemoteSqliteParameter)GetParameter(parameterName);
        set => SetParameter(parameterName, value);
    }

    public RemoteSqliteParameter AddWithValue(string parameterName, object? value)
    {
        var parameter = new RemoteSqliteParameter(parameterName, value);
        _items.Add(parameter);
        return parameter;
    }

    public RemoteSqliteParameter Add(string parameterName, object? value) => AddWithValue(parameterName, value);

    public void Add(RemoteSqliteParameter parameter)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        _items.Add(parameter);
    }

    public override int Add(object value)
    {
        Add((RemoteSqliteParameter)value);
        return _items.Count - 1;
    }

    public override void AddRange(Array values)
    {
        ArgumentNullException.ThrowIfNull(values);
        foreach (object? value in values)
        {
            Add(value!);
        }
    }

    public override void Clear() => _items.Clear();

    public override bool Contains(object value) => value is RemoteSqliteParameter parameter && _items.Contains(parameter);

    public override bool Contains(string value) => IndexOf(value) >= 0;

    public override void CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);

    public override IEnumerator GetEnumerator() => _items.GetEnumerator();

    public override int IndexOf(object value) => value is RemoteSqliteParameter parameter ? _items.IndexOf(parameter) : -1;

    public override int IndexOf(string parameterName) => _items.FindIndex(
        item => string.Equals(item.ParameterName, parameterName, StringComparison.OrdinalIgnoreCase));

    public override void Insert(int index, object value) => _items.Insert(index, (RemoteSqliteParameter)value);

    public override void Remove(object value)
    {
        if (value is RemoteSqliteParameter parameter)
        {
            _items.Remove(parameter);
        }
    }

    public override void RemoveAt(int index) => _items.RemoveAt(index);

    public override void RemoveAt(string parameterName)
    {
        int index = IndexOf(parameterName);
        if (index < 0)
        {
            throw new IndexOutOfRangeException($"No parameter named '{parameterName}' exists.");
        }

        _items.RemoveAt(index);
    }

    protected override DbParameter GetParameter(int index) => _items[index];

    protected override DbParameter GetParameter(string parameterName)
    {
        int index = IndexOf(parameterName);
        if (index < 0)
        {
            throw new IndexOutOfRangeException($"No parameter named '{parameterName}' exists.");
        }

        return _items[index];
    }

    protected override void SetParameter(int index, DbParameter value) =>
        _items[index] = (RemoteSqliteParameter)value;

    protected override void SetParameter(string parameterName, DbParameter value)
    {
        ArgumentNullException.ThrowIfNull(value);

        int index = IndexOf(parameterName);
        if (index < 0)
        {
            _items.Add((RemoteSqliteParameter)value);
        }
        else
        {
            _items[index] = (RemoteSqliteParameter)value;
        }
    }
}
