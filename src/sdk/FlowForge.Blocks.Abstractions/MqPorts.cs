using System.Text.Json.Nodes;

namespace FlowForge.Blocks;

/// <summary>Сообщение брокера (§4.12): topic/ключ/тело/заголовки.</summary>
public sealed record MqMessage(
    string Topic,
    string? Key,
    string Payload,
    IReadOnlyDictionary<string, string> Headers);

/// <summary>Порт брокера сообщений (§4.12): RabbitMQ/Kafka/MQTT — реализации в Std;
/// живые интеграции — матрица §16.</summary>
public interface IMqBroker
{
    Task PublishAsync(MqMessage message, CancellationToken ct);

    Task<IReadOnlyList<MqMessage>> ConsumeAsync(
        string topic, string? queue, int maxMessages, int timeoutMs, CancellationToken ct);
}

/// <summary>Роутер брокеров: kind = rabbit | kafka | mqtt | memory (§4.12).
/// Хост регистрирует свой с нужными endpoint'ами.</summary>
public interface IMqBrokerRouter
{
    IMqBroker Get(string kind);
}

/// <summary>Порт KV-кэша (§4.14 DB-08): Redis — реализация в Std.</summary>
public interface IKeyValueCache
{
    Task<string?> GetAsync(string key, CancellationToken ct);

    Task SetAsync(string key, string value, TimeSpan? timeToLive, CancellationToken ct);

    Task DeleteAsync(string key, CancellationToken ct);

    Task<bool> ExistsAsync(string key, CancellationToken ct);
}

/// <summary>Порт документного хранилища (§4.14 DB-07): MongoDB — реализация в Std.</summary>
public interface IDocumentStore
{
    Task<IReadOnlyList<JsonObject>> QueryAsync(
        string database, string collection, JsonObject filter, JsonObject? sort,
        int limit, CancellationToken ct);
}
