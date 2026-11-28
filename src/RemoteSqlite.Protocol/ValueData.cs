using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RemoteSqlite.Protocol;

/// <summary>
/// Tagged JSON representation of a value. Blobs travel as base64 and dates as ISO 8601 text,
/// so the receiving side always knows how to reconstruct the original CLR value.
/// </summary>
public enum ValueKind
{
    Null,
    Integer,
    Real,
    Text,
    Blob,
    DateTime,
    Boolean
}

public sealed class ValueData
{
    [JsonPropertyName("kind")]
    public ValueKind Kind { get; set; }

    [JsonPropertyName("value")]
    public object? Value { get; set; }

    public static ValueData Null { get; } = new() { Kind = ValueKind.Null };

    public static ValueData Create(object? value) => value switch
    {
        null or DBNull => Null,
        byte[] bytes => new ValueData { Kind = ValueKind.Blob, Value = Convert.ToBase64String(bytes) },
        DateTime dateTime => new ValueData { Kind = ValueKind.DateTime, Value = dateTime.ToString("O", CultureInfo.InvariantCulture) },
        DateTimeOffset dateTimeOffset => new ValueData { Kind = ValueKind.DateTime, Value = dateTimeOffset.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) },
        bool boolean => new ValueData { Kind = ValueKind.Boolean, Value = boolean },
        long integer => new ValueData { Kind = ValueKind.Integer, Value = integer },
        int integer => new ValueData { Kind = ValueKind.Integer, Value = (long)integer },
        short integer => new ValueData { Kind = ValueKind.Integer, Value = (long)integer },
        sbyte integer => new ValueData { Kind = ValueKind.Integer, Value = (long)integer },
        byte integer => new ValueData { Kind = ValueKind.Integer, Value = (long)integer },
        ushort integer => new ValueData { Kind = ValueKind.Integer, Value = (long)integer },
        uint integer => new ValueData { Kind = ValueKind.Integer, Value = (long)integer },
        ulong integer => new ValueData { Kind = ValueKind.Integer, Value = (long)integer },
        double real => new ValueData { Kind = ValueKind.Real, Value = real },
        float real => new ValueData { Kind = ValueKind.Real, Value = (double)real },
        decimal number => new ValueData { Kind = ValueKind.Text, Value = number.ToString(CultureInfo.InvariantCulture) },
        string text => new ValueData { Kind = ValueKind.Text, Value = text },
        char character => new ValueData { Kind = ValueKind.Text, Value = character.ToString() },
        Guid guid => new ValueData { Kind = ValueKind.Text, Value = guid.ToString("D", CultureInfo.InvariantCulture) },
        TimeSpan timeSpan => new ValueData { Kind = ValueKind.Text, Value = timeSpan.ToString() },
        _ => new ValueData { Kind = ValueKind.Text, Value = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty }
    };

    public object ToObject() => Kind switch
    {
        ValueKind.Null => DBNull.Value,
        ValueKind.Integer => ReadInt64(),
        ValueKind.Real => ReadDouble(),
        ValueKind.Text => ReadText(),
        ValueKind.Blob => Convert.FromBase64String(ReadText()),
        ValueKind.DateTime => DateTime.Parse(ReadText(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        ValueKind.Boolean => ReadBoolean(),
        _ => throw new ProtocolException($"Unknown value kind '{Kind}'.")
    };

    private long ReadInt64() => Value switch
    {
        long number => number,
        JsonElement element => element.GetInt64(),
        _ => Convert.ToInt64(Value, CultureInfo.InvariantCulture)
    };

    private double ReadDouble() => Value switch
    {
        double number => number,
        JsonElement element => element.GetDouble(),
        _ => Convert.ToDouble(Value, CultureInfo.InvariantCulture)
    };

    private bool ReadBoolean() => Value switch
    {
        bool boolean => boolean,
        JsonElement element => element.GetBoolean(),
        _ => Convert.ToBoolean(Value, CultureInfo.InvariantCulture)
    };

    private string ReadText() => Value switch
    {
        string text => text,
        JsonElement element => element.GetString() ?? string.Empty,
        _ => Convert.ToString(Value, CultureInfo.InvariantCulture) ?? string.Empty
    };
}
