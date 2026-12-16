namespace FlowForge.Blocks.Std;

/// <summary>FLW-09 SubWorkflow: запуск суб-сценария — исполняется движком графа
/// (вложенный Run по workflowId, глубина ≤ 5); прямое исполнение запрещено.</summary>
[Block("FLW.SubWorkflow", "1.0.0", Category = "FLW", DisplayName = "SubWorkflow (суб-сценарий)")]
public sealed class SubWorkflowBlock : IBlock
{
    public string TypeId => "FLW.SubWorkflow";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "workflowId": { "type": "string", "title": "ID суб-сценария" },
            "version": { "type": "string", "title": "Версия (пусто = последняя)" },
            "params": { "type": "object", "title": "Параметры суб-сценария (выражения)" },
            "wait": { "type": "boolean", "default": true }
          },
          "required": ["workflowId"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => throw new EngineOnlyException(
            "FLW.SubWorkflow исполняется движком графа (§5.1): подключите RunExecutor (M1.3)");
}
