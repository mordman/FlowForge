using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using MQTTnet;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace FlowForge.Blocks.Std;

/// <summary>Внутрипроцессный брокер для тестов и dev (kind = "memory") (§4.12).</summary>
public sealed class InMemoryMqBroker : IMqBroker
{
    private readonly ConcurrentQueue<MqMessage> _messages = new();

    public Task PublishAsync(MqMessage message, CancellationToken ct)
    {
        _messages.Enqueue(message);
        return Task.CompletedTask;
    }

    public async Task<IReadOnlyList<MqMessage>> ConsumeAsync(
        string topic, string? queue, int maxMessages, int timeoutMs, CancellationToken ct)
    {
        var result = new List<MqMessage>();
        var deadline = Environment.TickCount64 + timeoutMs;
        while (result.Count < maxMessages)
        {
            if (_messages.TryDequeue(out var message) && Matches(message, topic))
                result.Add(message);
            else if (Environment.TickCount64 >= deadline)
                break;
            else
                await Task.Delay(10, ct);
        }

        return result;

        static bool Matches(MqMessage message, string topic)
            => topic == "#" || message.Topic == topic
                || (topic.EndsWith('#') && message.Topic.StartsWith(topic[..^1], StringComparison.Ordinal));
    }
}

/// <summary>Роутер брокеров: rabbit (RabbitMQ.Client), kafka (Confluent.Kafka),
/// mqtt (MQTTnet), memory (InMemory). Хост переопределяет своими endpoint'ами.</summary>
public sealed class DefaultMqBrokerRouter : IMqBrokerRouter
{
    private readonly Dictionary<string, IMqBroker> _brokers;

    public DefaultMqBrokerRouter(IEnumerable<KeyValuePair<string, IMqBroker>> brokers)
        => _brokers = new Dictionary<string, IMqBroker>(
            brokers, StringComparer.OrdinalIgnoreCase);

    public IMqBroker Get(string kind)
        => _brokers.TryGetValue(kind, out var broker)
            ? broker
            : throw new InvalidOperationException(
                $"MQ: брокер {kind} не зарегистрирован (kind = rabbit|kafka|mqtt|memory)");
}

/// <summary>RabbitMQ через RabbitMQ.Client 7 (async) (§4.12).
/// (аудит low, issue #68): соединение — персистентное: раньше каждый publish/consume
/// открывал и закрывал TCP+AMQP-хендшейк (брокер — синглтон DI, кеш живёт с процессом);
/// AutomaticRecoveryEnabled восстанавливает соединение после сетевых сбоев
/// (топология — AutomaticTopologyRecovery по умолчанию). Каналы дёшевы — по одному
/// на операцию, как рекомендует RabbitMQ (соединение дорогое, канал лёгкий).</summary>
public sealed class RabbitMqBroker(string host, int port, string username, string password) : IMqBroker
{
    private readonly ConnectionFactory _factory = new()
    {
        HostName = host,
        Port = port,
        UserName = username,
        Password = password,
        AutomaticRecoveryEnabled = true,   // реконнект при сбое сети — прозрачно для вызывающих
    };
    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private IConnection? _connection;

    /// <summary>Ленивое единственное соединение на процесс брокера; recovery держит его живым.</summary>
    private async Task<IConnection> GetConnectionAsync(CancellationToken ct)
    {
        if (_connection is { } existing)
            return existing;
        await _connectionLock.WaitAsync(ct);
        try
        {
            if (_connection is { } created)
                return created;
            _connection = await _factory.CreateConnectionAsync(ct);
            return _connection;
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    public async Task PublishAsync(MqMessage message, CancellationToken ct)
    {
        var connection = await GetConnectionAsync(ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
        var properties = new BasicProperties();
        if (message.Headers.Count > 0)
            properties.Headers = message.Headers.ToDictionary(
                kv => kv.Key, kv => (object)kv.Value);
        await channel.BasicPublishAsync(
            exchange: message.Topic,
            routingKey: message.Key ?? "",
            mandatory: false,
            basicProperties: properties,
            body: Encoding.UTF8.GetBytes(message.Payload),
            cancellationToken: ct);
    }

    public async Task<IReadOnlyList<MqMessage>> ConsumeAsync(
        string topic, string? queue, int maxMessages, int timeoutMs, CancellationToken ct)
    {
        var queueName = queue ?? topic;
        var result = new List<MqMessage>();
        var connection = await GetConnectionAsync(ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
        var deadline = Environment.TickCount64 + timeoutMs;
        while (result.Count < maxMessages && Environment.TickCount64 < deadline)
        {
            var gotten = await channel.BasicGetAsync(queueName, autoAck: true, ct);
            if (gotten is null)
            {
                await Task.Delay(50, ct);
                continue;
            }

            var headers = new Dictionary<string, string>(StringComparer.Ordinal);
            if (gotten.BasicProperties.Headers is { } raw)
                foreach (var kv in raw)
                    headers[kv.Key] = kv.Value?.ToString() ?? "";
            result.Add(new MqMessage(
                gotten.RoutingKey,
                gotten.BasicProperties.MessageId,
                Encoding.UTF8.GetString(gotten.Body.ToArray()),
                headers));
        }

        return result;
    }
}

/// <summary>Kafka через Confluent.Kafka 2.16 (§4.12): topic=topic, key=partition key,
/// queue=group (consumer group).</summary>
public sealed class KafkaMqBroker(string bootstrapServers) : IMqBroker
{
    public async Task PublishAsync(MqMessage message, CancellationToken ct)
    {
        using var producer = new Confluent.Kafka.ProducerBuilder<string, string>(
            new Confluent.Kafka.ProducerConfig { BootstrapServers = bootstrapServers }).Build();
        await producer.ProduceAsync(message.Topic, new Confluent.Kafka.Message<string, string>
        {
            Key = message.Key ?? message.Topic,
            Value = message.Payload,
        }, ct);
    }

    public Task<IReadOnlyList<MqMessage>> ConsumeAsync(
        string topic, string? queue, int maxMessages, int timeoutMs, CancellationToken ct)
    {
        return Task.Run<IReadOnlyList<MqMessage>>(() =>
        {
            using var consumer = new Confluent.Kafka.ConsumerBuilder<string, string>(
                new Confluent.Kafka.ConsumerConfig
                {
                    BootstrapServers = bootstrapServers,
                    GroupId = queue ?? "flowforge",
                    AutoOffsetReset = Confluent.Kafka.AutoOffsetReset.Earliest,
                    EnableAutoCommit = true,
                }).Build();
            consumer.Subscribe(topic);
            var result = new List<MqMessage>();
            var deadline = Environment.TickCount64 + timeoutMs;
            while (result.Count < maxMessages)
            {
                var remaining = (int)Math.Max(0, deadline - Environment.TickCount64);
                var consumed = consumer.Consume(TimeSpan.FromMilliseconds(Math.Max(50, Math.Min(500, remaining))));
                if (consumed is null)
                    break;
                result.Add(new MqMessage(
                    consumed.Topic, consumed.Message.Key, consumed.Message.Value,
                    new Dictionary<string, string>()));
            }

            consumer.Close();
            return result;
        }, ct);
    }
}

/// <summary>MQTT через MQTTnet 5 (§4.12): publish — connect+publish; subscribe —
/// connect+subscribe+окно ожидания сообщений.</summary>
public sealed class MqttMqBroker(string host, int port) : IMqBroker
{
    public async Task PublishAsync(MqMessage message, CancellationToken ct)
    {
        var client = new MqttClientFactory().CreateMqttClient();
        var options = new MQTTnet.MqttClientOptionsBuilder()
            .WithTcpServer(host, port).Build();
        await client.ConnectAsync(options, ct);
        await client.PublishAsync(
            new MqttApplicationMessageBuilder()
                .WithTopic(message.Topic)
                .WithPayload(message.Payload)
                .Build(), ct);
        await client.DisconnectAsync(cancellationToken: ct);
    }

    public async Task<IReadOnlyList<MqMessage>> ConsumeAsync(
        string topic, string? queue, int maxMessages, int timeoutMs, CancellationToken ct)
    {
        var client = new MqttClientFactory().CreateMqttClient();
        var received = new ConcurrentQueue<MqMessage>();
        client.ApplicationMessageReceivedAsync += args =>
        {
            received.Enqueue(new MqMessage(
                args.ApplicationMessage.Topic,
                null,
                args.ApplicationMessage.ConvertPayloadToString(),
                new Dictionary<string, string>()));
            return Task.CompletedTask;
        };

        var options = new MQTTnet.MqttClientOptionsBuilder()
            .WithTcpServer(host, port).Build();
        await client.ConnectAsync(options, ct);
        await client.SubscribeAsync(
            new MqttClientSubscribeOptionsBuilder().WithTopicFilter(topic).Build(), ct);

        var result = new List<MqMessage>();
        var deadline = Environment.TickCount64 + timeoutMs;
        while (result.Count < maxMessages)
        {
            if (received.TryDequeue(out var message))
                result.Add(message);
            else if (Environment.TickCount64 >= deadline)
                break;
            else
                await Task.Delay(10, ct);
        }

        await client.UnsubscribeAsync(
            new MqttClientUnsubscribeOptionsBuilder().WithTopicFilter(topic).Build(), ct);
        await client.DisconnectAsync(cancellationToken: ct);
        return result;
    }
}
