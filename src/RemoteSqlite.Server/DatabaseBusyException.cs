namespace RemoteSqlite.Server;

public sealed class DatabaseBusyException : Exception
{
    public DatabaseBusyException(string message) : base(message)
    {
    }

    public string SqliteErrorCode => "SQLITE_BUSY";
}
