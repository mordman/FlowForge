using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using StackExchange.Redis;

namespace FlowForge.Blocks.Std;

/// <summary>IKeyValueCache in-memory (dev/тесты) (§4.14 DB-08).</summary>
public sealed class InMemoryKeyValueCache : IKeyValueCache
{
    private sealed record Entry(string Value, DateTimeOffset? ExpiresAt);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public Task<string?> GetAsync(string key, CancellationToken ct)
        => Task.FromResult(Alive(key) ? _entries[key].Value : null);

    public Task SetAsync(string key, string value, TimeSpan? timeToLive, CancellationToken ct)
    {
        _entries[key] = new Entry(value,
            timeToLive is { } ttl ? DateTimeOffset.UtcNow + ttl : null);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string key, CancellationToken ct)
    {
        _entries.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(string key, CancellationToken ct)
        => Task.FromResult(Alive(key));

    private bool Alive(string key)
        => _entries.TryGetValue(key, out var entry)
            && (entry.ExpiresAt is null || entry.ExpiresAt > DateTimeOffset.UtcNow);
}

/// <summary>IKeyValueCache на StackExchange.Redis 3.5 (§4.14 DB-08).</summary>
public sealed class RedisKeyValueCache(string configuration) : IKeyValueCache
{
    private readonly ConnectionMultiplexer _redis = ConnectionMultiplexer.Connect(configuration);

    public Task<string?> GetAsync(string key, CancellationToken ct)
    {
        var value = _redis.GetDatabase().StringGet(key);
        return Task.FromResult<string?>(value.IsNull ? null : value.ToString());
    }

    public Task SetAsync(string key, string value, TimeSpan? timeToLive, CancellationToken ct)
        => Task.FromResult(_redis.GetDatabase().StringSet(
            key, value, timeToLive, StackExchange.Redis.When.Always));

    public Task DeleteAsync(string key, CancellationToken ct)
    {
        _redis.GetDatabase().KeyDelete(key);
        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(string key, CancellationToken ct)
        => Task.FromResult(_redis.GetDatabase().KeyExists(key));
}

/// <summary>IDocumentStore in-memory (dev/тесты) (§4.14 DB-07).</summary>
public sealed class InMemoryDocumentStore : IDocumentStore
{
    private readonly ConcurrentDictionary<string, List<JsonObject>> _collections = new(StringComparer.Ordinal);

    public Task<IReadOnlyList<JsonObject>> QueryAsync(
        string database, string collection, JsonObject filter, JsonObject? sort, int limit, CancellationToken ct)
    {
        var documents = _collections.GetOrAdd(
            $"{database}/{collection}", _ => []).AsQueryable();
        var matched = documents.Where(d => Matches(d, filter)).ToList();
        if (sort is { Count: > 0 })
        {
            var ordered = sort.First();
            var field = ordered.Key;
            var descending = ordered.Value?.GetValue<int>() < 0;
            var comparer = Comparer<JsonNode?>.Create(CompareNodes);
            matched = descending
                ? [.. matched.OrderByDescending(d => d[field], comparer)]
                : [.. matched.OrderBy(d => d[field], comparer)];
        }

        return Task.FromResult<IReadOnlyList<JsonObject>>([.. matched.Take(limit)]);
    }

    internal void Seed(string database, string collection, params JsonObject[] documents)
        => _collections.GetOrAdd($"{database}/{collection}", _ => [.. documents]);

    private static int CompareNodes(JsonNode? left, JsonNode? right)
    {
        if (left is JsonValue leftValue && leftValue.TryGetValue<double>(out var leftNumber)
            && right is JsonValue rightValue && rightValue.TryGetValue<double>(out var rightNumber))
            return leftNumber.CompareTo(rightNumber);
        return string.CompareOrdinal(left?.ToString(), right?.ToString());
    }

    private static bool Matches(JsonObject document, JsonObject filter)
    {
        foreach (var kv in filter)
        {
            if (!JsonNode.DeepEquals(document[kv.Key], kv.Value))
                return false;
        }

        return true;
    }
}

/// <summary>IDocumentStore на MongoDB.Driver 3.14 (§4.14 DB-07): filter — JSON → BsonDocument.</summary>
public sealed class MongoDocumentStore(string connectionString) : IDocumentStore
{
    private readonly IMongoClient _client = new MongoClient(connectionString);

    public async Task<IReadOnlyList<JsonObject>> QueryAsync(
        string database, string collection, JsonObject filter, JsonObject? sort, int limit, CancellationToken ct)
    {
        var collectionHandle = _client.GetDatabase(database)
            .GetCollection<BsonDocument>(collection);
        var filterDefinition = BsonSerializer
            .Deserialize<BsonDocument>(filter.ToJsonString());
        var cursor = await collectionHandle.FindAsync(filterDefinition, cancellationToken: ct);
        var result = new List<JsonObject>();
        await foreach (var document in cursor.ToAsyncEnumerable())
        {
            result.Add(JsonNode.Parse(document.ToJson())!.AsObject());
            if (result.Count >= limit)
                break;
        }

        return result;
    }
}
