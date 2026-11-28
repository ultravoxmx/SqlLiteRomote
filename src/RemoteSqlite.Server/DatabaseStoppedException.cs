namespace RemoteSqlite.Server;

public sealed class DatabaseStoppedException : Exception
{
    public DatabaseStoppedException(string message) : base(message)
    {
    }

    public string ErrorCode => "DATABASE_STOPPED";
}
