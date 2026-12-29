using System.Text.Json;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using Microsoft.EntityFrameworkCore;

namespace FlowForge.Persistence;

/// <summary>
/// M6 (§4.16, ADR-0009): тикеты форм/согласований — persist в БД (form_tickets): рестарт
/// Gateway не теряет открытые карточки, кворум-решения накапливаются в строке.
/// Паттерн DbCredentialHub (§9): синглтон поверх DbContextOptions — короткие EF-операции;
/// consume/append атомарны per-процесс (семафор), как в InMemoryFormTicketStore.
/// Подпись не хранится: пересчитывается из секрета при чтении (ротация секрета не оставляет
/// «мёртвых» строк; VerifySignature всегда консистентен с текущим секретом).
/// Деградация: старая БД без form_tickets (до follow-up D) → in-memory (StorageMode=fallback) —
/// поведение M0–M6 сохраняется, как у RoleAccessStore для role_access.
/// </summary>
public sealed class DbFormTicketStore(
    DbContextOptions<FlowForgeDbContext> options, string tenantId, string secret) : IFormTicketStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly object _sync = new();
    private readonly SemaphoreSlim _gate = new(1, 1);   // атомарность consume/append per-процесс
    private InMemoryFormTicketStore? _fallback;          // легаси-БД без form_tickets

    /// <summary>db | fallback (легаси-БД без form_tickets — in-memory, как до follow-up D).</summary>
    public string StorageMode => _fallback is null ? "db" : "fallback";

    public async Task<FormTicket> IssueAsync(FormTicket ticket, CancellationToken ct = default)
    {
        var signed = ticket with { Signature = FormTokenSecurity.Sign(ticket.Token, secret) };
        if (await TryDbAsync(async db =>
        {
            db.FormTickets.Add(ToRow(signed));
            db.FormTickets.RemoveRange(
                db.FormTickets.Where(t => t.ExpiresAt < DateTime.UtcNow));   // §4.16: зачистка истёкших при выдаче
            await db.SaveChangesAsync(ct);
        }, ct))
            return signed;
        await _fallback!.IssueAsync(ticket, ct);   // подпись пересчитается тем же секретом
        return signed;
    }

    public async Task<FormTicket?> GetAsync(string token, CancellationToken ct = default)
    {
        FormTicket? ticket = null;
        if (await TryDbAsync(async db =>
        {
            var row = await db.FormTickets.AsNoTracking().FirstOrDefaultAsync(t => t.Token == token, ct);
            ticket = row is null ? null : FromRow(row);
        }, ct))
            return ticket;
        return await _fallback!.GetAsync(token, ct);
    }

    public async Task<FormTicket?> FindAsync(string runId, string eventKey, CancellationToken ct = default)
    {
        FormTicket? ticket = null;
        if (await TryDbAsync(async db =>
        {
            var row = await db.FormTickets.AsNoTracking()
                .Where(t => t.RunId == runId && t.EventKey == eventKey && !t.Used)
                .OrderBy(t => t.IssuedAt)
                .FirstOrDefaultAsync(ct);
            ticket = row is null ? null : FromRow(row);
        }, ct))
            return ticket;
        return await _fallback!.FindAsync(runId, eventKey, ct);
    }

    public async Task AppendDecisionAsync(string token, JsonObject decision, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            FormTicketEntity? row = null;
            var readOk = await TryDbAsync(async db =>
            {
                row = await db.FormTickets.AsNoTracking().FirstOrDefaultAsync(t => t.Token == token, ct);
            }, ct);
            if (!readOk)
            {
                await _fallback!.AppendDecisionAsync(token, decision, ct);   // валидация дублей/отсутствия — та же
                return;
            }
            if (row is null)
                throw new KeyNotFoundException($"тикет {token} не найден");

            var by = decision["by"]?.ToString();
            var decisions = ParseDecisions(row.DecisionsJson);
            if (decisions.Any(d => d["by"]?.ToString() == by))
                throw new InvalidOperationException($"согласующий {by} уже голосовал");
            decisions.Add((JsonObject)decision.DeepClone()!);
            var updated = SerializeDecisions(decisions);

            if (!await TryDbAsync(async db =>
            {
                var fresh = await db.FormTickets.FirstOrDefaultAsync(t => t.Token == token, ct);
                if (fresh is null)
                    return;   // параллельно погашен (single-use) — решения не сохранить
                fresh.DecisionsJson = updated;
                await db.SaveChangesAsync(ct);
            }, ct))
                await _fallback!.AppendDecisionAsync(token, decision, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<FormTicket?> ConsumeAsync(string token, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            FormTicket? consumed = null;
            if (await TryDbAsync(async db =>
            {
                // S16 (аудит 2026-12-29): атомарный single-use consume — UPDATE … WHERE Used=false:
                // гонка между репликами больше не возвращает один и тот же тикет дважды
                var claimed = await db.FormTickets
                    .Where(t => t.Token == token && !t.Used)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.Used, true), ct);
                if (claimed == 0)
                    return;   // не найден либо уже погашен (single-use) → null
                var row = await db.FormTickets.AsNoTracking()
                    .FirstOrDefaultAsync(t => t.Token == token, ct);
                if (row is null)
                    return;
                consumed = FromRow(row);
            }, ct))
                return consumed;
            return await _fallback!.ConsumeAsync(token, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool VerifySignature(FormTicket ticket)
        => FormTokenSecurity.Verify(ticket.Token, ticket.Signature, secret);

    // ── хранилище ─────────────────────────────────────────────────────────

    private async Task<bool> TryDbAsync(Func<FlowForgeDbContext, Task> action, CancellationToken ct)
    {
        if (_fallback is not null)
            return false;
        try
        {
            using var db = new FlowForgeDbContext(options);
            await action(db);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;   // отмена запроса — не деградация
        }
        catch (Exception)
        {
            // легаси-БД без form_tickets → in-memory (как RoleAccessStore для role_access)
            lock (_sync)
            {
                _fallback ??= new InMemoryFormTicketStore(secret);
            }
            return false;
        }
    }

    private FormTicketEntity ToRow(FormTicket ticket) => new()
    {
        Token = ticket.Token,
        TenantId = tenantId,
        WorkflowId = ticket.WorkflowId,
        RunId = ticket.RunId,
        NodeId = ticket.NodeId,
        EventKey = ticket.EventKey,
        Kind = ticket.Kind,
        Title = ticket.Title,
        FieldsJson = SerializeFields(ticket.Fields),
        OptionsJson = JsonSerializer.Serialize(ticket.Options, Json),
        Quorum = ticket.Quorum,
        DecisionsJson = SerializeDecisions(ticket.Decisions),
        Used = ticket.Used,
        ExpiresAt = ticket.ExpiresAt.UtcDateTime,
        IssuedAt = DateTime.UtcNow,
    };

    private FormTicket FromRow(FormTicketEntity row) => new(
        row.Token,
        FormTokenSecurity.Sign(row.Token, secret),   // подпись не хранится — пересчитывается
        row.WorkflowId, row.RunId, row.NodeId, row.EventKey, row.Kind, row.Title,
        ParseFields(row.FieldsJson), ParseStrings(row.OptionsJson), row.Quorum,
        ParseDecisions(row.DecisionsJson), row.Used, new DateTimeOffset(row.ExpiresAt, TimeSpan.Zero));

    private sealed record FieldDto(string? Name, string? Label, string? Type, bool Required, IReadOnlyList<string>? Options);

    private static string SerializeFields(IReadOnlyList<FormField> fields)
        => JsonSerializer.Serialize(
            fields.Select(f => new FieldDto(f.Name, f.Label, f.Type, f.Required, f.Options)), Json);

    private static IReadOnlyList<FormField> ParseFields(string json)
    {
        try
        {
            var dtos = JsonSerializer.Deserialize<List<FieldDto>>(json, Json);
            return dtos is null ? [] : [.. dtos.Select(ToField)];
        }
        catch (JsonException)
        {
            return [];   // битая строка — поля пусты, тикет не теряем
        }

        static FormField ToField(FieldDto dto) => new(
            dto.Name ?? "", dto.Label ?? dto.Name ?? "", dto.Type ?? "text", dto.Required, dto.Options);
    }

    private static IReadOnlyList<string> ParseStrings(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string SerializeDecisions(IReadOnlyList<JsonObject> decisions)
    {
        var array = new JsonArray();
        foreach (var decision in decisions)
            array.Add(decision.DeepClone());
        return array.ToJsonString();
    }

    private static List<JsonObject> ParseDecisions(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is JsonArray array)
                return [.. array.OfType<JsonObject>()];
        }
        catch (JsonException)
        {
            // битая строка — решения начинаются заново
        }
        return [];
    }
}
