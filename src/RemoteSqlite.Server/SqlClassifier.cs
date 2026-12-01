using System.Text.RegularExpressions;

namespace RemoteSqlite.Server;

public enum SqlOperation
{
    Read,
    Write,
    Schema
}

/// <summary>Conservative classification of a SQL statement for token permission checks.</summary>
public static class SqlClassifier
{
    private static readonly Regex CommentRegex = new(
        @"--[^\r\n]*|/\*.*?\*/",
        RegexOptions.Compiled | RegexOptions.Singleline);

    public static SqlOperation Classify(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return SqlOperation.Read;
        }

        string statement = CommentRegex.Replace(sql, " ").Trim();
        if (StartsWith(statement, "EXPLAIN"))
        {
            statement = statement["EXPLAIN".Length..].Trim();
        }

        if (StartsWith(statement, "PRAGMA"))
        {
            return SqlOperation.Read;
        }

        if (StartsWith(statement, "CREATE")
            || StartsWith(statement, "ALTER")
            || StartsWith(statement, "DROP"))
        {
            return SqlOperation.Schema;
        }

        if (StartsWith(statement, "WITH"))
        {
            if (Contains(statement, "INSERT", "UPDATE", "DELETE", "REPLACE"))
            {
                return SqlOperation.Write;
            }

            if (Contains(statement, "CREATE", "ALTER", "DROP"))
            {
                return SqlOperation.Schema;
            }

            return SqlOperation.Read;
        }

        if (StartsWith(statement, "INSERT")
            || StartsWith(statement, "UPDATE")
            || StartsWith(statement, "DELETE")
            || StartsWith(statement, "REPLACE"))
        {
            return SqlOperation.Write;
        }

        return SqlOperation.Read;
    }

    private static bool StartsWith(string statement, string keyword) =>
        statement.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)
        && (statement.Length == keyword.Length
            || !char.IsLetterOrDigit(statement[keyword.Length]));

    private static bool Contains(string statement, params string[] keywords)
    {
        foreach (string keyword in keywords)
        {
            if (Regex.IsMatch(statement, $@"\b{keyword}\b", RegexOptions.IgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
