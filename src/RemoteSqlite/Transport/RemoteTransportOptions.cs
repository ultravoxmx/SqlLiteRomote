namespace RemoteSqlite.Transport;

/// <summary>Normalized parameters passed to a transport by the connection.</summary>
public sealed record RemoteTransportOptions(
    string Host,
    int Port,
    string PipeName,
    TimeSpan Timeout);
