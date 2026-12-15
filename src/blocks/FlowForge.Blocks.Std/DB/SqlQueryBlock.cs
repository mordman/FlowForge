using System.Data.Common;
using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>DB-01 SqlQuery: SELECT → items; параметризация обязательна, maxRows — guard от выгрузки всей таблицы (§4.14).</summary>
[Block("DB.SqlQuery", "1.0.0", Category = "DB", DisplayName = "SqlQuery (SELECT → items)")]
public sealed class SqlQueryBlock : IBlock
{
    public string TypeId => "DB.SqlQuery";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string", "title": "sqlite | postgres | mysql | mssql | oracle" },
            "credential": { "type": "string", "title": "cred:// (connectionString)" },
            "query": { "type": "string", "title": "SELECT (только параметры @p)" },
            "parameters": { "type": "object", "additionalProperties": { "type": "string" } },
            "maxRows": { "type": "integer", "default": 1000, "minimum": 1 },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "query"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var query = ctx.Config.Get<string>("query")
            ?? throw new InvalidOperationException("DB.SqlQuery: config.query обязателен");
        var maxRows = ctx.Config.Get<int?>("maxRows") ?? 1_000;

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        await using var command = connection.CreateCommand();
        command.CommandText = query;
        command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
        DbBlockSupport.ApplyParameters(ctx, command, ctx.Config["parameters"] as JsonObject);

        await using var reader = await command.ExecuteReaderAsync(ct);
        var items = new List<Item>();
        var truncated = false;
        while (await reader.ReadAsync(ct))
        {
            if (items.Count >= maxRows)
            {
                truncated = true;
                break;
            }

            var row = new JsonObject();
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = DbBlockSupport.ToJsonNode(reader.IsDBNull(i) ? null : reader.GetValue(i));
            items.Add(new Item(row));
        }

        if (truncated && items.Count > 0)
            items[^1] = items[^1].WithJson(j => j["truncated"] = true);

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}
