using System.Net;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using MQTTnet.Server;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M2.2c — MQ/Redis/Mongo (§4.12, §4.14): блоки через InMemory-порты,
/// MQTT — реальный e2e с in-process брокером MQTTnet.Server.</summary>
public sealed class MqBlocksTests
{
    private sealed class MemoryRouter : IMqBrokerRouter
    {
        public InMemoryMqBroker Broker { get; } = new();
        public int UnknownKindCalls;

        public IMqBroker Get(string kind)
        {
            if (kind == "memory")
                return Broker;
            UnknownKindCalls++;
            return Broker;   // тесты подменяют kind-специфику общим брокером
        }
    }

    private sealed class ThrowingRouter : IMqBrokerRouter
    {
        public IMqBroker Get(string kind)
            => throw new InvalidOperationException($"MQ: брокер {kind} не зарегистрирован");
    }

    private static JsonObject Config(string json) => (JsonNode.Parse(json) as JsonObject)!;
    private static List<Item> Run(BlockResult result, string port = "main")
        => [.. result.EffectivePorts.GetValueOrDefault(port) ?? []];
    private static Item ItemOf(string json) => new((JsonNode.Parse(json) as JsonObject)!);

    private static Task<BlockContext> Ctx(JsonObject config, IReadOnlyList<Item>? items = null)
        => Task.FromResult(TestBlocks.Ctx(config, items));

    [Fact]
    public async Task Mq_publish_and_consume_roundtrip_via_router()
    {
        var router = new MemoryRouter();
        var publish = new MqttPublishBlock(router);
        var consumed = await new MqttSubscribeBlock(router).ExecuteAsync(await Ctx(Config("""
            { "topic": "sensors/temperature", "maxMessages": 1, "timeoutMs": 300 }
            """)), CancellationToken.None);
        Assert.Empty(Run(consumed));   // пусто до публикации

        var published = await publish.ExecuteAsync(await Ctx(Config("""
            { "topic": "sensors/temperature", "payload": "{ \"celsius\": 21.5 }" }
            """), [ItemOf("{}")]), CancellationToken.None);
        Assert.True((bool)Run(published)[0].Json["published"]!);
        Assert.Equal("sensors/temperature", (string)Run(published)[0].Json["topic"]!);

        var after = await new MqttSubscribeBlock(router).ExecuteAsync(await Ctx(Config("""
            { "topic": "sensors/temperature", "maxMessages": 1, "timeoutMs": 300 }
            """)), CancellationToken.None);
        var message = Assert.Single(Run(after));
        var payload = message.Json["payload"]!.AsObject();
        Assert.Equal(21.5, (double)payload["celsius"]!);   // JSON-тело распарсилось
    }

    [Fact]
    public async Task Mq_headers_and_key_are_interpolated()
    {
        var router = new MemoryRouter();
        var block = new RabbitPublishBlock(router);
        var published = await block.ExecuteAsync(await Ctx(Config("""
            { "topic": "billing/invoices", "key": "={{ 'inv-42' }}",
              "payload": "invoice 42 ready",
              "headers": { "source": "={{ 'etl-daily' }}" } }
            """), [ItemOf("{}")]), CancellationToken.None);
        var item = Assert.Single(Run(published));
        Assert.True((bool)item.Json["published"]!);

        var messages = await router.Broker.ConsumeAsync(
            "billing/invoices", null, 5, 300, CancellationToken.None);
        var message = Assert.Single(messages);
        Assert.Equal("etl-daily", message.Headers["source"]);
        Assert.Equal("inv-42", message.Key);
    }

    [Fact]
    public async Task Mq_kafka_blocks_use_router()
    {
        var router = new MemoryRouter();
        await new KafkaProduceBlock(router).ExecuteAsync(await Ctx(Config("""
            { "topic": "events", "payload": "hello" }
            """), [ItemOf("{}")]), CancellationToken.None);
        var consumed = await new KafkaConsumeBlock(router).ExecuteAsync(await Ctx(Config("""
            { "topic": "events", "group": "ff", "maxMessages": 5, "timeoutMs": 300 }
            """)), CancellationToken.None);
        Assert.Single(Run(consumed));
    }

    [Fact]
    public async Task Mq_unknown_broker_kind_is_a_clear_error()
    {
        var block = new MqttPublishBlock(new ThrowingRouter());
        var ctx = TestBlocks.Ctx(Config("""{ "topic": "t", "payload": "p" }"""));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => block.ExecuteAsync(ctx, CancellationToken.None));
    }

    [Fact]
    public async Task Mqtt_real_broker_roundtrip_with_inprocess_server()
    {
        var port = GetFreeTcpPort();
        var server = new MqttServerFactory().CreateMqttServer(
            new MqttServerOptionsBuilder()
                .WithDefaultEndpoint()
                .WithDefaultEndpointBoundIPAddress(IPAddress.Loopback)
                .WithDefaultEndpointPort(port)
                .Build());
        await server.StartAsync();
        await Task.Delay(800);   // сервер должен начать слушать до connect
        try
        {
            var broker = new MqttMqBroker("127.0.0.1", port);

            var consumer = Task.Run(() => broker.ConsumeAsync(
                "sensors/#", null, 1, 8_000, CancellationToken.None));
            await Task.Delay(2_000);   // подписка должна установиться до publish
                                       // (под параллельной нагрузкой connect+subscribe дольше 300мс)
            await broker.PublishAsync(
                new MqMessage("sensors/humidity", null, "{\"rh\": 55}", new Dictionary<string, string>()), CancellationToken.None);
            var messages = await consumer;

            var message = Assert.Single(messages);
            Assert.Equal("sensors/humidity", message.Topic);
            Assert.Equal("{\"rh\": 55}", message.Payload);
        }
        finally
        {
            await server.StopAsync();
        }
    }

    private static int GetFreeTcpPort()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Fact]
    public async Task RedisCache_set_get_json_and_delete()
    {
        var cache = new InMemoryKeyValueCache();
        var block = new RedisCacheBlock(cache);

        var set = await block.ExecuteAsync(await Ctx(Config("""
            { "operation": "set", "key": "ff:rate-USD", "value": "{ \"rate\": 92.5 }" }
            """), [ItemOf("{}")]), CancellationToken.None);
        Assert.True((bool)Run(set)[0].Json["cacheStored"]!);

        var get = await new RedisCacheBlock(cache).ExecuteAsync(await Ctx(Config("""
            { "operation": "get", "key": "ff:rate-USD", "outputField": "rate" }
            """), [ItemOf("{}")]), CancellationToken.None);
        var item = Assert.Single(Run(get));
        Assert.True((bool)item.Json["cacheHit"]!);
        Assert.Equal(92.5, (double)item.Json["rate"]!.AsObject()["rate"]!);   // JSON-значение

        var missing = await new RedisCacheBlock(cache).ExecuteAsync(await Ctx(Config("""
            { "operation": "get", "key": "ff:none" }
            """), [ItemOf("{}")]), CancellationToken.None);
        Assert.False((bool)Run(missing)[0].Json["cacheHit"]!);
        Assert.Null((string?)Run(missing)[0].Json["cacheValue"]?.ToString());

        var deleted = await new RedisCacheBlock(cache).ExecuteAsync(await Ctx(Config("""
            { "operation": "delete", "key": "ff:rate-USD" }
            """)), CancellationToken.None);
        Assert.True((bool)Run(deleted)[0].Json["deleted"]!);

        var exists = await new RedisCacheBlock(cache).ExecuteAsync(await Ctx(Config("""
            { "operation": "exists", "key": "ff:rate-USD" }
            """)), CancellationToken.None);
        Assert.False((bool)Run(exists)[0].Json["exists"]!);
    }

    [Fact]
    public async Task RedisCache_ttl_expires_value()
    {
        var cache = new InMemoryKeyValueCache();
        var block = new RedisCacheBlock(cache);
        await block.ExecuteAsync(await Ctx(Config("""
            { "operation": "set", "key": "k", "value": "v", "ttlSeconds": 1 }
            """)), CancellationToken.None);

        var fresh = await new RedisCacheBlock(cache).ExecuteAsync(await Ctx(Config("""
            { "operation": "exists", "key": "k" }
            """)), CancellationToken.None);
        Assert.True((bool)Run(fresh)[0].Json["exists"]!);

        await Task.Delay(1_200);
        var expired = await new RedisCacheBlock(cache).ExecuteAsync(await Ctx(Config("""
            { "operation": "exists", "key": "k" }
            """)), CancellationToken.None);
        Assert.False((bool)Run(expired)[0].Json["exists"]!);
    }

    [Fact]
    public async Task MongoQuery_filters_sorts_and_limits()
    {
        var store = new InMemoryDocumentStore();
        store.Seed("crm", "customers",
            (JsonNode.Parse("""{ "name": "Ada", "region": "MSK", "amount": 100 }""") as JsonObject)!,
            (JsonNode.Parse("""{ "name": "Bob", "region": "SPB", "amount": 300 }""") as JsonObject)!,
            (JsonNode.Parse("""{ "name": "Cid", "region": "MSK", "amount": 200 }""") as JsonObject)!);
        var block = new MongoQueryBlock(store);

        var filtered = await block.ExecuteAsync(await Ctx(Config("""
            { "database": "crm", "collection": "customers",
              "filter": { "region": "MSK" }, "sort": { "amount": 1 }, "limit": 10 }
            """)), CancellationToken.None);
        var names = Run(filtered).Select(i => (string)i.Json["name"]!).ToArray();
        Assert.Equal(new[] { "Ada", "Cid" }, names);   // фильтр + сортировка по возрастанию

        var limited = await block.ExecuteAsync(await Ctx(Config("""
            { "database": "crm", "collection": "customers", "limit": 2 }
            """)), CancellationToken.None);
        Assert.Equal(2, Run(limited).Count);
    }

    [Fact]
    public async Task MongoQuery_filter_values_are_interpolated()
    {
        var store = new InMemoryDocumentStore();
        store.Seed("crm", "customers",
            (JsonNode.Parse("""{ "name": "Ada", "region": "MSK" }""") as JsonObject)!);
        var block = new MongoQueryBlock(store);

        var result = await block.ExecuteAsync(await Ctx(Config("""
            { "database": "crm", "collection": "customers",
              "filter": { "region": "={{ 'MSK' }}" } }
            """)), CancellationToken.None);
        Assert.Single(Run(result));
    }
}
