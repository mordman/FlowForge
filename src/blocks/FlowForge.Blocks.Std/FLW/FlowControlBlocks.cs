using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>Бизнес-ошибка сценария (§4.2 FLW.Throw): код + сообщение;
/// наследует InvalidOperationException — уходит в onError движка и ловится FLW.TryCatchFinally.</summary>
public sealed class WorkflowException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

/// <summary>FLW-02 Sequence: контейнер-последовательность (§4.2) — визуальная
/// группировка шагов; транзит items (движок исполняет дочерние узлы по порядку).</summary>
[Block("FLW.Sequence", "1.0.0", Category = "FLW", DisplayName = "Sequence (группа)")]
public sealed class SequenceBlock : IBlock
{
    public string TypeId => "FLW.Sequence";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "title": { "type": "string", "title": "Название группы" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(StartBlock.Passthrough(ctx.Input.Items));
    }
}

/// <summary>FLW-06 While: итератор до условия (§4.2) — генерирует items
/// (__whileIndex = 0..N), пока condition истинно; предохранитель maxIterations.
/// Условие видит $item.index (номер генерируемой итерации) и $vars.</summary>
[Block("FLW.While", "1.0.0", Category = "FLW", DisplayName = "While (итератор до условия)")]
public sealed class WhileBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "FLW.While";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "condition": { "type": "string", "title": "Условие продолжения (={{ $item.index < 5 }})" },
            "maxIterations": { "type": "integer", "default": 1000, "minimum": 1, "maximum": 100000,
                                "title": "Предохранитель цикла" }
          },
          "required": ["condition"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var condition = ctx.Config.Get<string>("condition")
            ?? throw new InvalidOperationException("FLW.While: config.condition обязателен");
        var maxIterations = Math.Clamp(ctx.Config.Get<int?>("maxIterations") ?? 1000, 1, 100_000);

        var items = new List<Item>();
        var baseJson = ctx.Input.Items.Count > 0
            ? ctx.Input.Items[0].Json.DeepClone().AsObject()
            : [];
        for (var index = 0; index < maxIterations; index++)
        {
            ct.ThrowIfCancellationRequested();
            var ectx = ExpressionBridge.Context(ctx, new Item(baseJson), index);
            if (!Engine.IsTrue(condition, ectx))
                break;
            var iteration = baseJson.DeepClone().AsObject();
            iteration["__whileIndex"] = index;
            items.Add(new Item(iteration));
        }
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = items }));
    }
}

/// <summary>FLW-14 BreakContinue: управление циклом (§4.2) — маршрутизация
/// прохода: break (остановить цикл), continue (перейти к следующей итерации),
/// иначе pass (продолжить шаги прохода).</summary>
[Block("FLW.BreakContinue", "1.0.0", Category = "FLW", DisplayName = "BreakContinue (управление)")]
public sealed class BreakContinueBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "FLW.BreakContinue";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "breakCondition": { "type": "string", "title": "Прервать цикл, если истинно" },
            "continueCondition": { "type": "string", "title": "К следующей итерации, если истинно" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var breakCondition = ctx.Config.Get<string>("breakCondition");
        var continueCondition = ctx.Config.Get<string>("continueCondition");
        if (breakCondition is null && continueCondition is null)
            throw new InvalidOperationException(
                "FLW.BreakContinue: нужен breakCondition или continueCondition");

        var ports = new Dictionary<string, List<Item>>
        {
            ["pass"] = [],
            ["break"] = [],
            ["continue"] = [],
        };
        for (var i = 0; i < ctx.Input.Items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = ctx.Input.Items[i];
            var ectx = ExpressionBridge.Context(ctx, item, i);
            var json = item.Json.DeepClone().AsObject();
            if (breakCondition is not null && Engine.IsTrue(breakCondition, ectx))
            {
                json["__loopBreak"] = true;
                ports["break"].Add(new Item(json));
            }
            else if (continueCondition is not null && Engine.IsTrue(continueCondition, ectx))
            {
                json["__loopContinue"] = true;
                ports["continue"].Add(new Item(json));
            }
            else
            {
                ports["pass"].Add(new Item(json));
            }
        }
        return Task.FromResult(new BlockResult(ports));
    }
}

/// <summary>FLW-15 Throw: явная ошибка с кодом (§4.2) — уходит в onError
/// движка и ловится FLW.TryCatchFinally по коду/фильтру.</summary>
[Block("FLW.Throw", "1.0.0", Category = "FLW", DisplayName = "Throw (ошибка)")]
public sealed class ThrowBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "FLW.Throw";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "code": { "type": "string", "default": "BUSINESS_ERROR", "title": "Код ошибки" },
            "message": { "type": "string", "title": "Сообщение (выражение)" }
          },
          "required": ["message"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var code = Engine.Interpolate(ctx.Config.Get<string>("code") ?? "BUSINESS_ERROR", ectx);
        var message = Engine.Interpolate(ctx.Config.Get<string>("message")
            ?? throw new InvalidOperationException("FLW.Throw: config.message обязателен"), ectx);
        throw new WorkflowException(code, message);
    }
}

/// <summary>FLW-16 Compensate: регистрация компенсации саги (§4.2, §9) —
/// добавляет {nodeId, subWorkflowId, params, reason} в workflow-переменную
/// __compensations; выполнение при откате — движком саги (M5.2) или вручную
/// через FLW.SubWorkflow по этому списку.</summary>
[Block("FLW.Compensate", "1.0.0", Category = "FLW", DisplayName = "Compensate (компенсация)")]
public sealed class CompensateBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "FLW.Compensate";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "subWorkflowId": { "type": "string", "title": "Компенсирующий суб-сценарий" },
            "params": { "type": "object", "title": "Параметры (значения — выражения)" },
            "reason": { "type": "string", "title": "Причина (выражение)" }
          },
          "required": ["subWorkflowId"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var subWorkflowId = Engine.Interpolate(ctx.Config.Get<string>("subWorkflowId")
            ?? throw new InvalidOperationException("FLW.Compensate: config.subWorkflowId обязателен"), ectx);
        var reason = ctx.Config.Get<string>("reason") is { Length: > 0 } reasonTemplate
            ? Engine.Interpolate(reasonTemplate, ectx) : null;
        var parameters = new JsonObject();
        foreach (var (key, value) in ctx.Config.Get<JsonObject?>("params") ?? [])
            parameters[key] = Engine.EvaluateToNode(value?.ToString() ?? "", ectx)?.DeepClone()
                ?? value?.DeepClone();

        var registration = new JsonObject
        {
            ["nodeId"] = ctx.BlockId,
            ["subWorkflowId"] = subWorkflowId,
            ["params"] = parameters,
            ["reason"] = reason,
            ["registeredAt"] = DateTimeOffset.UtcNow,
        };
        var list = ctx.Vars.TryGet("__compensations", out var current) && current is JsonArray array
            ? array
            : [];
        list.Add(registration);
        ctx.Vars.Set("__compensations", list, "workflow");

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var json = item.Json.DeepClone().AsObject();
            json["__compensationRegistered"] = subWorkflowId;
            items.Add(new Item(json));
        }
        if (items.Count == 0)
            items.Add(new Item(new JsonObject { ["__compensationRegistered"] = subWorkflowId }));
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = items }));
    }
}

/// <summary>FLW-19 RemoveDuplicates: дедупликация items по ключу-выражению
/// (или всей JSON-строке, если key не задан) — первый экземпляр остаётся (§4.2).</summary>
[Block("FLW.RemoveDuplicates", "1.0.0", Category = "FLW", DisplayName = "RemoveDuplicates (дедупликация)")]
public sealed class RemoveDuplicatesBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "FLW.RemoveDuplicates";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "key": { "type": "string", "title": "Ключ-выражение (пусто — вся JSON-строка item)" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var keyExpr = ctx.Config.Get<string>("key");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var items = new List<Item>();
        for (var i = 0; i < ctx.Input.Items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = ctx.Input.Items[i];
            var signature = keyExpr is { Length: > 0 }
                ? Engine.EvaluateToNode(keyExpr, ExpressionBridge.Context(ctx, item, i))?.ToJsonString()
                : item.Json.ToJsonString();
            if (seen.Add(signature ?? "null"))
                items.Add(item);
        }
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = items }));
    }
}
