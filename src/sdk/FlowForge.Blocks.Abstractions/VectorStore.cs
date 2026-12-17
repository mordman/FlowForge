using System.Text.Json.Nodes;

using System.Collections.Concurrent;

namespace FlowForge.Blocks;

/// <summary>Запись векторного индекса (LLM-05..07): id, вектор, метаданные item.</summary>
public sealed record VectorRecord(string Id, double[] Vector, JsonObject Metadata);

/// <summary>Совпадение поиска: id, косинусная близость, метаданные.</summary>
public sealed record VectorMatch(string Id, double Score, JsonObject Metadata);

/// <summary>Векторное хранилище (LLM-группа): Upsert/Search. Контракт не зависит от
/// реализации: in-memory (M3) → Qdrant/PGVector (M4) подменой DI-регистрации.</summary>
public interface IVectorStore
{
    Task UpsertAsync(
        string collection, IReadOnlyList<VectorRecord> records, CancellationToken ct = default);
    Task<IReadOnlyList<VectorMatch>> SearchAsync(
        string collection, double[] queryVector, int topK = 5, CancellationToken ct = default);
}

/// <summary>In-memory векторное хранилище: коллекции словарями, косинус, L2-нормировка
/// не требуется (косинус устойчив к масштабу).</summary>
public sealed class InMemoryVectorStore : IVectorStore
{
    private sealed class Collection
    {
        public Dictionary<string, VectorRecord> Records { get; } = new(StringComparer.Ordinal);
    }

    private readonly ConcurrentDictionary<string, Collection> _collections = new(StringComparer.Ordinal);

    public Task UpsertAsync(
        string collection, IReadOnlyList<VectorRecord> records, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var target = _collections.GetOrAdd(collection, _ => new Collection());
        lock (target.Records)
        {
            foreach (var record in records)
                target.Records[record.Id] = record;   // upsert по id
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<VectorMatch>> SearchAsync(
        string collection, double[] queryVector, int topK = 5, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!_collections.TryGetValue(collection, out var target))
            return Task.FromResult<IReadOnlyList<VectorMatch>>([]);
        lock (target.Records)
        {
            var queryNorm = Math.Sqrt(queryVector.Sum(v => v * v));
            IReadOnlyList<VectorMatch> matches =
            [
                .. target.Records.Values.Select(record =>
                {
                    var norm = Math.Sqrt(record.Vector.Sum(v => v * v));
                    var dot = queryVector.Zip(record.Vector, (a, b) => a * b).Sum();
                    var score = queryNorm > 0 && norm > 0 ? dot / (queryNorm * norm) : 0;
                    return new VectorMatch(record.Id, Math.Round(score, 6), record.Metadata);
                })
                .Where(m => m.Score > 0)
                .OrderByDescending(m => m.Score)
                .Take(Math.Max(1, topK)),
            ];
            return Task.FromResult(matches);
        }
    }
}
