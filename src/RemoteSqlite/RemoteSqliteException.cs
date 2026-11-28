using System.Data.Common;

namespace RemoteSqlite;

public sealed class RemoteSqliteException : DbException
{
    public RemoteSqliteException(string message, string? sqliteErrorCode = null, int nativeErrorCode = 0)
        : base(message)
    {
        SqliteErrorCode = sqliteErrorCode;
        NativeErrorCode = nativeErrorCode;
    }

    public string? SqliteErrorCode { get; }

    public int NativeErrorCode { get; }

    public override int ErrorCode => NativeErrorCode;
}
