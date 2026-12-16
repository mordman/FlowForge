using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>Общее для polling-RCV-блоков (§4.11): GET + Bearer, JSON → items.</summary>
internal static class RcvHttpSupport
{
    public static async Task<JsonNode?> GetJsonAsync(
        BlockContext ctx, string blockName, string url, string token, CancellationToken ct)
    {
        using var client = ctx.Http.CreateClient("blocks");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        using var response = await client.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"{blockName}: HTTP {(int)response.StatusCode}");
        return JsonNode.Parse(body);
    }

    public static async Task<string> TokenAsync(
        BlockContext ctx, string credentialRef, string field, string blockName, CancellationToken ct)
    {
        var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
        return credential[field]
            ?? throw new InvalidOperationException($"{blockName}: в креде нет поля {field}");
    }
}

/// <summary>RCV-01 EmailReceive: IMAP через IMailInbox, креды из CredentialHub (§4.11).</summary>
[Block("RCV.EmailReceive", "1.0.0", Category = "RCV", DisplayName = "EmailReceive (IMAP)")]
public sealed class EmailReceiveBlock(IMailInbox inbox) : IBlock
{
    public string TypeId => "RCV.EmailReceive";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "credential": { "type": "string", "title": "cred:// (host, port, username, password)" },
            "folder": { "type": "string", "default": "INBOX" },
            "maxMessages": { "type": "integer", "default": 10 }
          },
          "required": ["credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("RCV.EmailReceive: config.credential обязателен");
        var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
        var host = credential["host"]
            ?? throw new InvalidOperationException("RCV.EmailReceive: в креде нет host");

        var messages = await inbox.FetchAsync(new MailInboxQuery(
            host,
            int.TryParse(credential["port"], out var port) ? port : 993,
            credential["useSsl"] != "false",
            credential["username"], credential["password"],
            ctx.Config.Get<string>("folder") ?? "INBOX",
            Math.Max(1, ctx.Config.Get<int?>("maxMessages") ?? 10)), ct);

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. messages.Select(m => new Item(new JsonObject
            {
                ["from"] = m.From,
                ["to"] = new JsonArray([.. m.To.Select(t => JsonValue.Create(t))]),
                ["subject"] = m.Subject,
                ["receivedAt"] = m.ReceivedAt.ToString("O"),
                ["body"] = m.BodyText,
            }))],
        });
    }
}

/// <summary>RCV-02 EmailGraph: Microsoft Graph /me/messages (§4.11).</summary>
[Block("RCV.EmailGraph", "1.0.0", Category = "RCV", DisplayName = "EmailGraph (MS Graph)")]
public sealed class EmailGraphBlock : IBlock
{
    public string TypeId => "RCV.EmailGraph";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "credential": { "type": "string", "title": "cred:// (accessToken)" },
            "top": { "type": "integer", "default": 10 },
            "baseUrl": { "type": "string", "default": "https://graph.microsoft.com/v1.0" }
          },
          "required": ["credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("RCV.EmailGraph: config.credential обязателен");
        var token = await RcvHttpSupport.TokenAsync(ctx, credentialRef, "accessToken", TypeId, ct);
        var top = Math.Max(1, ctx.Config.Get<int?>("top") ?? 10);
        var baseUrl = ctx.Config.Get<string>("baseUrl") ?? "https://graph.microsoft.com/v1.0";

        var json = await RcvHttpSupport.GetJsonAsync(
            ctx, TypeId, $"{baseUrl}/me/messages?$top={top}&$select=subject,from,bodyPreview", token, ct);
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. (json?["value"]?.AsArray() ?? []).Select(m => new Item(new JsonObject
            {
                ["subject"] = m?["subject"]?.ToString(),
                ["from"] = m?["from"]?["emailAddress"]?["address"]?.ToString(),
                ["bodyPreview"] = m?["bodyPreview"]?.ToString(),
            }))],
        });
    }
}

/// <summary>RCV-03 TelegramReceive: getUpdates с offset-курсором (§4.11).</summary>
[Block("RCV.TelegramReceive", "1.0.0", Category = "RCV", DisplayName = "TelegramReceive (Bot API)")]
public sealed class TelegramReceiveBlock : IBlock
{
    public string TypeId => "RCV.TelegramReceive";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "credential": { "type": "string", "title": "cred:// (botToken)" },
            "offset": { "type": "string", "title": "Курсор update_id (выражение)" },
            "timeoutSec": { "type": "integer", "default": 0 }
          },
          "required": ["credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("RCV.TelegramReceive: config.credential обязателен");
        var token = await RcvHttpSupport.TokenAsync(ctx, credentialRef, "botToken", TypeId, ct);
        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var offset = ctx.Config.Get<string>("offset") is { Length: > 0 } offsetTemplate
            ? engine.Interpolate(offsetTemplate, ectx) : null;
        var timeoutSec = Math.Max(0, ctx.Config.Get<int?>("timeoutSec") ?? 0);

        var url = $"https://api.telegram.org/bot{token}/getUpdates?timeout={timeoutSec}";
        if (offset is { Length: > 0 })
            url += "&offset=" + Uri.EscapeDataString(offset);

        var json = await RcvHttpSupport.GetJsonAsync(ctx, TypeId, url, "", ct);
        var updates = json?["result"]?.AsArray() ?? [];
        var items = new List<Item>();
        long? nextOffset = null;
        foreach (var update in updates)
        {
            var updateId = Convert.ToInt64(update?["update_id"]?.ToString() ?? "0");
            nextOffset = updateId + 1;   // курсор: следующий getUpdates с этого update_id
            items.Add(new Item(new JsonObject
            {
                ["updateId"] = updateId,
                ["chatId"] = update?["message"]?["chat"]?["id"]?.DeepClone(),
                ["text"] = update?["message"]?["text"]?.ToString(),
                ["from"] = update?["message"]?["from"]?["username"]?.ToString(),
            }));
        }

        if (nextOffset is { } value)
            items.Add(new Item(new JsonObject
            {
                ["nextOffset"] = value,   // передать в следующий вызов (§4.11)
            }));
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}

/// <summary>RCV-04 SlackEvents: conversations.history канала (§4.11).</summary>
[Block("RCV.SlackEvents", "1.0.0", Category = "RCV", DisplayName = "SlackEvents (history)")]
public sealed class SlackEventsBlock : IBlock
{
    public string TypeId => "RCV.SlackEvents";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "channel": { "type": "string", "title": "ID канала (выражение)" },
            "limit": { "type": "integer", "default": 10 },
            "credential": { "type": "string", "title": "cred:// (botToken)" }
          },
          "required": ["channel", "credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var channel = engine.Interpolate(ctx.Config.Get<string>("channel")
            ?? throw new InvalidOperationException("RCV.SlackEvents: config.channel обязателен"), ectx);
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("RCV.SlackEvents: config.credential обязателен");
        var token = await RcvHttpSupport.TokenAsync(ctx, credentialRef, "botToken", TypeId, ct);
        var limit = Math.Max(1, ctx.Config.Get<int?>("limit") ?? 10);

        var json = await RcvHttpSupport.GetJsonAsync(
            ctx, TypeId,
            $"https://slack.com/api/conversations.history?channel={Uri.EscapeDataString(channel)}&limit={limit}",
            token, ct);
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. (json?["messages"]?.AsArray() ?? []).Select(m => new Item(new JsonObject
            {
                ["user"] = m?["user"]?.ToString(),
                ["text"] = m?["text"]?.ToString(),
                ["ts"] = m?["ts"]?.ToString(),
            }))],
        });
    }
}

/// <summary>RCV-05 WhatsAppReceive: входящие Cloud API (polling-совместимый шлюз) (§4.11).</summary>
[Block("RCV.WhatsAppReceive", "1.0.0", Category = "RCV", DisplayName = "WhatsAppReceive")]
public sealed class WhatsAppReceiveBlock : IBlock
{
    public string TypeId => "RCV.WhatsAppReceive";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "credential": { "type": "string", "title": "cred:// (apiUrl, phoneId, token)" },
            "maxMessages": { "type": "integer", "default": 10 }
          },
          "required": ["credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("RCV.WhatsAppReceive: config.credential обязателен");
        var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
        var apiUrl = credential["apiUrl"] ?? "https://graph.facebook.com";
        var phoneId = credential["phoneId"]
            ?? throw new InvalidOperationException("RCV.WhatsAppReceive: в креде нет phoneId");
        var token = credential["token"]
            ?? throw new InvalidOperationException("RCV.WhatsAppReceive: в креде нет token");
        var maxMessages = Math.Max(1, ctx.Config.Get<int?>("maxMessages") ?? 10);

        var json = await RcvHttpSupport.GetJsonAsync(
            ctx, TypeId, $"{apiUrl.TrimEnd('/')}/v{phoneId}/messages?limit={maxMessages}", token, ct);
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. (json?["data"]?.AsArray() ?? []).Select(m => new Item(new JsonObject
            {
                ["id"] = m?["id"]?.ToString(),
                ["from"] = m?["from"]?.ToString(),
                ["text"] = m?["text"]?["body"]?.ToString(),
            }))],
        });
    }
}

/// <summary>RCV-06 SmsReceive: входящие SMS провайдер-независимого шлюза (§4.11).</summary>
[Block("RCV.SmsReceive", "1.0.0", Category = "RCV", DisplayName = "SmsReceive")]
public sealed class SmsReceiveBlock : IBlock
{
    public string TypeId => "RCV.SmsReceive";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "credential": { "type": "string", "title": "cred:// (apiUrl, token)" },
            "maxMessages": { "type": "integer", "default": 10 }
          },
          "required": ["credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("RCV.SmsReceive: config.credential обязателен");
        var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
        var apiUrl = credential["apiUrl"]
            ?? throw new InvalidOperationException("RCV.SmsReceive: в креде нет apiUrl");
        var token = credential["token"]
            ?? throw new InvalidOperationException("RCV.SmsReceive: в креде нет token");
        var maxMessages = Math.Max(1, ctx.Config.Get<int?>("maxMessages") ?? 10);

        var json = await RcvHttpSupport.GetJsonAsync(
            ctx, TypeId, $"{apiUrl.TrimEnd('/')}/inbox?limit={maxMessages}", token, ct);
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. (json?["messages"]?.AsArray() ?? []).Select(m => new Item(new JsonObject
            {
                ["from"] = m?["from"]?.ToString(),
                ["text"] = m?["text"]?.ToString(),
                ["receivedAt"] = m?["receivedAt"]?.ToString(),
            }))],
        });
    }
}

/// <summary>RCV-07 TeamsReceive: сообщения канала через Graph API (§4.11).</summary>
[Block("RCV.TeamsReceive", "1.0.0", Category = "RCV", DisplayName = "TeamsReceive (Graph)")]
public sealed class TeamsReceiveBlock : IBlock
{
    public string TypeId => "RCV.TeamsReceive";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "teamId": { "type": "string", "title": "ID команды (выражение)" },
            "channelId": { "type": "string", "title": "ID канала (выражение)" },
            "top": { "type": "integer", "default": 10 },
            "credential": { "type": "string", "title": "cred:// (accessToken)" },
            "baseUrl": { "type": "string", "default": "https://graph.microsoft.com/v1.0" }
          },
          "required": ["teamId", "channelId", "credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var teamId = engine.Interpolate(ctx.Config.Get<string>("teamId")
            ?? throw new InvalidOperationException("RCV.TeamsReceive: config.teamId обязателен"), ectx);
        var channelId = engine.Interpolate(ctx.Config.Get<string>("channelId")
            ?? throw new InvalidOperationException("RCV.TeamsReceive: config.channelId обязателен"), ectx);
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("RCV.TeamsReceive: config.credential обязателен");
        var token = await RcvHttpSupport.TokenAsync(ctx, credentialRef, "accessToken", TypeId, ct);
        var top = Math.Max(1, ctx.Config.Get<int?>("top") ?? 10);
        var baseUrl = ctx.Config.Get<string>("baseUrl") ?? "https://graph.microsoft.com/v1.0";

        var json = await RcvHttpSupport.GetJsonAsync(
            ctx, TypeId,
            $"{baseUrl}/teams/{teamId}/channels/{channelId}/messages?$top={top}", token, ct);
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. (json?["value"]?.AsArray() ?? []).Select(m => new Item(new JsonObject
            {
                ["id"] = m?["id"]?.ToString(),
                ["body"] = m?["body"]?["content"]?.ToString(),
                ["from"] = m?["from"]?["user"]?["displayName"]?.ToString(),
            }))],
        });
    }
}
