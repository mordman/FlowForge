using System.Data;
using System.Data.Common;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>DB-04 BulkCopy: items → массовая вставка, батчами, только параметры (§4.14).</summary>
[Block("DB.BulkCopy", "1.0.0", Category = "DB", DisplayName = "BulkCopy (массовая вставка)")]
public sealed class BulkCopyBlock : IBlock
{
    public string TypeId => "DB.BulkCopy";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "table": { "type": "string" },
            "columns": { "type": "array", "items": { "type": "string" }, "title": "Пусто = по ключам первого item" },
            "batchSize": { "type": "integer", "default": 100, "minimum": 1 },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "table"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var table = ctx.Config.Get<string>("table")
            ?? throw new InvalidOperationException("DB.BulkCopy: config.table обязателен");
        var batchSize = Math.Max(1, ctx.Config.Get<int?>("batchSize") ?? 100);
        var dialect = DbDialectExtensions.DialectOf(provider);

        var items = ctx.Input.Items;
        if (items.Count == 0)
            return new BlockResult(new Dictionary<string, List<Item>>
            {
                ["main"] = [new Item(new JsonObject { ["inserted"] = 0, ["table"] = table })],
            });

        var columns = (ctx.Config["columns"] as JsonArray)?
            .Select(c => c?.ToString() ?? "").Where(c => c.Length > 0).ToList();
        columns ??= [.. items[0].Json.Select(kv => kv.Key)];

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        var quotedColumns = string.Join(", ", columns.Select(c => dialect.QuoteIdentifier(c)));
        var inserted = 0;
        for (var offset = 0; offset < items.Count; offset += batchSize)
        {
            ct.ThrowIfCancellationRequested();
            var batch = items.Skip(offset).Take(batchSize).ToList();
            await using var command = connection.CreateCommand();
            command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
            var values = new StringBuilder();
            for (var row = 0; row < batch.Count; row++)
            {
                if (row > 0)
                    values.Append(", ");
                values.Append('(');
                for (var column = 0; column < columns.Count; column++)
                {
                    if (column > 0)
                        values.Append(", ");
                    var name = $"@r{row}c{column}";
                    values.Append(name);
                    var parameter = command.CreateParameter();
                    parameter.ParameterName = name;
                    parameter.Value = DbBlockSupport.ParamValue(batch[row].Json[columns[column]]);
                    command.Parameters.Add(parameter);
                }

                values.Append(')');
            }

            command.CommandText = $"INSERT INTO {dialect.QuoteIdentifier(table)} ({quotedColumns}) VALUES {values}";
            inserted += await command.ExecuteNonQueryAsync(ct);
        }

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["inserted"] = inserted, ["table"] = table })],
        });
    }
}

/// <summary>DB-26 BulkExport: SELECT → CSV-файл в хранилище (§4.14; Parquet — M2.x).</summary>
[Block("DB.BulkExport", "1.0.0", Category = "DB", DisplayName = "BulkExport (выгрузка в CSV)")]
public sealed class BulkExportBlock(IFileStorage files) : IBlock
{
    public string TypeId => "DB.BulkExport";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "query": { "type": "string", "title": "SELECT" },
            "parameters": { "type": "object", "additionalProperties": { "type": "string" } },
            "path": { "type": "string", "title": "Путь CSV в хранилище (выражение)" },
            "delimiter": { "type": "string", "default": ";" },
            "includeHeader": { "type": "boolean", "default": true },
            "maxRows": { "type": "integer", "default": 100000 },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "query", "path"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var query = ctx.Config.Get<string>("query")
            ?? throw new InvalidOperationException("DB.BulkExport: config.query обязателен");
        var pathTemplate = ctx.Config.Get<string>("path")
            ?? throw new InvalidOperationException("DB.BulkExport: config.path обязателен");
        var delimiter = Csv.ResolveDelimiter(ctx.Config.Get<string>("delimiter") ?? ";", "");
        var includeHeader = ctx.Config.Get<bool?>("includeHeader") ?? true;
        var maxRows = Math.Max(1, ctx.Config.Get<int?>("maxRows") ?? 100_000);

        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var path = engine.Interpolate(pathTemplate, ectx);

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
        command.CommandText = query;
        DbBlockSupport.ApplyParameters(ctx, command, ctx.Config["parameters"] as JsonObject);

        var csv = new StringBuilder();
        var rows = 0L;
        List<string>? header = null;
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct) && rows < maxRows)
        {
            if (header is null)
            {
                header = [.. Enumerable.Range(0, reader.FieldCount).Select(reader.GetName)];
                if (includeHeader)
                    csv.AppendLine(string.Join(delimiter, header.Select(h => Csv.Escape(h, delimiter))));
            }

            var cells = Enumerable.Range(0, reader.FieldCount)
                .Select(i => Csv.Escape(
                    WriteCsvBlock.CellOf(DbBlockSupport.ToJsonNode(reader.IsDBNull(i) ? null : reader.GetValue(i))),
                    delimiter));
            csv.AppendLine(string.Join(delimiter, cells));
            rows++;
        }

        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv.ToString()));
        await files.WriteAsync(path, stream, ct);
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["path"] = path, ["rows"] = rows })],
        });
    }
}

/// <summary>DB-18 CopyTable: копирование таблицы между БД/серверами (§4.14).</summary>
[Block("DB.CopyTable", "1.0.0", Category = "DB", DisplayName = "CopyTable (копирование таблицы)")]
public sealed class CopyTableBlock : IBlock
{
    public string TypeId => "DB.CopyTable";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "sourceTable": { "type": "string" },
            "targetTable": { "type": "string" },
            "where": { "type": "string" },
            "truncateTarget": { "type": "boolean", "default": false },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "sourceTable", "targetTable"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var source = ctx.Config.Get<string>("sourceTable")
            ?? throw new InvalidOperationException("DB.CopyTable: config.sourceTable обязателен");
        var target = ctx.Config.Get<string>("targetTable")
            ?? throw new InvalidOperationException("DB.CopyTable: config.targetTable обязателен");
        var where = ctx.Config.Get<string>("where");
        var dialect = DbDialectExtensions.DialectOf(provider);

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);

        if (ctx.Config.Get<bool?>("truncateTarget") == true)
        {
            await using var wipe = connection.CreateCommand();
            wipe.CommandText = dialect == DbDialect.Sqlite
                ? "DELETE FROM " + dialect.QuoteIdentifier(target)
                : "TRUNCATE TABLE " + dialect.QuoteIdentifier(target);
            await wipe.ExecuteNonQueryAsync(ct);
        }

        var filter = string.IsNullOrWhiteSpace(where) ? "" : " WHERE " + where;
        command.CommandText = $"INSERT INTO {dialect.QuoteIdentifier(target)} "
            + $"SELECT * FROM {dialect.QuoteIdentifier(source)}{filter}";
        var copied = await command.ExecuteNonQueryAsync(ct);

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["copied"] = copied, ["source"] = source, ["target"] = target,
            })],
        });
    }
}

/// <summary>DB-19 SyncTables: источник → приёмник, diff/upsert, SCD1 + deleteMissing (§4.14).</summary>
[Block("DB.SyncTables", "1.0.0", Category = "DB", DisplayName = "SyncTables (синхронизация)")]
public sealed class SyncTablesBlock : IBlock
{
    public string TypeId => "DB.SyncTables";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "sourceTable": { "type": "string" },
            "targetTable": { "type": "string" },
            "keyField": { "type": "string" },
            "deleteMissing": { "type": "boolean", "default": false, "title": "Удалять отсутствующие в источнике (SCD1)" },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "sourceTable", "targetTable", "keyField"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var source = ctx.Config.Get<string>("sourceTable")
            ?? throw new InvalidOperationException("DB.SyncTables: config.sourceTable обязателен");
        var target = ctx.Config.Get<string>("targetTable")
            ?? throw new InvalidOperationException("DB.SyncTables: config.targetTable обязателен");
        var keyField = ctx.Config.Get<string>("keyField")
            ?? throw new InvalidOperationException("DB.SyncTables: config.keyField обязателен");
        var deleteMissing = ctx.Config.Get<bool?>("deleteMissing") == true;
        var dialect = DbDialectExtensions.DialectOf(provider);
        var quotedKey = dialect.QuoteIdentifier(keyField);

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        var sourceRows = await ReadAllAsync(connection, dialect.QuoteIdentifier(source), ct);
        var targetRows = await ReadAllAsync(connection, dialect.QuoteIdentifier(target), ct);

        var sourceByKey = sourceRows.ToDictionary(
            r => KeyOf(r, keyField), r => r, StringComparer.Ordinal);
        var targetByKey = targetRows.ToDictionary(
            r => KeyOf(r, keyField), r => r, StringComparer.Ordinal);

        long inserted = 0, updated = 0, deleted = 0;
        var allColumns = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in sourceRows.Concat(targetRows))
            foreach (var key in row.Select(kv => kv.Key))
                allColumns.Add(key);

        foreach (var (key, row) in sourceByKey)
        {
            await using var command = connection.CreateCommand();
            command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
            if (!targetByKey.ContainsKey(key))
            {
                List<string> columns = [.. row.Select(kv => kv.Key)];
                command.CommandText = $"INSERT INTO {dialect.QuoteIdentifier(target)} ("
                    + string.Join(", ", columns.Select(c => dialect.QuoteIdentifier(c))) + ") VALUES ("
                    + string.Join(", ", columns.Select((_, i) => "@p" + i)) + ")";
                Bind(command, row, columns);
                inserted += await command.ExecuteNonQueryAsync(ct);
            }
            else
            {
                var existing = targetByKey[key];
                var changed = allColumns.Any(column =>
                    !JsonNode.DeepEquals(row[column], existing[column]));
                if (!changed)
                    continue;

                List<string> columns = [.. row.Select(kv => kv.Key)];
                command.CommandText = $"UPDATE {dialect.QuoteIdentifier(target)} SET "
                    + string.Join(", ", columns.Select((c, i) => $"{dialect.QuoteIdentifier(c)} = @p{i}"))
                    + $" WHERE {quotedKey} = @key";
                Bind(command, row, columns);
                var keyParameter = command.CreateParameter();
                keyParameter.ParameterName = "@key";
                keyParameter.Value = DbBlockSupport.ParamValue(row[keyField]);
                command.Parameters.Add(keyParameter);
                updated += await command.ExecuteNonQueryAsync(ct);
            }
        }

        if (deleteMissing)
        {
            foreach (var key in targetByKey.Keys.Where(k => !sourceByKey.ContainsKey(k)).ToList())
            {
                await using var command = connection.CreateCommand();
                command.CommandText = $"DELETE FROM {dialect.QuoteIdentifier(target)} WHERE {quotedKey} = @key";
                var keyParameter = command.CreateParameter();
                keyParameter.ParameterName = "@key";
                keyParameter.Value = DbBlockSupport.ParamValue(targetByKey[key][keyField]);
                command.Parameters.Add(keyParameter);
                deleted += await command.ExecuteNonQueryAsync(ct);
            }
        }

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["inserted"] = inserted, ["updated"] = updated, ["deleted"] = deleted,
            })],
        });

        static string KeyOf(JsonObject row, string keyField)
            => row[keyField]?.ToString() ?? "";

        static void Bind(DbCommand command, JsonObject row, List<string> columns)
        {
            for (var i = 0; i < columns.Count; i++)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = "@p" + i;
                parameter.Value = DbBlockSupport.ParamValue(row[columns[i]]);
                command.Parameters.Add(parameter);
            }
        }
    }

    private static async Task<List<JsonObject>> ReadAllAsync(DbConnection connection, string table, CancellationToken ct)
    {
        var rows = new List<JsonObject>();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM " + table;
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var row = new JsonObject();
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = DbBlockSupport.ToJsonNode(reader.IsDBNull(i) ? null : reader.GetValue(i));
            rows.Add(row);
        }

        return rows;
    }
}

/// <summary>DB-15 DbMigration: применение SQL-миграций из хранилища, журнал schema_migrations, dry-run (§4.14).</summary>
[Block("DB.DbMigration", "1.0.0", Category = "DB", DisplayName = "DbMigration (миграции)")]
public sealed class DbMigrationBlock(IFileStorage files) : IBlock
{
    public string TypeId => "DB.DbMigration";
    public string Version => "1.0.0";

    public const string JournalTable = "schema_migrations";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "scriptsFolder": { "type": "string", "title": "Папка .sql в хранилище (выражение)" },
            "dryRun": { "type": "boolean", "default": false },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "scriptsFolder"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var folderTemplate = ctx.Config.Get<string>("scriptsFolder")
            ?? throw new InvalidOperationException("DB.DbMigration: config.scriptsFolder обязателен");
        var dryRun = ctx.Config.Get<bool?>("dryRun") == true;
        var dialect = DbDialectExtensions.DialectOf(provider);

        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var folder = engine.Interpolate(folderTemplate, ectx).TrimEnd('/');
        var scripts = (await files.ListAsync(folder, "*.sql", recursive: false, ct))
            .Select(f => f.FileName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        if (scripts.Count == 0)
            return new BlockResult(new Dictionary<string, List<Item>>
            {
                ["main"] = [new Item(new JsonObject { ["pending"] = 0, ["dryRun"] = dryRun })],
            });

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);

        await using (var journal = connection.CreateCommand())
        {
            journal.CommandText = $"CREATE TABLE IF NOT EXISTS {dialect.QuoteIdentifier(JournalTable)} "
                + "(name TEXT PRIMARY KEY, applied_at TEXT NOT NULL)";
            await journal.ExecuteNonQueryAsync(ct);
        }

        var applied = new HashSet<string>(StringComparer.Ordinal);
        await using (var list = connection.CreateCommand())
        {
            list.CommandText = $"SELECT name FROM {dialect.QuoteIdentifier(JournalTable)}";
            await using var reader = await list.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                applied.Add(reader.GetString(0));
        }

        var pending = scripts.Where(s => !applied.Contains(s)).ToList();
        if (dryRun)
            return new BlockResult(new Dictionary<string, List<Item>>
            {
                ["main"] = [.. pending.Select(name => new Item(new JsonObject
                {
                    ["pending"] = name, ["dryRun"] = true,
                }))],
            });

        var done = new List<Item>();
        foreach (var name in pending)
        {
            ct.ThrowIfCancellationRequested();
            await using var read = await files.ReadAsync($"{folder}/{name}", ct);
            using var text = new StreamReader(read);
            var sql = await text.ReadToEndAsync(ct);

            await using var transaction = await connection.BeginTransactionAsync(ct);
            await using var apply = connection.CreateCommand();
            apply.Transaction = (DbTransaction)transaction;
            apply.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
            apply.CommandText = sql;
            await apply.ExecuteNonQueryAsync(ct);
            await using var record = connection.CreateCommand();
            record.Transaction = (DbTransaction)transaction;
            record.CommandText = $"INSERT INTO {dialect.QuoteIdentifier(JournalTable)} (name, applied_at) "
                + "VALUES (@name, @at)";
            var nameParameter = record.CreateParameter();
            nameParameter.ParameterName = "@name";
            nameParameter.Value = name;
            record.Parameters.Add(nameParameter);
            var at = record.CreateParameter();
            at.ParameterName = "@at";
            at.Value = DateTimeOffset.UtcNow.ToString("O");
            record.Parameters.Add(at);
            await record.ExecuteNonQueryAsync(ct);
            await transaction.CommitAsync(ct);
            done.Add(new Item(new JsonObject { ["applied"] = name }));
        }

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = done });
    }
}

/// <summary>DB-16 BackupDatabase: SQL-дамп схемы и данных → хранилище (§4.14; pg_dump — M2.x с тулингом).</summary>
[Block("DB.BackupDatabase", "1.0.0", Category = "DB", DisplayName = "BackupDatabase (бэкап)")]
public sealed class BackupDatabaseBlock(IFileStorage files) : IBlock
{
    public string TypeId => "DB.BackupDatabase";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "path": { "type": "string", "title": "Путь дампа в хранилище (выражение)" },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "path"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var pathTemplate = ctx.Config.Get<string>("path")
            ?? throw new InvalidOperationException("DB.BackupDatabase: config.path обязателен");
        var dialect = DbDialectExtensions.DialectOf(provider);
        if (dialect != DbDialect.Sqlite)
            throw new NotSupportedException(
                "DB.BackupDatabase: пока реализован SQL-дамп для sqlite; pg_dump — M2.x с внешним тулингом (§4.14)");

        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var path = engine.Interpolate(pathTemplate, ectx);

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        var dump = new StringBuilder();
        var tables = new List<string>();
        await using (var names = connection.CreateCommand())
        {
            names.CommandText = "SELECT name, sql FROM sqlite_master "
                + "WHERE type='table' AND name NOT LIKE 'sqlite_%' AND name NOT IN ('schema_migrations') "
                + "ORDER BY name";
            await using var reader = await names.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                tables.Add(reader.GetString(0));
                dump.AppendLine(reader.GetString(1) + ";");
            }
        }

        long rows = 0;
        foreach (var table in tables)
        {
            await using var select = connection.CreateCommand();
            select.CommandText = $"SELECT * FROM {dialect.QuoteIdentifier(table)}";
            await using var reader = await select.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var cells = Enumerable.Range(0, reader.FieldCount)
                    .Select(i => Literal(DbBlockSupport.ToJsonNode(reader.IsDBNull(i) ? null : reader.GetValue(i))));
                dump.AppendLine(
                    $"INSERT INTO {dialect.QuoteIdentifier(table)} VALUES ({string.Join(", ", cells)});");
                rows++;
            }
        }

        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(dump.ToString()));
        await files.WriteAsync(path, stream, ct);
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["path"] = path, ["tables"] = tables.Count, ["rows"] = rows })],
        });
    }

    internal static string Literal(JsonNode? node) => node switch
    {
        null => "NULL",
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? "1" : "0",
        JsonValue v when v.TryGetValue<long>(out var l) => l.ToString(),
        JsonValue v when v.TryGetValue<double>(out var d) => d.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => "'" + node.ToString().Replace("'", "''") + "'",
    };
}

/// <summary>DB-17 RestoreDatabase: восстановление из SQL-дампа хранилища, destructive guard (§4.1, §4.14).</summary>
[Block("DB.RestoreDatabase", "1.0.0", Category = "DB", DisplayName = "RestoreDatabase (восстановление)")]
public sealed class RestoreDatabaseBlock(IFileStorage files) : IBlock
{
    public string TypeId => "DB.RestoreDatabase";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "path": { "type": "string", "title": "Путь дампа в хранилище (выражение)" },
            "confirm": { "type": "boolean", "default": false, "title": "Подтверждение замены данных" },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "path", "confirm"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var pathTemplate = ctx.Config.Get<string>("path")
            ?? throw new InvalidOperationException("DB.RestoreDatabase: config.path обязателен");
        if (ctx.Config.Get<bool?>("confirm") != true)
            throw new InvalidOperationException("DB.RestoreDatabase: config.confirm=true обязателен (§4.1)");
        var dialect = DbDialectExtensions.DialectOf(provider);
        if (dialect != DbDialect.Sqlite)
            throw new NotSupportedException(
                "DB.RestoreDatabase: пока реализован SQL-дамп для sqlite (§4.14); pg_restore — M2.x");

        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var path = engine.Interpolate(pathTemplate, ectx);

        await using var stream = await files.ReadAsync(path, ct);
        using var reader = new StreamReader(stream);
        var dump = await reader.ReadToEndAsync(ct);

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);

        // очистка существующих пользовательских таблиц (дамп содержит CREATE TABLE без IF NOT EXISTS)
        var tables = new List<string>();
        await using (var names = connection.CreateCommand())
        {
            names.CommandText = "SELECT name FROM sqlite_master WHERE type='table' "
                + "AND name NOT LIKE 'sqlite_%' AND name NOT IN ('schema_migrations') ORDER BY name";
            await using var existing = await names.ExecuteReaderAsync(ct);
            while (await existing.ReadAsync(ct))
                tables.Add(existing.GetString(0));
        }

        await using var transaction = await connection.BeginTransactionAsync(ct);
        foreach (var table in tables)
        {
            await using var drop = connection.CreateCommand();
            drop.Transaction = (DbTransaction)transaction;
            drop.CommandText = "DROP TABLE " + dialect.QuoteIdentifier(table);
            await drop.ExecuteNonQueryAsync(ct);
        }

        var statements = 0;
        foreach (var statement in dump.Split(';', StringSplitOptions.RemoveEmptyEntries)
                     .Select(s => s.Trim())
                     .Where(s => s.Length > 0 && !s.StartsWith("--")))
        {
            await using var apply = connection.CreateCommand();
            apply.Transaction = (DbTransaction)transaction;
            apply.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
            apply.CommandText = statement;
            await apply.ExecuteNonQueryAsync(ct);
            statements++;
        }

        await transaction.CommitAsync(ct);
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["restored"] = true, ["path"] = path, ["statements"] = statements })],
        });
    }
}

/// <summary>DB-06 LookupCache: справочник из таблицы — аннотация входных items значениями по ключу (§4.14).</summary>
[Block("DB.LookupCache", "1.0.0", Category = "DB", DisplayName = "LookupCache (справочник)")]
public sealed class LookupCacheBlock : IBlock
{
    public string TypeId => "DB.LookupCache";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "table": { "type": "string" },
            "keyField": { "type": "string" },
            "valueField": { "type": "string" },
            "itemKeyField": { "type": "string", "title": "Поле item с ключом (пусто = keyField)" },
            "outputField": { "type": "string", "title": "Поле аннотации (пусто = valueField)" },
            "defaultValue": { "type": "string", "title": "Промис при промахе (пусто = null)" },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "table", "keyField", "valueField"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var table = ctx.Config.Get<string>("table")
            ?? throw new InvalidOperationException("DB.LookupCache: config.table обязателен");
        var keyField = ctx.Config.Get<string>("keyField")
            ?? throw new InvalidOperationException("DB.LookupCache: config.keyField обязателен");
        var valueField = ctx.Config.Get<string>("valueField")
            ?? throw new InvalidOperationException("DB.LookupCache: config.valueField обязателен");
        var itemKeyField = ctx.Config.Get<string>("itemKeyField") ?? keyField;
        var outputField = ctx.Config.Get<string>("outputField") ?? valueField;
        var dialect = DbDialectExtensions.DialectOf(provider);

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        var lookup = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        await using (var command = connection.CreateCommand())
        {
            command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
            command.CommandText = $"SELECT {dialect.QuoteIdentifier(keyField)}, {dialect.QuoteIdentifier(valueField)} "
                + $"FROM {dialect.QuoteIdentifier(table)}";
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                lookup[reader.IsDBNull(0) ? "" : reader.GetValue(0)?.ToString() ?? ""]
                    = DbBlockSupport.ToJsonNode(reader.IsDBNull(1) ? null : reader.GetValue(1));
        }

        var defaultValue = ctx.Config.Get<string>("defaultValue");
        var annotated = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var key = item.Json[itemKeyField]?.ToString() ?? "";
            var value = lookup.TryGetValue(key, out var found) ? found
                : defaultValue is { Length: > 0 } ? JsonValue.Create(defaultValue) : null;
            annotated.Add(item.WithJson(j => j[outputField] = value?.DeepClone()));
        }

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = annotated });
    }
}
