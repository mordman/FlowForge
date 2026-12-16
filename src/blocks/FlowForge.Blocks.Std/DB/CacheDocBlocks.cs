using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>DB-08 RedisCache: get/set/delete/exists через IKeyValueCache (§4.14);
/// Redis-реализация в Std, InMemory — для тестов и dev.</summary>
[Block("DB.RedisCache", "1.0.0", Category = "DB", DisplayName = "RedisCache (KV-кэш)")]
public sealed class RedisCacheBlock(IKeyValueCache cache) : IBlock
{
    public string TypeId => "DB.RedisCache";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "operation": { "type": "string", "enum": ["get", "set", "delete", "exists"], "default": "get" },
            "key": { "type": "string", "title": "Ключ (выражение)" },
            "value": { "type": "string", "title": "Значение для set (выражение)" },
            "ttlSeconds": { "type": "integer", "title": "TTL для set" },
            "outputField": { "type": "string", "default": "cacheValue" }
          },
          "required": ["operation", "key"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var operation = ctx.Config.Get<string>("operation")
            ?? throw new InvalidOperationException("DB.RedisCache: config.operation обязателен");
        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var key = engine.Interpolate(ctx.Config.Get<string>("key")
            ?? throw new InvalidOperationException("DB.RedisCache: config.key обязателен"), ectx);
        var outputField = ctx.Config.Get<string>("outputField") ?? "cacheValue";

        switch (operation)
        {
            case "get":
            {
                var value = await cache.GetAsync(key, ct);
                return new BlockResult(new Dictionary<string, List<Item>>
                {
                    ["main"] = [.. ctx.Input.Items.Select(i => i.WithJson(j =>
                    {
                        j[outputField] = value is null ? null : TryParseJson(value);
                        j["cacheHit"] = value is not null;
                        return j;
                    }))],
                });
            }

            case "set":
            {
                var value = engine.Interpolate(ctx.Config.Get<string>("value")
                    ?? throw new InvalidOperationException("DB.RedisCache: config.value обязателен для set"), ectx);
                var ttlSeconds = ctx.Config.Get<int?>("ttlSeconds");
                await cache.SetAsync(key, value,
                    ttlSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null, ct);
                return new BlockResult(new Dictionary<string, List<Item>>
                {
                    ["main"] = [.. ctx.Input.Items.Select(i => i.WithJson(j =>
                    {
                        j["cacheStored"] = true;
                        j["cacheKey"] = key;
                        return j;
                    }))],
                });
            }

            case "delete":
            {
                await cache.DeleteAsync(key, ct);
                return new BlockResult(new Dictionary<string, List<Item>>
                {
                    ["main"] = [new Item(new JsonObject { ["deleted"] = true, ["key"] = key })],
                });
            }

            case "exists":
            {
                var exists = await cache.ExistsAsync(key, ct);
                return new BlockResult(new Dictionary<string, List<Item>>
                {
                    ["main"] = [new Item(new JsonObject { ["key"] = key, ["exists"] = exists })],
                });
            }

            default:
                throw new InvalidOperationException($"DB.RedisCache: неизвестная операция {operation}");
        }
    }

    private static JsonNode? TryParseJson(string value)
    {
        try
        {
            return JsonNode.Parse(value);
        }
        catch (System.Text.Json.JsonException)
        {
            return JsonValue.Create(value);
        }
    }
}

/// <summary>DB-07 MongoQuery: документы по фильтру через IDocumentStore (§4.14);
/// MongoDB.Driver — реализация в Std.</summary>
[Block("DB.MongoQuery", "1.0.0", Category = "DB", DisplayName = "MongoQuery (документы)")]
public sealed class MongoQueryBlock(IDocumentStore documents) : IBlock
{
    public string TypeId => "DB.MongoQuery";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "database": { "type": "string" },
            "collection": { "type": "string" },
            "filter": { "type": "object", "title": "JSON-фильтр; строковые значения — выражения" },
            "sort": { "type": "object", "title": "{ поле: 1 | -1 }" },
            "limit": { "type": "integer", "default": 100 }
          },
          "required": ["database", "collection"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var database = ctx.Config.Get<string>("database")
            ?? throw new InvalidOperationException("DB.MongoQuery: config.database обязателен");
        var collection = ctx.Config.Get<string>("collection")
            ?? throw new InvalidOperationException("DB.MongoQuery: config.collection обязателен");
        var limit = Math.Max(1, ctx.Config.Get<int?>("limit") ?? 100);

        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var filter = ctx.Config["filter"] as JsonObject ?? [];
        var interpolated = new JsonObject();
        foreach (var kv in filter)
        {
            var raw = kv.Value;
            interpolated[kv.Key] = raw is JsonValue value && value.TryGetValue<string>(out var template)
                ? TryParseJson(engine.Interpolate(template, ectx))
                : raw?.DeepClone();
        }

        JsonObject? sort = null;
        if (ctx.Config["sort"] is JsonObject sortConfigured)
        {
            sort = [];
            foreach (var kv in sortConfigured)
                sort[kv.Key] = kv.Value?.DeepClone();
        }

        var documentsFound = await documents.QueryAsync(
            database, collection, interpolated, sort, limit, ct);
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. documentsFound.Select(d => new Item(d))],
        });
    }

    private static JsonNode? TryParseJson(string value)
    {
        try
        {
            return JsonNode.Parse(value);
        }
        catch (System.Text.Json.JsonException)
        {
            return JsonValue.Create(value);
        }
    }
}
