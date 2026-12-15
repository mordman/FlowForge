using System.Data.Common;
using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>DB-09 ExecuteScalar: одно значение (§4.14).</summary>
[Block("DB.ExecuteScalar", "1.0.0", Category = "DB", DisplayName = "ExecuteScalar (значение)")]
public sealed class ExecuteScalarBlock : IBlock
{
    public string TypeId => "DB.ExecuteScalar";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "sql": { "type": "string" },
            "parameters": { "type": "object", "additionalProperties": { "type": "string" } },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "sql"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var sql = ctx.Config.Get<string>("sql")
            ?? throw new InvalidOperationException("DB.ExecuteScalar: config.sql обязателен");

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
        DbBlockSupport.ApplyParameters(ctx, command, ctx.Config["parameters"] as JsonObject);

        var scalar = await command.ExecuteScalarAsync(ct);
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["value"] = DbBlockSupport.ToJsonNode(scalar is DBNull ? null : scalar),
            })],
        });
    }
}
