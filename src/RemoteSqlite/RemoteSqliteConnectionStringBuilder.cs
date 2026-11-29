using System.Globalization;
using System.Text;

namespace RemoteSqlite;

public enum RemoteSqliteTransportKind
{
    Local,
    Tcp,
    Pipe
}

/// <summary>EF Core query splitting selected through the connection string.</summary>
public enum RemoteSqliteQuerySplitting
{
    Auto,
    Single,
    Split
}

/// <summary>
/// Parses both RemoteSqlite connection strings and plain SQLite ones:
/// Transport=tcp;Server=miohost;Port=5555;Database=app.db;Token=xxxx
/// Transport=pipe;Server=miohost;PipeName=remotesqlite;Database=app.db
/// Transport=Local;Data Source=C:\data\app.db
/// Data Source=C:\data\app.db;Mode=ReadWrite
/// C:\data\app.db
/// </summary>
public sealed class RemoteSqliteConnectionStringBuilder
{
    /// <summary>Used when the string does not contain a Transport keyword and no remote keyword.</summary>
    public string Transport { get; set; } = "local";

    public string Server { get; set; } = "localhost";
    public int Port { get; set; } = 5555;
    public string PipeName { get; set; } = "remotesqlite";
    public string Database { get; set; } = string.Empty;
    public string? User { get; set; }
    public string? Password { get; set; }
    public string? Token { get; set; }
    public int ConnectTimeout { get; set; } = 5;

    /// <summary>Client-only option: tells EF Core how to translate queries with multiple collections.</summary>
    public RemoteSqliteQuerySplitting QuerySplitting { get; set; } = RemoteSqliteQuerySplitting.Auto;

    /// <summary>SQLite keywords that are not RemoteSqlite keywords, forwarded to Microsoft.Data.Sqlite.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> SqliteOptions { get; private set; } =
        Array.Empty<KeyValuePair<string, string>>();

    /// <summary>The original SQLite connection string to hand to the shared engine in local mode.</summary>
    public string SqliteConnectionString { get; private set; } = string.Empty;

    public bool WasTransportExplicit { get; private set; }

    public RemoteSqliteTransportKind Kind => Transport.ToLowerInvariant() switch
    {
        "local" => RemoteSqliteTransportKind.Local,
        "pipe" => RemoteSqliteTransportKind.Pipe,
        _ => RemoteSqliteTransportKind.Tcp
    };

    public bool IsLocal => Kind == RemoteSqliteTransportKind.Local;

    public static RemoteSqliteConnectionStringBuilder Parse(string? connectionString)
    {
        var builder = new RemoteSqliteConnectionStringBuilder();
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return builder;
        }

        string raw = connectionString.Trim();
        if (!raw.Contains('=', StringComparison.Ordinal))
        {
            // Original SQLite connection strings containing only the file path.
            builder.Database = raw;
            builder.SqliteConnectionString = $"Data Source={raw}";
            return builder;
        }

        var options = new List<KeyValuePair<string, string>>();
        bool remoteKeyword = false;

        foreach (string fragment in raw.Split(';'))
        {
            if (string.IsNullOrWhiteSpace(fragment))
            {
                continue;
            }

            int separator = fragment.IndexOf('=', StringComparison.Ordinal);
            if (separator < 0)
            {
                throw new ArgumentException($"Invalid connection string fragment '{fragment}'. Expected Key=Value.", nameof(connectionString));
            }

            string key = fragment[..separator].Trim().Replace(" ", string.Empty, StringComparison.Ordinal);
            string value = fragment[(separator + 1)..].Trim();

            switch (key.ToLowerInvariant())
            {
                case "transport":
                    builder.Transport = value;
                    builder.WasTransportExplicit = true;
                    break;
                case "server":
                case "host":
                    builder.Server = value;
                    remoteKeyword = true;
                    break;
                case "port":
                    builder.Port = int.Parse(value, CultureInfo.InvariantCulture);
                    remoteKeyword = true;
                    break;
                case "pipename":
                    builder.PipeName = value;
                    remoteKeyword = true;
                    break;
                case "database":
                case "datasource":
                    builder.Database = value;
                    break;
                case "user":
                case "userid":
                    builder.User = value;
                    remoteKeyword = true;
                    break;
                case "password":
                    builder.Password = value;
                    break;
                case "token":
                    builder.Token = value;
                    remoteKeyword = true;
                    break;
                case "connecttimeout":
                    builder.ConnectTimeout = int.Parse(value, CultureInfo.InvariantCulture);
                    remoteKeyword = true;
                    break;
                case "querysplitting":
                    builder.QuerySplitting = value.ToLowerInvariant() switch
                    {
                        "auto" => RemoteSqliteQuerySplitting.Auto,
                        "single" => RemoteSqliteQuerySplitting.Single,
                        "split" => RemoteSqliteQuerySplitting.Split,
                        _ => throw new ArgumentException(
                            $"Unsupported QuerySplitting value '{value}'. Use Auto, Single or Split.",
                            nameof(connectionString))
                    };
                    break;
                default:
                    options.Add(new KeyValuePair<string, string>(key, value));
                    break;
            }
        }

        if (!builder.WasTransportExplicit)
        {
            // Strings that only describe a file keep working as plain SQLite strings.
            // Strings with remote keywords keep the old TCP default.
            builder.Transport = remoteKeyword ? "tcp" : "local";
        }

        if (!builder.Transport.Equals("tcp", StringComparison.OrdinalIgnoreCase)
            && !builder.Transport.Equals("pipe", StringComparison.OrdinalIgnoreCase)
            && !builder.Transport.Equals("local", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(
                $"Transport '{builder.Transport}' is not supported. Use 'tcp', 'pipe' or 'local'.");
        }

        if (builder.Kind == RemoteSqliteTransportKind.Tcp && builder.Port is < 1 or > 65535)
        {
            throw new ArgumentException("Port must be between 1 and 65535.", nameof(connectionString));
        }

        if (builder.Kind == RemoteSqliteTransportKind.Pipe && string.IsNullOrWhiteSpace(builder.PipeName))
        {
            throw new ArgumentException("PipeName is required when Transport=pipe.", nameof(connectionString));
        }

        if (builder.Kind != RemoteSqliteTransportKind.Local && options.Count > 0)
        {
            throw new ArgumentException(
                $"Unknown connection string key '{options[0].Key}'.", nameof(connectionString));
        }

        var sqliteParts = new List<string>();
        if (!string.IsNullOrEmpty(builder.Database))
        {
            sqliteParts.Add($"Data Source={builder.Database}");
        }

        if (builder.Password is not null)
        {
            sqliteParts.Add($"Password={builder.Password}");
        }

        foreach (KeyValuePair<string, string> option in options)
        {
            sqliteParts.Add($"{option.Key}={option.Value}");
        }

        builder.SqliteOptions = options;
        builder.SqliteConnectionString = string.Join(";", sqliteParts);
        return builder;
    }

    public override string ToString()
    {
        var text = new StringBuilder();
        if (WasTransportExplicit || !IsLocal)
        {
            Append(text, "Transport", Transport);
        }

        if (!IsLocal)
        {
            Append(text, "Server", Server);
            Append(text, "Port", Port.ToString(CultureInfo.InvariantCulture));
            if (Kind == RemoteSqliteTransportKind.Pipe)
            {
                Append(text, "PipeName", PipeName);
            }
        }

        Append(text, IsLocal ? "Data Source" : "Database", Database);
        if (!IsLocal)
        {
            Append(text, "User", User);
            Append(text, "Password", Password);
            Append(text, "Token", Token);
            Append(text, "ConnectTimeout", ConnectTimeout.ToString(CultureInfo.InvariantCulture));
        }

        if (QuerySplitting != RemoteSqliteQuerySplitting.Auto)
        {
            Append(text, "QuerySplitting", QuerySplitting.ToString());
        }

        foreach (KeyValuePair<string, string> option in SqliteOptions)
        {
            Append(text, option.Key, option.Value);
        }

        return text.ToString();
    }

    private static void Append(StringBuilder text, string key, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        if (text.Length > 0)
        {
            text.Append(';');
        }

        text.Append(key).Append('=').Append(value);
    }
}
