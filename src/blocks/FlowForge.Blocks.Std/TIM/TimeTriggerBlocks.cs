using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>TIM-02 IntervalTrigger: периодический запуск (§4.5) — валидация
/// интервала + вычисление следующего срабатывания; сам поллинг ведёт Scheduler
/// (§10), в run-контексте — passthrough/payload (как TIM.CronTrigger).</summary>
[Block("TIM.IntervalTrigger", "1.0.0", Category = "TIM", DisplayName = "IntervalTrigger (период)")]
public sealed class IntervalTriggerBlock : IBlock
{
    public string TypeId => "TIM.IntervalTrigger";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "intervalSec": { "type": "integer", "minimum": 1, "maximum": 31536000,
                             "title": "Интервал, секунд" },
            "payload": { "type": "object" }
          },
          "required": ["intervalSec"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var intervalSec = ctx.Config.Get<int?>("intervalSec")
            ?? throw new InvalidOperationException("TIM.IntervalTrigger: config.intervalSec обязателен");
        if (intervalSec is < 1 or > 31_536_000)
            throw new InvalidOperationException(
                $"TIM.IntervalTrigger: интервал должен быть 1..31536000 с, получено {intervalSec}");

        ct.ThrowIfCancellationRequested();
        if (ctx.Input.Items.Count > 0)
            return Task.FromResult(StartBlock.Passthrough(ctx.Input.Items));

        var payload = (ctx.Config["payload"] as JsonObject)?.DeepClone().AsObject() ?? [];
        payload["__intervalSec"] = intervalSec;
        payload["__nextRun"] = DateTimeOffset.UtcNow.AddSeconds(intervalSec);
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [new Item(payload)] }));
    }
}

/// <summary>TIM-03 ScheduleOnce: однократно в заданное время (§4.5) — в
/// run-контексте решает «пора/не пора» (пусто до наступления at); Scheduler
/// ставит запуск на момент at.</summary>
[Block("TIM.ScheduleOnce", "1.0.0", Category = "TIM", DisplayName = "ScheduleOnce (однократно)")]
public sealed class ScheduleOnceBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "TIM.ScheduleOnce";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "at": { "type": "string", "title": "Момент ISO-8601 (выражение)" },
            "payload": { "type": "object" }
          },
          "required": ["at"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var atSpec = Engine.Interpolate(ctx.Config.Get<string>("at")
            ?? throw new InvalidOperationException("TIM.ScheduleOnce: config.at обязателен"), ectx);
        if (!DateTimeOffset.TryParse(atSpec, out var at))
            throw new InvalidOperationException($"TIM.ScheduleOnce: не ISO-8601: '{atSpec}'");

        ct.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        if (now < at)
            return Task.FromResult(new BlockResult(
                new Dictionary<string, List<Item>> { ["main"] = [] }));   // не время — пусто

        if (ctx.Input.Items.Count > 0)
            return Task.FromResult(StartBlock.Passthrough(ctx.Input.Items));
        var payload = (ctx.Config["payload"] as JsonObject)?.DeepClone().AsObject() ?? [];
        payload["__scheduledAt"] = at;
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [new Item(payload)] }));
    }
}

/// <summary>TIM-04 BusinessCalendar: рабочие дни/праздники (§4.5) — маршрутизация
/// портов business/nonBusiness; workdays — ISO-дни недели (1=Пн…7=Вс),
/// holidays — список дат, либо поле weekend (сб/вс) по умолчанию.</summary>
[Block("TIM.BusinessCalendar", "1.0.0", Category = "TIM", DisplayName = "BusinessCalendar (календарь)")]
public sealed class BusinessCalendarBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "TIM.BusinessCalendar";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "date": { "type": "string", "title": "Дата/время (выражение; пусто — сейчас)" },
            "workdays": { "type": "array", "items": { "type": "integer", "minimum": 1, "maximum": 7 },
                          "default": [1, 2, 3, 4, 5], "title": "Рабочие дни ISO (1=Пн…7=Вс)" },
            "holidays": { "type": "array", "items": { "type": "string" },
                          "title": "Праздники yyyy-MM-dd" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var dateSpec = ctx.Config.Get<string>("date") is { Length: > 0 } template
            ? Engine.Interpolate(template, ectx) : null;
        if (!DateTimeOffset.TryParse(dateSpec ?? "", out var date))
            date = DateTimeOffset.UtcNow;

        var workdays = (ctx.Config.Get<JsonArray?>("workdays") ?? [1, 2, 3, 4, 5])
            .Select(d => (int)d!).ToHashSet();
        var holidays = (ctx.Config.Get<JsonArray?>("holidays") ?? [])
            .Select(h => h?.ToString() ?? "").ToHashSet(StringComparer.Ordinal);
        var isoDay = ((int)date.DayOfWeek == 0 ? 7 : (int)date.DayOfWeek);   // ISO: Пн=1
        var isoDate = date.ToString("yyyy-MM-dd");

        var ports = new Dictionary<string, List<Item>> { ["business"] = [], ["nonBusiness"] = [] };
        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var json = item.Json.DeepClone().AsObject();
            json["__isoWeekday"] = isoDay;
            json["__isBusinessDay"] = workdays.Contains(isoDay) && !holidays.Contains(isoDate);
            (workdays.Contains(isoDay) && !holidays.Contains(isoDate)
                ? ports["business"] : ports["nonBusiness"]).Add(new Item(json));
        }
        if (ctx.Input.Items.Count == 0)
        {
            var receipt = new Item(new JsonObject
            {
                ["__isoWeekday"] = isoDay,
                ["__isBusinessDay"] = workdays.Contains(isoDay) && !holidays.Contains(isoDate),
            });
            (workdays.Contains(isoDay) && !holidays.Contains(isoDate)
                ? ports["business"] : ports["nonBusiness"]).Add(receipt);
        }
        return Task.FromResult(new BlockResult(ports));
    }
}
