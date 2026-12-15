using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>VAR-02 GetVariable: чтение переменной в поле item (§1.7).</summary>
[Block("VAR.GetVariable", "1.0.0", Category = "VAR", DisplayName = "GetVariable (переменная)")]
public sealed class GetVariableBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "VAR.GetVariable";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "name": { "type": "string" },
            "scope": { "type": "string", "enum": ["run", "workflowStatic", "project", "env"], "default": "run" },
            "targetField": { "type": "string", "default": "value" },
            "default": { "type": "string", "title": "Значение, если переменной нет (выражение)" }
          },
          "required": ["name"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var name = ctx.Config.Get<string>("name")
            ?? throw new InvalidOperationException("VAR.GetVariable: config.name обязателен");
        var targetField = ctx.Config.Get<string>("targetField") ?? "value";
        var defaultTemplate = ctx.Config.Get<string>("default");

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var json = item.Json.DeepClone().AsObject();
            if (ctx.Vars.TryGet(name, out var value) && value is System.Text.Json.Nodes.JsonNode node)
                json[targetField] = node.DeepClone();
            else if (defaultTemplate is not null)
                json[targetField] = Engine.EvaluateToNode(defaultTemplate, ExpressionBridge.Context(ctx, item));
            else
                json[targetField] = null;
            items.Add(new Item(json));
        }

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items }));
    }
}
