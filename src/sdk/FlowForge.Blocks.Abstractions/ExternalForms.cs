using System.Text.Json.Nodes;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace FlowForge.Blocks;

/// <summary>Поле динамической формы (§4.16): имя, метка, тип, обязательность, опции.</summary>
public sealed record FormField(
    string Name, string Label, string Type, bool Required, IReadOnlyList<string>? Options = null);

/// <summary>Тикет формы/карточки (§4.16): подписанный single-use токен.
/// form — публичная форма (запускает run); approval — карточка согласования (возобновляет run).</summary>
public sealed record FormTicket(
    string Token,
    string Signature,
    string WorkflowId,
    string? RunId,
    string NodeId,
    string EventKey,
    string Kind,                                  // form | approval
    string Title,
    IReadOnlyList<FormField> Fields,
    IReadOnlyList<string> Options,
    int Quorum,
    List<JsonObject> Decisions,
    bool Used,
    DateTimeOffset ExpiresAt);

/// <summary>HMAC-SHA256 подписи токенов форм (§4.16): публичная подписанная ссылка.</summary>
public static class FormTokenSecurity
{
    public static string NewToken()
        => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public static string Sign(string token, string secret)
    {
        using var hmac = new HMACSHA256(System.Text.Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
    }

    public static bool Verify(string token, string signature, string secret)
        => CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(Sign(token, secret)),
            System.Text.Encoding.UTF8.GetBytes(signature ?? ""));
}

/// <summary>Хранилище тикетов форм/согласований (§4.16): single-use consume,
/// поиск по runId+eventKey (quorum-накопление решений).</summary>
public interface IFormTicketStore
{
    Task<FormTicket> IssueAsync(FormTicket ticket, CancellationToken ct = default);
    Task<FormTicket?> GetAsync(string token, CancellationToken ct = default);
    Task<FormTicket?> FindAsync(string runId, string eventKey, CancellationToken ct = default);
    Task AppendDecisionAsync(string token, JsonObject decision, CancellationToken ct = default);
    Task<FormTicket?> ConsumeAsync(string token, CancellationToken ct = default);
    bool VerifySignature(FormTicket ticket);
}

/// <summary>In-memory реализация (M2): потокобезопасна, single-use consume атомарен.</summary>
public sealed class InMemoryFormTicketStore(string secret = "flowforge-forms-dev") : IFormTicketStore
{
    private readonly ConcurrentDictionary<string, FormTicket> _tickets = new(StringComparer.Ordinal);

    public Task<FormTicket> IssueAsync(FormTicket ticket, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var signed = ticket with { Signature = FormTokenSecurity.Sign(ticket.Token, secret) };
        _tickets[ticket.Token] = signed;
        return Task.FromResult(signed);
    }

    public Task<FormTicket?> GetAsync(string token, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_tickets.TryGetValue(token, out var ticket) ? ticket : null);
    }

    public Task<FormTicket?> FindAsync(string runId, string eventKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var ticket = _tickets.Values.FirstOrDefault(t =>
            t.RunId == runId && t.EventKey == eventKey && !t.Used);
        return Task.FromResult(ticket);
    }

    public Task AppendDecisionAsync(string token, JsonObject decision, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!_tickets.TryGetValue(token, out var ticket))
            throw new KeyNotFoundException($"тикет {token} не найден");
        lock (ticket.Decisions)
        {
            var by = decision["by"]?.ToString();
            if (ticket.Decisions.Any(d => d["by"]?.ToString() == by))
                throw new InvalidOperationException($"согласующий {by} уже голосовал");
            ticket.Decisions.Add(decision);
        }
        return Task.CompletedTask;
    }

    public Task<FormTicket?> ConsumeAsync(string token, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!_tickets.TryGetValue(token, out var ticket))
            return Task.FromResult<FormTicket?>(null);
        var consumed = ticket with { Used = true };
        _tickets[token] = consumed;
        return Task.FromResult<FormTicket?>(consumed);
    }

    public bool VerifySignature(FormTicket ticket)
        => FormTokenSecurity.Verify(ticket.Token, ticket.Signature, secret);
}
