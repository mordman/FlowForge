using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>VAR-01 SetVariable: установка переменной, scope: run/workflowStatic/project/env (§1.7).</summary>
[Block("VAR.SetVariable", "1.0.0", Category = "VAR", DisplayName = "SetVariable (переменная)")]
public sealed class SetVariableBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "VAR.SetVariable";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "name": { "type": "string" },
            "value": { "type": "string", "title": "Значение (выражение или литерал)" },
            "scope": { "type": "string", "enum": ["run", "workflowStatic", "project", "env"], "default": "run" }
          },
          "required": ["name"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var name = ctx.Config.Get<string>("name")
            ?? throw new InvalidOperationException("VAR.SetVariable: config.name обязателен");
        var scope = ctx.Config.Get<string>("scope") ?? "run";
        var valueTemplate = ctx.Config.Get<string>("value");

        var value = valueTemplate is null
            ? null
            : Engine.EvaluateToNode(valueTemplate, ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault()));
        ctx.Vars.Set(name, value, scope);

        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [.. ctx.Input.Items] }));
    }
}
