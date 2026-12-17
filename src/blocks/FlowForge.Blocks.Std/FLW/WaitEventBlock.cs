namespace FlowForge.Blocks.Std;

/// <summary>FLW-13 WaitEvent: пауза run до внешнего события по eventKey (§4.16):
/// вебхук POST /runs/{id}/events доставляет payload — узёл выпускает его в main.
/// Исполняется движком графа.</summary>
[Block("FLW.WaitEvent", "1.0.0", Category = "FLW", DisplayName = "WaitEvent (ожидание события)")]
public sealed class WaitEventBlock : IBlock
{
    public string TypeId => "FLW.WaitEvent";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "eventKey": { "type": "string", "title": "Ключ события (вебхук-токен)" }
          },
          "required": ["eventKey"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => throw new EngineOnlyException(
            "FLW.WaitEvent исполняется движком графа (§4.16): пауза/возобновление по внешнему событию");
}
