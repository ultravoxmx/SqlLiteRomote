using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Data.Sqlite;
using RemoteSqlite;

namespace RemoteSqlite.EntityFrameworkCore;

public static class RemoteSqliteDbContextOptionsExtensions
{
    /// <summary>
    /// Configures EF Core to use a RemoteSqlite connection and replaces the SQLite
    /// database creator, which casts the connection to SqliteConnection.
    /// </summary>
    public static DbContextOptionsBuilder UseRemoteSqlite(
        this DbContextOptionsBuilder optionsBuilder,
        string connectionString,
        Action<SqliteDbContextOptionsBuilder>? sqliteOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        RemoteSqliteQuerySplitting splitting =
            RemoteSqliteConnectionStringBuilder.Parse(connectionString).QuerySplitting;

        return optionsBuilder
            .UseSqlite(
                new RemoteSqliteConnection { ConnectionString = connectionString },
                sqlite =>
                {
                    // The connection string is the configuration: no EF code needed in the DbContext.
                    if (splitting == RemoteSqliteQuerySplitting.Split)
                    {
                        sqlite.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
                    }
                    else if (splitting == RemoteSqliteQuerySplitting.Single)
                    {
                        sqlite.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery);
                    }

                    sqliteOptionsAction?.Invoke(sqlite);
                })
            .ReplaceService<IRelationalDatabaseCreator, RemoteSqliteDatabaseCreator>();
    }
}

/// <summary>
/// Relational database creator that uses only DbConnection/DbCommand. The SQLite
/// implementation inspects the connection string with SqliteConnectionStringBuilder and
/// therefore fails on Transport/Port/PipeName keywords.
/// </summary>
public sealed class RemoteSqliteDatabaseCreator : RelationalDatabaseCreator
{
    public RemoteSqliteDatabaseCreator(RelationalDatabaseCreatorDependencies dependencies)
        : base(dependencies)
    {
    }

    /// <summary>
    /// In local mode the file really exists on this machine; in remote mode opening the
    /// connection creates/attaches the database on the server, so it is always present.
    /// </summary>
    public override bool Exists()
    {
        var (isLocal, path) = GetLocalDatabase();
        return !isLocal || File.Exists(path);
    }

    /// <summary>Both modes create the file when the connection is opened (ReadWriteCreate).</summary>
    public override void Create()
    {
    }

    /// <summary>
    /// In local mode the file belongs to this process and can be deleted, just like with
    /// UseSqlite. In remote mode deleting the server's file is not supported.
    /// </summary>
    public override void Delete()
    {
        var (isLocal, path) = GetLocalDatabase();
        if (!isLocal)
        {
            throw new NotSupportedException("EnsureDeleted is not supported for a remote database.");
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        // Microsoft.Data.Sqlite keeps closed connections in a pool; release them so the
        // file can actually be removed on Windows.
        SqliteConnection.ClearAllPools();
        DeleteIfExists(path);
        DeleteIfExists(path + "-wal");
        DeleteIfExists(path + "-shm");
    }

    private (bool IsLocal, string Path) GetLocalDatabase()
    {
        if (Dependencies.Connection.DbConnection is RemoteSqliteConnection { IsLocal: true } connection)
        {
            return (true, connection.LocalDatabasePath);
        }

        return (false, string.Empty);
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public override bool HasTables()
    {
        var relationalConnection = Dependencies.Connection;
        if (relationalConnection.DbConnection.State != ConnectionState.Open)
        {
            relationalConnection.Open();
        }

        using DbCommand command = relationalConnection.DbConnection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table'";
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }
}
