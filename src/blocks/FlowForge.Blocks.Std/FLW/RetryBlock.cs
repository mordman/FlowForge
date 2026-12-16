namespace FlowForge.Blocks.Std;

/// <summary>FLW-11 Retry: повтор региона-тела по политике (times/intervalMs/backoff);
/// тело = нисходящий регион до Join/контейнера; исполняется движком.</summary>
[Block("FLW.Retry", "1.0.0", Category = "FLW", DisplayName = "Retry (повтор региона)")]
public sealed class RetryBlock : IBlock
{
    public string TypeId => "FLW.Retry";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "times": { "type": "integer", "default": 3, "minimum": 1 },
            "intervalMs": { "type": "integer", "default": 1000, "minimum": 0 },
            "backoff": { "type": "string", "enum": ["fixed", "linear", "exponential"], "default": "exponential" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => throw new EngineOnlyException(
            "FLW.Retry исполняется движком графа (§5.1): подключите RunExecutor (M1.3)");
}
