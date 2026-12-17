using System.Collections.Concurrent;

namespace FlowForge.Blocks;

/// <summary>Сообщение чат-сессии (§4.16): роль user/assistant/system, текст, файл.</summary>
public sealed record ChatMessage(
    string SessionId, string Role, string Text, string? FileRef = null,
    DateTimeOffset? At = null)
{
    public DateTimeOffset EffectiveAt => At ?? DateTimeOffset.UtcNow;
}

/// <summary>Чат-сессия виджета (§4.16): привязана к узлу INT.ChatTrigger сценария.</summary>
public sealed record ChatSession(
    string SessionId, string WorkflowId, string NodeId, string Title,
    List<ChatMessage> History, DateTimeOffset CreatedAt, DateTimeOffset LastActivityAt);

/// <summary>Хранилище чат-сессий (§4.16). Ко-хостится с движком (§8); вынос в
/// отдельный сервис (ChatGateway) не меняет контракт.</summary>
public interface IChatSessionStore
{
    Task<ChatSession> CreateSessionAsync(
        string workflowId, string nodeId, string? title, CancellationToken ct = default);
    Task<ChatSession?> GetAsync(string sessionId, CancellationToken ct = default);
    Task<IReadOnlyList<ChatMessage>> GetHistoryAsync(string sessionId, CancellationToken ct = default);
    Task AppendAsync(string sessionId, ChatMessage message, CancellationToken ct = default);
}

/// <summary>Доставка сообщений в чат-виджет в реальном времени (§4.16): каждый
/// INT.ChatMessage в сценарии приходит в сессию по мере исполнения — потоковый ответ.</summary>
public interface IChatNotifier
{
    Task PublishAsync(string sessionId, ChatMessage message, CancellationToken ct = default);
}

/// <summary>In-memory чат-сессии (M2): потокобезопасны, история по сессии.</summary>
public sealed class InMemoryChatSessions : IChatSessionStore
{
    private readonly ConcurrentDictionary<string, ChatSession> _sessions = new(StringComparer.Ordinal);
    private int _counter;

    public Task<ChatSession> CreateSessionAsync(
        string workflowId, string nodeId, string? title, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var sessionId = "chat-" + Guid.NewGuid().ToString("N")[..12];
        var now = DateTimeOffset.UtcNow;
        var session = new ChatSession(
            sessionId, workflowId, nodeId, title ?? $"Чат {Interlocked.Increment(ref _counter)}",
            [], now, now);
        _sessions[sessionId] = session;
        return Task.FromResult(session);
    }

    public Task<ChatSession?> GetAsync(string sessionId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_sessions.TryGetValue(sessionId, out var session) ? session : null);
    }

    public Task<IReadOnlyList<ChatMessage>> GetHistoryAsync(
        string sessionId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!_sessions.TryGetValue(sessionId, out var session))
            throw new KeyNotFoundException($"чат-сессия {sessionId} не найдена");
        lock (session.History)
        {
            IReadOnlyList<ChatMessage> history = [.. session.History.OrderBy(m => m.EffectiveAt)];
            return Task.FromResult(history);
        }
    }

    public Task AppendAsync(string sessionId, ChatMessage message, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!_sessions.TryGetValue(sessionId, out var session))
            throw new KeyNotFoundException($"чат-сессия {sessionId} не найдена");
        lock (session.History)
        {
            session.History.Add(message);
        }
        return Task.CompletedTask;
    }
}

/// <summary>Локальные детерминированные эмбеддинги для vector-памяти чата (§4.16):
/// bag-of-words по хешу слов → 256-мерный L2-нормированный вектор (не семантические
/// эмбеддинги; замена на IAI-провайдер — M3 без смены контракта ChatMemory).</summary>
public static class ChatTextEmbeddings
{
    public const int Dimensions = 256;

    public static double[] Embed(string text)
    {
        var vector = new double[Dimensions];
        foreach (var word in (text ?? "").ToLowerInvariant().Split(
                     [' ', '.', ',', '!', '?', ';', ':', '(', ')', '\n', '\r', '\t'],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var hash = (uint)word.Aggregate(2166136261u, (acc, ch) => (acc ^ ch) * 16777619u);
            vector[hash % Dimensions] += 1;
        }
        var norm = Math.Sqrt(vector.Sum(v => v * v));
        if (norm > 0)
            for (var i = 0; i < Dimensions; i++)
                vector[i] /= norm;
        return vector;
    }

    public static double Cosine(double[] a, double[] b)
        => a.Zip(b, (x, y) => x * y).Sum();
}
