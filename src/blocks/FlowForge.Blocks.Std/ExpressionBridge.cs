using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>Мост BlockContext → ExpressionContext: $json/$item/$items/$vars/$params/$('Узел')/$now/
/// $execution/$workflow (§2). NodeOutputs и Params заполняет движок графа; секреты — $secrets.ref.</summary>
internal static class ExpressionBridge
{
    public static ExpressionContext Context(BlockContext ctx, Item? item = null, int index = 0) => new()
    {
        Json = item?.Json,
        ItemIndex = index,
        Items = [.. ctx.Input.Items.Select(i => i.Json)],
        NodeOutputs = ctx.EffectiveNodeOutputs,
        Params = ctx.EffectiveParams,
        Vars = ctx.Vars.Snapshot().ToDictionary(kv => kv.Key, kv => kv.Value.Value),
        Now = DateTimeOffset.UtcNow,
        RunId = ctx.RunId,
        WorkflowId = ctx.WorkflowId,
        NodeId = ctx.BlockId,
        NodeName = ctx.BlockId,
    };
}
