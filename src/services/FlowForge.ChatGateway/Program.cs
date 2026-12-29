// FlowForge.ChatGateway — сервис чатов (§8, M3.4): сессии виджета, REST
// /api/v1/chats/*, /widget, /hubs/chat (SignalR). Состояние сессий — здесь;
// движок сценариев (Gateway) работает через контракты SDK по HTTP:
// HttpChatSessionStore/HttpChatNotifier → /internal/sessions/*.

using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.ChatGateway;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSignalR();
builder.Services.AddHttpClient();
builder.Services.AddSingleton<FlowForge.Blocks.IChatSessionStore, InMemoryChatSessions>();
builder.Services.AddSingleton<FlowForge.Blocks.IChatNotifier, SignalRChatNotifier>();
builder.Services.AddSingleton<GatewayForwarder>();

// B8 (аудит 2026-12-29): /internal/* — сервисный токен платформы (симметрично H2 в Gateway):
// X-Internal-Token из Authentication:InternalSharedSecret; HttpChatStores шлёт его сам.
// Прод без секрета — fail-fast (аноним не должен читать историю чатов и инжектить сообщения).
var internalSecret = builder.Configuration["Authentication:InternalSharedSecret"];

var app = builder.Build();

if (app.Environment.IsProduction() && string.IsNullOrWhiteSpace(internalSecret))
    throw new InvalidOperationException(
        "FlowForge: Authentication:InternalSharedSecret не задан в Production — /internal/* чатов обязан быть закрыт сервисным токеном Gateway (B8, аудит 2026-12-29)");

app.MapHub<ChatHub>(ChatHub.Route);

var api = app.MapGroup("/api/v1").WithTags("FlowForge Chats v1");

// создание сессии: валидация INT.ChatTrigger в Gateway, состояние — здесь
api.MapPost("/chats/{workflowId}/{nodeId}", async (
    string workflowId, string nodeId, JsonObject body,
    FlowForge.Blocks.IChatSessionStore chats, GatewayForwarder gateway) =>
{
    if (!await gateway.ChatTriggerExistsAsync(workflowId, nodeId, CancellationToken.None))
        return Results.NotFound(new { error = $"чат {workflowId}/{nodeId} не найден" });

    var session = await chats.CreateSessionAsync(
        workflowId, nodeId, body["title"]?.ToString(), CancellationToken.None);
    return Results.Ok(new
    {
        sessionId = session.SessionId,
        title = session.Title,
        widgetUrl = $"/widget?workflowId={workflowId}&nodeId={nodeId}&session={session.SessionId}",
    });
});

// сообщение пользователя: append + запуск run в Gateway (fire-and-forget)
api.MapPost("/chats/{workflowId}/{nodeId}/messages", async (
    string workflowId, string nodeId, JsonObject body,
    FlowForge.Blocks.IChatSessionStore chats, GatewayForwarder gateway) =>
{
    var sessionId = body["sessionId"]?.ToString();
    var text = body["text"]?.ToString();
    if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(text))
        return Results.BadRequest(new { error = "нужны sessionId и text" });
    if (await chats.GetAsync(sessionId) is null)
        return Results.NotFound(new { error = $"чат-сессия {sessionId} не найдена" });

    await chats.AppendAsync(sessionId,
        new FlowForge.Blocks.ChatMessage(sessionId, "user", text), CancellationToken.None);

    var runId = await gateway.StartChatRunAsync(
        workflowId, nodeId, sessionId, text, CancellationToken.None);
    if (runId is null)
        return Results.NotFound(new { error = $"сценарий {workflowId} не найден" });
    return Results.Accepted($"/api/v1/chats/{sessionId}/history", new { runId, sessionId });
});

api.MapGet("/chats/{sessionId}/history", async (
    string sessionId, FlowForge.Blocks.IChatSessionStore chats, DateTime? since = null) =>
{
    try
    {
        var history = await chats.GetHistoryAsync(sessionId);
        if (since is { } moment)
            history = [.. history.Where(m => m.EffectiveAt > moment)];
        return Results.Ok(new
        {
            sessionId,
            messages = history.Select(m => new
            {
                role = m.Role,
                text = m.Text,
                fileRef = m.FileRef,
                at = m.EffectiveAt,
            }),
        });
    }
    catch (KeyNotFoundException)
    {
        return Results.NotFound(new { error = $"чат-сессия {sessionId} не найдена" });
    }
});

app.MapGet("/widget", () => Results.Text(
    WidgetPage.Html, "text/html; charset=utf-8")).AllowAnonymous();

// internal-поверхность для движка (Gateway → ChatGateway, контракты SDK §8)
app.MapPost("/internal/sessions", async (
    HttpContext http, JsonObject body, FlowForge.Blocks.IChatSessionStore chats) =>
{
    if (InternalGuard(http, internalSecret) is { } denied)   // B8: сервисный токен
        return denied;
    var session = await chats.CreateSessionAsync(
        body["workflowId"]?.ToString() ?? "",
        body["nodeId"]?.ToString() ?? "",
        body["title"]?.ToString(), CancellationToken.None);
    return Results.Ok(session);
});

app.MapGet("/internal/sessions/{sessionId}", async (
    HttpContext http, string sessionId, FlowForge.Blocks.IChatSessionStore chats) =>
{
    if (InternalGuard(http, internalSecret) is { } denied)   // B8: сервисный токен
        return denied;
    var session = await chats.GetAsync(sessionId);
    return session is null
        ? Results.NotFound(new { error = $"чат-сессия {sessionId} не найдена" })
        : Results.Ok(session);
});

app.MapGet("/internal/sessions/{sessionId}/history", async (
    HttpContext http, string sessionId, FlowForge.Blocks.IChatSessionStore chats) =>
{
    if (InternalGuard(http, internalSecret) is { } denied)   // B8: сервисный токен
        return denied;
    try
    {
        return Results.Ok(new
        {
            sessionId,
            messages = await chats.GetHistoryAsync(sessionId),
        });
    }
    catch (KeyNotFoundException)
    {
        return Results.NotFound(new { error = $"чат-сессия {sessionId} не найдена" });
    }
});

app.MapPost("/internal/sessions/{sessionId}/messages", async (
    HttpContext http, string sessionId, JsonObject body, FlowForge.Blocks.IChatSessionStore chats) =>
{
    if (InternalGuard(http, internalSecret) is { } denied)   // B8: сервисный токен
        return denied;
    if (await chats.GetAsync(sessionId) is null)
        return Results.NotFound(new { error = $"чат-сессия {sessionId} не найдена" });
    await chats.AppendAsync(sessionId, new FlowForge.Blocks.ChatMessage(
        sessionId,
        body["role"]?.ToString() ?? "assistant",
        body["text"]?.ToString() ?? "",
        body["fileRef"]?.ToString()), CancellationToken.None);
    return Results.Ok(new { delivered = true });
});

app.MapPost("/internal/sessions/{sessionId}/notify", async (
    HttpContext http, string sessionId, JsonObject body,
    FlowForge.Blocks.IChatSessionStore chats, FlowForge.Blocks.IChatNotifier notifier) =>
{
    if (InternalGuard(http, internalSecret) is { } denied)   // B8: сервисный токен
        return denied;
    if (await chats.GetAsync(sessionId) is null)
        return Results.NotFound(new { error = $"чат-сессия {sessionId} не найдена" });
    await notifier.PublishAsync(sessionId, new FlowForge.Blocks.ChatMessage(
        sessionId,
        body["role"]?.ToString() ?? "assistant",
        body["text"]?.ToString() ?? "",
        body["fileRef"]?.ToString()), CancellationToken.None);
    return Results.Ok(new { pushed = true });
});

app.MapGet("/healthz", () => Results.Ok(new
{
    service = "FlowForge.ChatGateway",
    stage = "M3.4",
    chats = "сервис чатов (§8): сессии + REST + widget + SignalR",
}));

await app.RunAsync();

// B8 (аудит 2026-12-29): симметричный гвард сервисного токена (как H2 в Gateway Program.cs)
static IResult? InternalGuard(HttpContext http, string? secret)
{
    if (string.IsNullOrWhiteSpace(secret))
        return null;   // dev-паритет (прод без секрета — fail-fast на старте выше)
    var provided = http.Request.Headers["X-Internal-Token"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(provided) || !FixedTimeEquals(provided, secret))
        return Results.Json(new
        {
            error = "INTERNAL_UNAUTHORIZED",
            message = "требуется верный заголовок X-Internal-Token (Authentication:InternalSharedSecret)",
        }, statusCode: 401);
    return null;
}

static bool FixedTimeEquals(string a, string b)
    => System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(a)),
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(b)));

public partial class Program { }
