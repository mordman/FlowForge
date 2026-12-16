using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>OPS-02 AuditEvent: неизменяемый аудит-след §11.7 — успех/отказ/денайл любого выхода.</summary>
[Block("OPS.AuditEvent", "1.0.0", Category = "OPS", DisplayName = "AuditEvent (аудит-след)")]
public sealed class AuditEventBlock(IAuditSink audit) : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "OPS.AuditEvent";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "action": { "type": "string", "title": "Действие (напр. run.failed)" },
            "target": { "type": "string", "title": "Цель (выражение)" }
          },
          "required": ["action"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var action = ctx.Config.Get<string>("action")
            ?? throw new InvalidOperationException("OPS.AuditEvent: config.action обязателен");
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var target = ctx.Config.Get<string>("target") is { Length: > 0 } template
            ? Engine.Interpolate(template, ectx)
            : string.Empty;

        await audit.AuditAsync(new AuditEntry(
            ctx.TenantId, ctx.RunId, ctx.BlockId, ctx.BlockType, action, ctx.UserId,
            ErrorCode: null, At: DateTimeOffset.UtcNow), ct);

        var outJson = new JsonObject { ["action"] = action, ["target"] = target };
        return new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [.. ctx.Input.Items, new Item(outJson)] });
    }
}
