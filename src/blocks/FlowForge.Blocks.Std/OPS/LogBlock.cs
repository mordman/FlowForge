using System.Globalization;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>OPS-01 Log: запись в журнал с уровнем — дескриптор __log на первом item (§4.19).
/// Собирает и доставляет конвейер/audit middleware.</summary>
[Block("OPS.Log", "1.0.0", Category = "OPS", DisplayName = "Log (журнал)")]
public sealed class LogBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "OPS.Log";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "level": { "type": "string", "enum": ["debug", "info", "warn", "error"], "default": "info" },
            "message": { "type": "string", "title": "Шаблон (интерполяция {{ expr }})" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var level = ctx.Config.Get<string>("level") ?? "info";
        var message = ctx.Config.Get<string>("message") ?? string.Empty;

        var items = new List<Item>();
        for (var i = 0; i < ctx.Input.Items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = ctx.Input.Items[i];
            var json = item.Json.DeepClone().AsObject();
            if (i == 0)
            {
                var text = message.Length == 0
                    ? string.Empty
                    : Engine.Interpolate(message, ExpressionBridge.Context(ctx, item, i));
                json["__log"] = new JsonObject
                {
                    ["level"] = level,
                    ["message"] = text,
                    ["at"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                    ["runId"] = ctx.RunId,
                    ["blockId"] = ctx.BlockId,
                };
            }
            items.Add(new Item(json));
        }

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items }));
    }
}
