using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>TIM-01 CronTrigger: активация по cron-расписанию (5-6 полей: мин час день месяц день_недели
/// [год]); расписание валидируется, фактическую активацию даёт Scheduler (M1.3c). В run-контексте —
/// payload-триггер (как FLW.Start).</summary>
[Block("TIM.CronTrigger", "1.0.0", Category = "TIM", DisplayName = "CronTrigger (расписание)")]
public sealed class CronTriggerBlock : IBlock
{
    public string TypeId => "TIM.CronTrigger";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "expr": { "type": "string", "title": "Cron: мин час день месяц день_недели [год]" },
            "timezone": { "type": "string", "default": "Europe/Moscow" },
            "misfire": { "type": "string", "enum": ["catchUpOne", "fireAndProceed", "skip"], "default": "catchUpOne" },
            "overlap": { "type": "string", "enum": ["skip", "queue", "allow"], "default": "skip" },
            "payload": { "type": "object", "title": "Payload запуска (без движка)" }
          },
          "required": ["expr"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var expr = ctx.Config.Get<string>("expr")
            ?? throw new InvalidOperationException("TIM.CronTrigger: config.expr обязателен");
        Validate(expr);

        ct.ThrowIfCancellationRequested();
        if (ctx.Input.Items.Count > 0)
            return Task.FromResult(StartBlock.Passthrough(ctx.Input.Items));

        var payload = (ctx.Config["payload"] as JsonObject)?.DeepClone().AsObject() ?? [];
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [new Item(payload)] }));
    }

    /// <summary>Структурная валидация cron (5-6 полей, допустимые символы; диапазоны/шаги — M1.3c).</summary>
    public static void Validate(string expr)
    {
        var parts = expr.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 5 or > 6)
            throw new InvalidOperationException(
                $"TIM.CronTrigger: cron должен иметь 5-6 полей, получено {parts.Length}: '{expr}'");
        foreach (var part in parts)
            foreach (var ch in part)
                if (ch is not (>= '0' and <= '9' or '*' or '-' or ',' or '/' or '?' or 'L' or 'W' or '#'))
                    throw new InvalidOperationException(
                        $"TIM.CronTrigger: недопустимый символ '{ch}' в поле '{part}' (expr '{expr}')");
    }
}
