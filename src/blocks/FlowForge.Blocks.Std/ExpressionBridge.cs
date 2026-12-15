using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>Мост BlockContext → ExpressionContext: $json/$item/$items/$vars/$now/$execution/$workflow (§2).
/// $params и $('Узел') подключает движок графа в M1.3; секреты — через $secrets.ref.</summary>
internal static class ExpressionBridge
{
    public static ExpressionContext Context(BlockContext ctx, Item? item = null, int index = 0) => new()
    {
        Json = item?.Json,
        ItemIndex = index,
        Items = [.. ctx.Input.Items.Select(i => i.Json)],
        Vars = ctx.Vars.Snapshot().ToDictionary(kv => kv.Key, kv => kv.Value.Value),
        Now = DateTimeOffset.UtcNow,
        RunId = ctx.RunId,
        WorkflowId = ctx.WorkflowId,
        NodeId = ctx.BlockId,
        NodeName = ctx.BlockId,
    };
}
