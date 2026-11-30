using System.Text.Json;

namespace RemoteSqlite.Security;

/// <summary>
/// Remembers the thumbprint of the certificate created by RemoteSqlite so setup, repair and
/// removal never touch certificates belonging to other applications.
/// </summary>
public sealed class ManagedCertificateRegistry
{
    private readonly string _path;

    public ManagedCertificateRegistry(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, "managed-certificate.json");
    }

    public string? Thumbprint { get; private set; }

    public void Load()
    {
        if (!File.Exists(_path))
        {
            Thumbprint = null;
            return;
        }

        try
        {
            using FileStream stream = File.OpenRead(_path);
            ManagedCertificateRecord? record =
                JsonSerializer.Deserialize<ManagedCertificateRecord>(stream);
            Thumbprint = Normalize(record?.Thumbprint);
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            Thumbprint = null;
        }
    }

    public void Save(string thumbprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(thumbprint);
        Thumbprint = Normalize(thumbprint)!;

        var record = new ManagedCertificateRecord(Thumbprint, DateTimeOffset.UtcNow);
        string json = JsonSerializer.Serialize(record);
        File.WriteAllText(_path, json);
    }

    public void Clear()
    {
        Thumbprint = null;
        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();

    private sealed record ManagedCertificateRecord(string Thumbprint, DateTimeOffset CreatedAtUtc);
}
