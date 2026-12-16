namespace FlowForge.Blocks.Std;

/// <summary>FLW-10 TryCatchFinally: структурный контейнер — try/catch/finally-порты;
/// тела исполняются движком; прямое исполнение запрещено.</summary>
[Block("FLW.TryCatchFinally", "1.0.0", Category = "FLW", DisplayName = "TryCatchFinally (обработка ошибок)")]
public sealed class TryCatchFinallyBlock : IBlock
{
    public string TypeId => "FLW.TryCatchFinally";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "includeBlockContext": { "type": "boolean", "default": true,
              "title": "В item ошибки: blockId/blockType/attempt/runId" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => throw new EngineOnlyException(
            "FLW.TryCatchFinally исполняется движком графа (§5.1): подключите RunExecutor (M1.3)");
}
