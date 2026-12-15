using System.Globalization;

namespace FlowForge.Blocks.Std;

/// <summary>FLW-12 Delay: пауза или ожидание до времени; maxMs ограничивает сверху (§4.5).</summary>
[Block("FLW.Delay", "1.0.0", Category = "FLW", DisplayName = "Delay (пауза)")]
public sealed class DelayBlock : IBlock
{
    public string TypeId => "FLW.Delay";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "ms": { "type": "integer", "minimum": 0, "title": "Пауза, мс" },
            "until": { "type": "string", "title": "Или до времени (ISO 8601)" },
            "maxMs": { "type": "integer", "default": 300000, "title": "Предел паузы" }
          }
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var maxMs = ctx.Config.Get<int?>("maxMs") ?? 300_000;
        var delayMs = 0;

        if (ctx.Config.Get<int?>("ms") is { } ms)
        {
            delayMs = ms;
        }
        else if (ctx.Config.Get<string>("until") is { } until)
        {
            if (DateTimeOffset.TryParse(until, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var untilAt))
                delayMs = (int)Math.Max(0, (untilAt - DateTimeOffset.UtcNow).TotalMilliseconds);
        }

        if (delayMs > maxMs)
            throw new InvalidOperationException("FLW.Delay: " + delayMs + " мс превышает maxMs=" + maxMs);

        if (delayMs > 0)
            await Task.Delay(delayMs, ct);
        else
            ct.ThrowIfCancellationRequested();

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = [.. ctx.Input.Items] });
    }
}
