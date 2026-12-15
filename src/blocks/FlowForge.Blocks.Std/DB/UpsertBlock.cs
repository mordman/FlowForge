using System.Data.Common;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>DB-10 Upsert: insert-or-update по ключу; SQL генерируется под провайдера,
/// идентификаторы валидируются, значения — только параметры (§4.14).</summary>
[Block("DB.Upsert", "1.0.0", Category = "DB", DisplayName = "Upsert (insert-or-update)")]
public sealed class UpsertBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "DB.Upsert";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string", "title": "sqlite | postgres | mysql | mssql" },
            "credential": { "type": "string" },
            "table": { "type": "string" },
            "keyColumns": { "type": "array", "items": { "type": "string" }, "minItems": 1 },
            "values": { "type": "object", "additionalProperties": { "type": "string" }, "title": "Колонка → выражение" },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "table", "keyColumns", "values"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var table = ctx.Config.Get<string>("table")
            ?? throw new InvalidOperationException("DB.Upsert: config.table обязателен");
        var keyColumns = (ctx.Config["keyColumns"] as JsonArray)?
            .Select(k => k?.ToString() ?? "")
            .Where(k => k.Length > 0)
            .ToList()
            ?? throw new InvalidOperationException("DB.Upsert: config.keyColumns обязателен");
        var values = ctx.Config["values"] as JsonObject
            ?? throw new InvalidOperationException("DB.Upsert: config.values обязателен");

        var columns = values.Select(v => v.Key).ToList();
        var missing = keyColumns.Where(k => !columns.Contains(k)).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException("DB.Upsert: ключевые колонки должны быть в values: " + string.Join(", ", missing));

        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var parameters = new JsonObject();
        foreach (var (column, template) in values)
            parameters["p_" + column] = Engine.EvaluateToNode(template?.ToString() ?? "null", ectx);

        var sql = BuildUpsertSql(provider, table, keyColumns, columns);

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
        DbBlockSupport.ApplyParameters(ctx, command, parameters);

        var rowsAffected = await command.ExecuteNonQueryAsync(ct);
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["rowsAffected"] = rowsAffected, ["table"] = table })],
        });
    }

    internal static string BuildUpsertSql(
        string provider, string table, IReadOnlyList<string> keyColumns, IReadOnlyList<string> columns)
    {
        foreach (var identifier in keyColumns.Concat(columns).Append(table))
            if (identifier.Length == 0
                || identifier.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
                throw new InvalidOperationException($"DB.Upsert: недопустимый идентификатор: '{identifier}'");

        var keySet = keyColumns.ToHashSet(StringComparer.Ordinal);
        var updateColumns = columns.Where(c => !keySet.Contains(c)).ToList();

        if (provider is "sqlite" or "postgres")
        {
            var columnsSql = string.Join(", ", columns.Select(c => "\"" + c + "\""));
            var valuesSql = string.Join(", ", columns.Select(c => "@p_" + c));
            var keysSql = string.Join(", ", keyColumns.Select(k => "\"" + k + "\""));
            var updateSql = updateColumns.Count == 0
                ? ""
                : " DO UPDATE SET " + string.Join(", ", updateColumns.Select(c => "\"" + c + "\" = @p_" + c));
            return $"INSERT INTO \"{table}\" ({columnsSql}) VALUES ({valuesSql}) ON CONFLICT ({keysSql}){updateSql}";
        }

        if (provider == "mysql")
        {
            var columnsSql = string.Join(", ", columns.Select(c => "`" + c + "`"));
            var valuesSql = string.Join(", ", columns.Select(c => "@p_" + c));
            var updateSql = updateColumns.Count == 0
                ? ""
                : " ON DUPLICATE KEY UPDATE " + string.Join(", ", updateColumns.Select(c => "`" + c + "` = VALUES(`" + c + "`)"));
            return $"INSERT INTO `{table}` ({columnsSql}) VALUES ({valuesSql}){updateSql}";
        }

        if (provider == "mssql")
        {
            var sourceColumns = string.Join(", ", columns.Select(c => "@p_" + c + " AS [" + c + "]"));
            var updateSql = updateColumns.Count == 0
                ? ""
                : " WHEN MATCHED THEN UPDATE SET " + string.Join(", ", updateColumns.Select(c => "target.[" + c + "] = source.[" + c + "]"));
            var onSql = string.Join(" AND ", keyColumns.Select(k => "target.[" + k + "] = source.[" + k + "]"));
            var insertColumns = string.Join(", ", columns.Select(c => "[" + c + "]"));
            var insertValues = string.Join(", ", columns.Select(c => "source.[" + c + "]"));
            return $"MERGE INTO [{table}] WITH (HOLDLOCK) AS target " +
                   $"USING (SELECT {sourceColumns}) AS source ON {onSql}{updateSql} " +
                   $"WHEN NOT MATCHED THEN INSERT ({insertColumns}) VALUES ({insertValues});";
        }

        throw new InvalidOperationException($"DB.Upsert: неподдерживаемый провайдер: {provider}");
    }
}
