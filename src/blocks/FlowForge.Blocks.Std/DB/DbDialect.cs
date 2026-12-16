using System.Data.Common;

namespace FlowForge.Blocks.Std;

internal enum DbDialect
{
    Postgres,
    Sqlite,
    Mssql,
    Other,
}

/// <summary>Диалект-диспетчеризация DB-блоков (§4.14): SQL-текст зависит от провайдера.
/// Идентификаторы всегда экранируются (анти-инъекция §4.14).</summary>
internal static class DbDialectExtensions
{
    public static DbDialect DialectOf(string provider) => provider.ToLowerInvariant() switch
    {
        "postgres" or "postgresql" or "npgsql" => DbDialect.Postgres,
        "sqlite" => DbDialect.Sqlite,
        "mssql" or "sqlserver" => DbDialect.Mssql,
        _ => DbDialect.Other,
    };

    public static string QuoteIdentifier(this DbDialect dialect, string name)
        => dialect switch
        {
            DbDialect.Postgres or DbDialect.Sqlite => "\"" + name.Replace("\"", "\"\"") + "\"",
            DbDialect.Mssql => "[" + name.Replace("]", "]]") + "]",
            _ => name,
        };

    /// <summary>Каталог таблиц: sqlite → sqlite_master, pg → information_schema, mssql → INFORMATION_SCHEMA.</summary>
    public static string TablesExistsSql(this DbDialect dialect, string table)
        => dialect switch
        {
            DbDialect.Sqlite => $"SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name = @table",
            _ => $"SELECT COUNT(*) FROM information_schema.tables WHERE table_name = @table",
        };

    /// <summary>Deadlock/serialization-failure детект для DeadlockRetry (DB-25, §4.14).</summary>
    public static bool IsDeadlock(DbException exception)
    {
        var code = exception.ErrorCode;
        var message = exception.Message;
        return message.Contains("database is locked", StringComparison.OrdinalIgnoreCase)
            || message.Contains("deadlock", StringComparison.OrdinalIgnoreCase)
            || message.Contains("serialization failure", StringComparison.OrdinalIgnoreCase)
            || code is 40201 or 40001;   // PG deadlock_target / serialization_failure
    }
}
