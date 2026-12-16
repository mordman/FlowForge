using System.Data.Common;
using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>DB-13 SchemaIntrospect: таблицы/колонки/индексы в единой модели (§4.14).</summary>
[Block("DB.SchemaIntrospect", "1.0.0", Category = "DB", DisplayName = "SchemaIntrospect (схема БД)")]
public sealed class SchemaIntrospectBlock : IBlock
{
    public string TypeId => "DB.SchemaIntrospect";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "table": { "type": "string", "title": "Пусто = все таблицы" },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var table = ctx.Config.Get<string>("table");
        var dialect = DbDialectExtensions.DialectOf(provider);
        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);

        var tables = dialect == DbDialect.Sqlite
            ? await SqliteTablesAsync(connection, table, ct)
            : await AnsiTablesAsync(connection, table, ct);
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. tables.Select(t => new Item(t))],
        });
    }

    private static async Task<List<JsonObject>> SqliteTablesAsync(
        DbConnection connection, string? table, CancellationToken ct)
    {
        var result = new List<JsonObject>();
        await using (var names = connection.CreateCommand())
        {
            names.CommandText = string.IsNullOrEmpty(table)
                ? "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name"
                : "SELECT name FROM sqlite_master WHERE type='table' AND name = @table";
            if (!string.IsNullOrEmpty(table))
            {
                var p = names.CreateParameter();
                p.ParameterName = "@table";
                p.Value = table;
                names.Parameters.Add(p);
            }

            await using var reader = await names.ExecuteReaderAsync(ct);
            var namesList = new List<string>();
            while (await reader.ReadAsync(ct))
                namesList.Add(reader.GetString(0));
            foreach (var name in namesList)
                result.Add(await SqliteDescribeAsync(connection, name, ct));
        }

        return result;
    }

    private static async Task<JsonObject> SqliteDescribeAsync(DbConnection connection, string name, CancellationToken ct)
    {
        var obj = new JsonObject { ["table"] = name, ["dialect"] = "sqlite" };
        var columns = new JsonArray();
        await using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = $"PRAGMA table_info(\"{name.Replace("\"", "\"\"")}\")";
            await using var reader = await pragma.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                columns.Add(new JsonObject
                {
                    ["name"] = reader.GetString(1),
                    ["type"] = reader.GetString(2),
                    ["nullable"] = reader.GetInt32(3) == 0,
                    ["pk"] = reader.GetInt32(5) > 0,
                });
            }
        }

        var indexes = new JsonArray();
        await using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = $"PRAGMA index_list(\"{name.Replace("\"", "\"\"")}\")";
            await using var reader = await pragma.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                indexes.Add(new JsonObject { ["name"] = reader.GetString(1), ["unique"] = reader.GetInt32(2) == 1 });
        }

        obj["columns"] = columns;
        obj["indexes"] = indexes;
        return obj;
    }

    private static async Task<List<JsonObject>> AnsiTablesAsync(
        DbConnection connection, string? table, CancellationToken ct)
    {
        var result = new List<JsonObject>();
        await using var command = connection.CreateCommand();
        command.CommandText = string.IsNullOrEmpty(table)
            ? "SELECT table_name FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog','information_schema') ORDER BY table_name"
            : "SELECT table_name FROM information_schema.tables WHERE table_name = @table";
        if (!string.IsNullOrEmpty(table))
        {
            var p = command.CreateParameter();
            p.ParameterName = "@table";
            p.Value = table;
            command.Parameters.Add(p);
        }

        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(new JsonObject
            {
                ["table"] = reader.GetString(0),
                ["dialect"] = "ansi",
            });
        }

        return result;
    }
}

/// <summary>DB-21 ExplainPlan: план запроса (EXPLAIN QUERY PLAN / EXPLAIN), оценка стоимости (§4.14).</summary>
[Block("DB.ExplainPlan", "1.0.0", Category = "DB", DisplayName = "ExplainPlan (план запроса)")]
public sealed class ExplainPlanBlock : IBlock
{
    public string TypeId => "DB.ExplainPlan";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "query": { "type": "string" },
            "parameters": { "type": "object", "additionalProperties": { "type": "string" } },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "query"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var query = ctx.Config.Get<string>("query")
            ?? throw new InvalidOperationException("DB.ExplainPlan: config.query обязателен");
        var dialect = DbDialectExtensions.DialectOf(provider);

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
        command.CommandText = dialect switch
        {
            DbDialect.Sqlite => "EXPLAIN QUERY PLAN " + query,
            _ => "EXPLAIN " + query,
        };
        DbBlockSupport.ApplyParameters(ctx, command, ctx.Config["parameters"] as JsonObject);

        var lines = new List<Item>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var row = new JsonObject();
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = DbBlockSupport.ToJsonNode(reader.IsDBNull(i) ? null : reader.GetValue(i));
            lines.Add(new Item(row));
        }

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = lines });
    }
}

/// <summary>DB-22 IndexMaintenance: rebuild/reorganize/update statistics (§4.14).</summary>
[Block("DB.IndexMaintenance", "1.0.0", Category = "DB", DisplayName = "IndexMaintenance (обслуживание индексов)")]
public sealed class IndexMaintenanceBlock : IBlock
{
    public string TypeId => "DB.IndexMaintenance";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "operation": { "type": "string", "enum": ["reindex", "analyze"], "default": "analyze" },
            "index": { "type": "string", "title": "Пусто = все индексы" },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var operation = ctx.Config.Get<string>("operation") ?? "analyze";
        var index = ctx.Config.Get<string>("index");
        var dialect = DbDialectExtensions.DialectOf(provider);

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
        command.CommandText = (operation, dialect, index) switch
        {
            ("reindex", DbDialect.Sqlite, null) => "REINDEX",
            ("reindex", DbDialect.Sqlite, { }) => "REINDEX " + dialect.QuoteIdentifier(index),
            ("reindex", _, null) => "REINDEX",
            ("reindex", _, { }) => "REINDEX INDEX " + dialect.QuoteIdentifier(index),
            ("analyze", _, null) => "ANALYZE",
            ("analyze", _, { }) => "ANALYZE " + dialect.QuoteIdentifier(index),
            _ => throw new InvalidOperationException($"DB.IndexMaintenance: неизвестная операция {operation}"),
        };
        await command.ExecuteNonQueryAsync(ct);

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["operation"] = operation, ["index"] = index, ["done"] = true })],
        });
    }
}

/// <summary>DB-20 CdcRead: чтение изменений по монотонному курсору (rowid/xmin/updated_at) с батчем (§4.14).</summary>
[Block("DB.CdcRead", "1.0.0", Category = "DB", DisplayName = "CdcRead (чтение изменений)")]
public sealed class CdcReadBlock : IBlock
{
    public string TypeId => "DB.CdcRead";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "table": { "type": "string" },
            "cursorField": { "type": "string", "title": "Монотонное поле (rowid/xmin/updated_at)" },
            "cursor": { "type": "string", "title": "Значение курсора (выражение, напр. {{$json.cursor}})" },
            "batchSize": { "type": "integer", "default": 1000, "minimum": 1 },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "table", "cursorField"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var table = ctx.Config.Get<string>("table")
            ?? throw new InvalidOperationException("DB.CdcRead: config.table обязателен");
        var cursorField = ctx.Config.Get<string>("cursorField")
            ?? throw new InvalidOperationException("DB.CdcRead: config.cursorField обязателен");
        var batchSize = Math.Max(1, ctx.Config.Get<int?>("batchSize") ?? 1_000);
        var dialect = DbDialectExtensions.DialectOf(provider);

        var cursorExpression = ctx.Config.Get<string>("cursor");
        var startCursor = cursorExpression is { Length: > 0 }
            ? (long?)DbBlockSupport.ParamValue(
                (await InterpolateAsync(ctx, cursorExpression)))
            : null;

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
        command.CommandText = $"SELECT *, {dialect.QuoteIdentifier(cursorField)} AS __ff_cursor "
            + $"FROM {dialect.QuoteIdentifier(table)} "
            + $"WHERE {dialect.QuoteIdentifier(cursorField)} > @cursor "
            + $"ORDER BY {dialect.QuoteIdentifier(cursorField)} LIMIT {batchSize}";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@cursor";
        parameter.Value = startCursor is { } value ? value : 0L;
        command.Parameters.Add(parameter);

        var items = new List<Item>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var row = new JsonObject();
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = DbBlockSupport.ToJsonNode(reader.IsDBNull(i) ? null : reader.GetValue(i));
            items.Add(new Item(row));
        }

        var output = new List<Item>(items);
        if (items.Count > 0)
        {
            var cursorIndex = reader.GetOrdinal("__ff_cursor");
            var lastCursor = Convert.ToInt64(DbBlockSupport.ParamValue(
                items[^1].Json["__ff_cursor"]));
            _ = cursorIndex;
            output.Add(new Item(new JsonObject
            {
                ["cursor"] = lastCursor,   // следующий вызов CdcRead читает после этого значения
                ["table"] = table,
                ["rows"] = items.Count,
            }));
        }

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = output });
    }

    private static Task<System.Text.Json.Nodes.JsonNode?> InterpolateAsync(BlockContext ctx, string expression)
    {
        var engine = new FlowForge.Expressions.ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        return Task.FromResult(engine.EvaluateToNode(expression, ectx));
    }
}
