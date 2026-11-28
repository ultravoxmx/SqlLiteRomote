namespace RemoteSqlite.Protocol;

public class ProtocolException : Exception
{
    public ProtocolException(string message) : base(message)
    {
    }

    public ProtocolException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

public sealed class UnsupportedProtocolVersionException : ProtocolException
{
    public UnsupportedProtocolVersionException(int version)
        : base($"Protocol version {version} is not supported. Expected version {ProtocolConstants.CurrentVersion}.")
    {
        Version = version;
    }

    public int Version { get; }
}
