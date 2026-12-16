using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>Общее для MQ-блоков (§4.12): kind-роутинг брокера, интерполяция topic/payload/headers.</summary>
internal static class MqBlockSupport
{
    public static async Task<BlockResult> PublishAsync(
        IMqBrokerRouter mq, BlockContext ctx, string kind, string blockName, CancellationToken ct)
    {
        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var topic = engine.Interpolate(ctx.Config.Get<string>("topic")
            ?? throw new InvalidOperationException($"{blockName}: config.topic обязателен"), ectx);
        var payload = engine.Interpolate(ctx.Config.Get<string>("payload")
            ?? throw new InvalidOperationException($"{blockName}: config.payload обязателен"), ectx);
        var key = ctx.Config.Get<string>("key") is { Length: > 0 } keyTemplate
            ? engine.Interpolate(keyTemplate, ectx) : null;

        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        if (ctx.Config["headers"] is JsonObject configured)
            foreach (var kv in configured)
                headers[kv.Key] = engine.Interpolate(kv.Value?.ToString() ?? "", ectx);

        var broker = mq.Get(kind);
        var outputs = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            await broker.PublishAsync(new MqMessage(topic, key, payload, headers), ct);
            outputs.Add(item.WithJson(j =>
            {
                j["published"] = true;
                j["topic"] = topic;
                return j;
            }));
        }

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = outputs });
    }

    public static async Task<BlockResult> ConsumeAsync(
        IMqBrokerRouter mq, BlockContext ctx, string kind, string blockName, CancellationToken ct)
    {
        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var topic = engine.Interpolate(ctx.Config.Get<string>("topic")
            ?? throw new InvalidOperationException($"{blockName}: config.topic обязателен"), ectx);
        var queue = ctx.Config.Get<string>("queue") is { Length: > 0 } queueTemplate
            ? engine.Interpolate(queueTemplate, ectx) : null;
        var maxMessages = Math.Max(1, ctx.Config.Get<int?>("maxMessages") ?? 10);
        var timeoutMs = Math.Max(100, ctx.Config.Get<int?>("timeoutMs") ?? 5_000);

        var messages = await mq.Get(kind).ConsumeAsync(topic, queue, maxMessages, timeoutMs, ct);
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. messages.Select(m => new Item(new JsonObject
            {
                ["topic"] = m.Topic,
                ["key"] = m.Key,
                ["payload"] = TryParseJson(m.Payload),
                ["headers"] = ToHeaders(m.Headers),
            }))],
        });

        static JsonNode? TryParseJson(string payload)
        {
            try
            {
                return JsonNode.Parse(payload);
            }
            catch (System.Text.Json.JsonException)
            {
                return JsonValue.Create(payload);   // не-JSON тело — как строка
            }
        }

        static JsonObject ToHeaders(IReadOnlyDictionary<string, string> headers)
        {
            var json = new JsonObject();
            foreach (var kv in headers)
                json[kv.Key] = kv.Value;
            return json;
        }
    }
}

[Block("MQ.RabbitPublish", "1.0.0", Category = "MQ", DisplayName = "RabbitPublish")]
public sealed class RabbitPublishBlock(IMqBrokerRouter mq) : IBlock
{
    public string TypeId => "MQ.RabbitPublish";
    public string Version => "1.0.0";
    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        { "type": "object", "properties": {
            "topic": { "type": "string", "title": "Exchange" },
            "key": { "type": "string", "title": "Routing key (выражение)" },
            "payload": { "type": "string", "title": "Тело (выражение)" },
            "headers": { "type": "object", "additionalProperties": { "type": "string" } } },
          "required": ["topic", "payload"] }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => MqBlockSupport.PublishAsync(mq, ctx, "rabbit", TypeId, ct);
}

[Block("MQ.RabbitConsume", "1.0.0", Category = "MQ", DisplayName = "RabbitConsume")]
public sealed class RabbitConsumeBlock(IMqBrokerRouter mq) : IBlock
{
    public string TypeId => "MQ.RabbitConsume";
    public string Version => "1.0.0";
    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        { "type": "object", "properties": {
            "topic": { "type": "string", "title": "Очередь/обменник" },
            "queue": { "type": "string" },
            "maxMessages": { "type": "integer", "default": 10 },
            "timeoutMs": { "type": "integer", "default": 5000 } },
          "required": ["topic"] }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => MqBlockSupport.ConsumeAsync(mq, ctx, "rabbit", TypeId, ct);
}

[Block("MQ.KafkaProduce", "1.0.0", Category = "MQ", DisplayName = "KafkaProduce")]
public sealed class KafkaProduceBlock(IMqBrokerRouter mq) : IBlock
{
    public string TypeId => "MQ.KafkaProduce";
    public string Version => "1.0.0";
    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        { "type": "object", "properties": {
            "topic": { "type": "string" },
            "key": { "type": "string", "title": "Ключ партиции (выражение)" },
            "payload": { "type": "string" },
            "headers": { "type": "object", "additionalProperties": { "type": "string" } } },
          "required": ["topic", "payload"] }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => MqBlockSupport.PublishAsync(mq, ctx, "kafka", TypeId, ct);
}

[Block("MQ.KafkaConsume", "1.0.0", Category = "MQ", DisplayName = "KafkaConsume")]
public sealed class KafkaConsumeBlock(IMqBrokerRouter mq) : IBlock
{
    public string TypeId => "MQ.KafkaConsume";
    public string Version => "1.0.0";
    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        { "type": "object", "properties": {
            "topic": { "type": "string" },
            "group": { "type": "string", "title": "Consumer group → queue-сегмент" },
            "maxMessages": { "type": "integer", "default": 10 },
            "timeoutMs": { "type": "integer", "default": 5000 } },
          "required": ["topic"] }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => MqBlockSupport.ConsumeAsync(mq, ctx, "kafka", TypeId, ct);
}

[Block("MQ.MqttPublish", "1.0.0", Category = "MQ", DisplayName = "MqttPublish")]
public sealed class MqttPublishBlock(IMqBrokerRouter mq) : IBlock
{
    public string TypeId => "MQ.MqttPublish";
    public string Version => "1.0.0";
    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        { "type": "object", "properties": {
            "topic": { "type": "string", "title": "MQTT-топик" },
            "payload": { "type": "string" },
            "headers": { "type": "object", "additionalProperties": { "type": "string" } } },
          "required": ["topic", "payload"] }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => MqBlockSupport.PublishAsync(mq, ctx, "mqtt", TypeId, ct);
}

[Block("MQ.MqttSubscribe", "1.0.0", Category = "MQ", DisplayName = "MqttSubscribe")]
public sealed class MqttSubscribeBlock(IMqBrokerRouter mq) : IBlock
{
    public string TypeId => "MQ.MqttSubscribe";
    public string Version => "1.0.0";
    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        { "type": "object", "properties": {
            "topic": { "type": "string", "title": "Подписка (wildcards +/#)" },
            "maxMessages": { "type": "integer", "default": 10 },
            "timeoutMs": { "type": "integer", "default": 5000 } },
          "required": ["topic"] }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => MqBlockSupport.ConsumeAsync(mq, ctx, "mqtt", TypeId, ct);
}
