using System.Data.Common;
using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>DB-03 StoredProc: вызов хранимой процедуры с параметрами (§4.14).
/// PostgreSQL/MSSQL — CALL/EXEC; SQLite — явная ошибка (нет хранимых процедур).</summary>
[Block("DB.StoredProc", "1.0.0", Category = "DB", DisplayName = "StoredProc (хранимая процедура)")]
public sealed class StoredProcBlock : IBlock
{
    public string TypeId => "DB.StoredProc";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "procedure": { "type": "string", "title": "Имя процедуры" },
            "parameters": { "type": "object", "additionalProperties": { "type": "string" } },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "procedure"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var procedure = ctx.Config.Get<string>("procedure")
            ?? throw new InvalidOperationException("DB.StoredProc: config.procedure обязателен");
        var dialect = DbDialectExtensions.DialectOf(provider);

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
        var parameterNames = ctx.Config["parameters"] as JsonObject;
        DbBlockSupport.ApplyParameters(ctx, command, parameterNames);
        command.CommandText = dialect switch
        {
            DbDialect.Postgres => $"CALL {dialect.QuoteIdentifier(procedure)}("
                + string.Join(", ", ParameterPlaceholders(parameterNames)) + ")",
            DbDialect.Mssql => $"EXEC {dialect.QuoteIdentifier(procedure)} "
                + string.Join(", ", ParameterAssignments(parameterNames)),
            DbDialect.Sqlite => throw new NotSupportedException(
                "DB.StoredProc: диалект sqlite не поддерживает хранимые процедуры (§4.14)"),
            _ => throw new NotSupportedException($"DB.StoredProc: провайдер {provider} не поддерживается"),
        };

        var affected = await command.ExecuteNonQueryAsync(ct);
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["affected"] = affected, ["procedure"] = procedure })],
        });

        static List<string> ParameterPlaceholders(JsonObject? parameters)
            => parameters is null ? [] : [.. parameters.Select(p => "@" + p.Key)];

        static List<string> ParameterAssignments(JsonObject? parameters)
            => parameters is null ? [] : [.. parameters.Select(p => "@" + p.Key + " = @" + p.Key)];
    }
}

/// <summary>DB-11 DeleteRows: удаление по условию с батчингом и dry-run; destructive guard (§4.14).</summary>
[Block("DB.DeleteRows", "1.0.0", Category = "DB", DisplayName = "DeleteRows (удаление по условию)")]
public sealed class DeleteRowsBlock : IBlock
{
    public string TypeId => "DB.DeleteRows";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "table": { "type": "string" },
            "where": { "type": "string", "title": "Условие (только @p-параметры)" },
            "parameters": { "type": "object", "additionalProperties": { "type": "string" } },
            "dryRun": { "type": "boolean", "default": false },
            "batchSize": { "type": "integer", "default": 1000, "minimum": 1 },
            "confirmAll": { "type": "boolean", "default": false, "title": "Подтверждение удаления без where" },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "table"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var table = ctx.Config.Get<string>("table")
            ?? throw new InvalidOperationException("DB.DeleteRows: config.table обязателен");
        var where = ctx.Config.Get<string>("where");
        var dryRun = ctx.Config.Get<bool?>("dryRun") == true;
        var batchSize = Math.Max(1, ctx.Config.Get<int?>("batchSize") ?? 1_000);
        var dialect = DbDialectExtensions.DialectOf(provider);

        if (string.IsNullOrWhiteSpace(where)
            && ctx.Config.Get<bool?>("confirmAll") != true)
            throw new InvalidOperationException(
                "DB.DeleteRows: удаление без where требует confirmAll=true (destructive guard §4.1)");

        var quotedTable = dialect.QuoteIdentifier(table);
        var filter = string.IsNullOrWhiteSpace(where) ? "" : " WHERE " + where;

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);

        if (dryRun)
        {
            await using var count = connection.CreateCommand();
            count.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
            count.CommandText = "SELECT COUNT(*) FROM " + quotedTable + filter;
            DbBlockSupport.ApplyParameters(ctx, count, ctx.Config["parameters"] as JsonObject);
            var rows = Convert.ToInt64(await count.ExecuteScalarAsync(ct));
            return new BlockResult(new Dictionary<string, List<Item>>
            {
                ["main"] = [new Item(new JsonObject { ["dryRun"] = true, ["toDelete"] = rows, ["table"] = table })],
            });
        }

        var deleted = 0L;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            await using var command = connection.CreateCommand();
            command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
            DbBlockSupport.ApplyParameters(ctx, command, ctx.Config["parameters"] as JsonObject);
            // батчинг: чанк по rowid/первичному ключу через подзапрос LIMIT
            command.CommandText = dialect switch
            {
                DbDialect.Sqlite => $"DELETE FROM {quotedTable} WHERE rowid IN "
                    + $"(SELECT rowid FROM {quotedTable}{filter} LIMIT {batchSize})",
                DbDialect.Mssql => $"DELETE TOP ({batchSize}) FROM {quotedTable}{filter}",
                _ => $"DELETE FROM {quotedTable} WHERE ctid IN "
                    + $"(SELECT ctid FROM {quotedTable}{filter} LIMIT {batchSize})",
            };
            var affected = await command.ExecuteNonQueryAsync(ct);
            deleted += affected;
            if (affected < batchSize)
                break;
        }

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["deleted"] = deleted, ["table"] = table })],
        });
    }
}

/// <summary>DB-12 TableTruncate: очистка таблицы с подтверждением (destructive guard §4.1, §4.14).</summary>
[Block("DB.TableTruncate", "1.0.0", Category = "DB", DisplayName = "TableTruncate (очистка таблицы)")]
public sealed class TableTruncateBlock : IBlock
{
    public string TypeId => "DB.TableTruncate";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "table": { "type": "string" },
            "confirm": { "type": "boolean", "default": false, "title": "Подтверждение операции" },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "table", "confirm"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var table = ctx.Config.Get<string>("table")
            ?? throw new InvalidOperationException("DB.TableTruncate: config.table обязателен");
        if (ctx.Config.Get<bool?>("confirm") != true)
            throw new InvalidOperationException("DB.TableTruncate: config.confirm=true обязателен (§4.1)");

        var dialect = DbDialectExtensions.DialectOf(provider);
        var quoted = dialect.QuoteIdentifier(table);
        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);

        long rowsBefore = 0;
        await using (var count = connection.CreateCommand())
        {
            count.CommandText = "SELECT COUNT(*) FROM " + quoted;
            rowsBefore = Convert.ToInt64(await count.ExecuteScalarAsync(ct));
        }

        await using var command = connection.CreateCommand();
        command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
        command.CommandText = dialect switch
        {
            DbDialect.Sqlite => "DELETE FROM " + quoted,   // TRUNCATE нет — DELETE + сброс sequence ниже
            _ => "TRUNCATE TABLE " + quoted,
        };
        await command.ExecuteNonQueryAsync(ct);

        if (dialect == DbDialect.Sqlite)
        {
            // сброс автоинкремента (sqlite_sequence), если таблица его использует
            await using var reset = connection.CreateCommand();
            reset.CommandText = "DELETE FROM sqlite_sequence WHERE name = @table";
            var parameter = reset.CreateParameter();
            parameter.ParameterName = "@table";
            parameter.Value = table;
            reset.Parameters.Add(parameter);
            try
            {
                await reset.ExecuteNonQueryAsync(ct);
            }
            catch (DbException)
            {
                // таблицы автоинкремента нет — не критично
            }
        }

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["truncated"] = true, ["table"] = table, ["rowsBefore"] = rowsBefore })],
        });
    }
}

/// <summary>DB-14 TableExists: проверка существования объекта — ветвление сценария (§4.14).</summary>
[Block("DB.TableExists", "1.0.0", Category = "DB", DisplayName = "TableExists (ветвление)")]
public sealed class TableExistsBlock : IBlock
{
    public string TypeId => "DB.TableExists";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "table": { "type": "string" },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "table"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var table = ctx.Config.Get<string>("table")
            ?? throw new InvalidOperationException("DB.TableExists: config.table обязателен");

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
        command.CommandText = DbDialectExtensions.DialectOf(provider).TablesExistsSql(table);
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@table";
        parameter.Value = table;
        command.Parameters.Add(parameter);

        var exists = Convert.ToInt64(await command.ExecuteScalarAsync(ct)) > 0;
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["table"] = table, ["exists"] = exists })],
        });
    }
}

/// <summary>DB-23 DbHealthCheck: доступность, версия сервера, latency (§4.14).</summary>
[Block("DB.DbHealthCheck", "1.0.0", Category = "DB", DisplayName = "DbHealthCheck (доступность)")]
public sealed class DbHealthCheckBlock : IBlock
{
    public string TypeId => "DB.DbHealthCheck";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "commandTimeoutMs": { "type": "integer", "default": 5000 }
          },
          "required": ["provider", "credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var started = DateTimeOffset.UtcNow;
        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
        command.CommandText = "SELECT 1";
        await command.ExecuteScalarAsync(ct);
        var latency = (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds;

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["healthy"] = true,
                ["latencyMs"] = latency,
                ["provider"] = provider,
            })],
        });
    }
}

/// <summary>DB-30 ConnectionTest: проверка строки подключения без исключения — ok/error в item (§4.14).</summary>
[Block("DB.ConnectionTest", "1.0.0", Category = "DB", DisplayName = "ConnectionTest (проверка соединения)")]
public sealed class ConnectionTestBlock : IBlock
{
    public string TypeId => "DB.ConnectionTest";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "commandTimeoutMs": { "type": "integer", "default": 5000 }
          },
          "required": ["provider", "credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var started = DateTimeOffset.UtcNow;
        try
        {
            await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            await command.ExecuteScalarAsync(ct);
            return new BlockResult(new Dictionary<string, List<Item>>
            {
                ["main"] = [new Item(new JsonObject
                {
                    ["ok"] = true,
                    ["latencyMs"] = (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds,
                })],
            });
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or KeyNotFoundException)
        {
            return new BlockResult(new Dictionary<string, List<Item>>
            {
                ["main"] = [new Item(new JsonObject
                {
                    ["ok"] = false,
                    ["error"] = ex.Message,
                })],
            });
        }
    }
}
