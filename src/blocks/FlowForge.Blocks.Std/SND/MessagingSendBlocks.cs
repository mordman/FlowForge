using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>Общее для мессенджер-блоков (§4.11): POST JSON, креды из CredentialHub.</summary>
internal static class SndHttpSupport
{
    public static async Task<Item> PostJsonAsync(
        BlockContext ctx, string blockName, string url, JsonObject payload,
        IReadOnlyDictionary<string, string> headers, CancellationToken ct)
    {
        using var client = ctx.Http.CreateClient("blocks");
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        foreach (var (name, value) in headers)
            request.Headers.TryAddWithoutValidation(name, value);

        using var response = await client.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"{blockName}: HTTP {(int)response.StatusCode}: {Truncate(body)}");

        return new Item(new JsonObject
        {
            ["sent"] = true,
            ["httpStatus"] = (int)response.StatusCode,
        });
    }

    public static async Task<string> RequireFieldAsync(
        BlockContext ctx, string credentialRef, string field, string blockName, CancellationToken ct)
    {
        var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
        return credential[field]
            ?? throw new InvalidOperationException($"{blockName}: в креде нет поля {field}");
    }

    private static string Truncate(string s) => s.Length <= 200 ? s : s[..200] + "…";
}

/// <summary>SND-03 SlackSend: chat.postMessage (Bot token) или Incoming Webhook (§4.11).</summary>
[Block("SND.SlackSend", "1.0.0", Category = "SND", DisplayName = "SlackSend")]
public sealed class SlackSendBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "SND.SlackSend";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "text": { "type": "string", "title": "Текст (выражение)" },
            "channel": { "type": "string", "title": "Для Bot token (выражение)" },
            "credential": { "type": "string", "title": "cred:// (webhookUrl или botToken)" }
          },
          "required": ["text", "credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var text = Engine.Interpolate(ctx.Config.Get<string>("text")
            ?? throw new InvalidOperationException("SND.SlackSend: config.text обязателен"), ectx);
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("SND.SlackSend: config.credential обязателен");
        var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);

        Item receipt;
        if (credential["webhookUrl"] is { Length: > 0 } webhookUrl)
        {
            receipt = await SndHttpSupport.PostJsonAsync(ctx, TypeId, webhookUrl,
                new JsonObject { ["text"] = text }, new Dictionary<string, string>(), ct);
        }
        else
        {
            var token = credential["botToken"]
                ?? throw new InvalidOperationException(
                    "SND.SlackSend: в креде нет webhookUrl или botToken");
            var channel = Engine.Interpolate(ctx.Config.Get<string>("channel")
                ?? throw new InvalidOperationException(
                    "SND.SlackSend: для botToken обязателен config.channel"), ectx);
            receipt = await SndHttpSupport.PostJsonAsync(ctx, TypeId, "https://slack.com/api/chat.postMessage",
                new JsonObject { ["channel"] = channel, ["text"] = text },
                new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }, ct);
        }

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. ctx.Input.Items.Select(i => i.WithJson(j =>
            {
                j["sent"] = true;
                return j;
            }))],
        });
    }
}

/// <summary>SND-04 TeamsSend: Incoming Webhook / Power Automate (§4.11).</summary>
[Block("SND.TeamsSend", "1.0.0", Category = "SND", DisplayName = "TeamsSend")]
public sealed class TeamsSendBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "SND.TeamsSend";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "text": { "type": "string" },
            "title": { "type": "string" },
            "credential": { "type": "string", "title": "cred:// (webhookUrl)" }
          },
          "required": ["text", "credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var text = Engine.Interpolate(ctx.Config.Get<string>("text")
            ?? throw new InvalidOperationException("SND.TeamsSend: config.text обязателен"), ectx);
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("SND.TeamsSend: config.credential обязателен");
        var webhookUrl = await SndHttpSupport.RequireFieldAsync(ctx, credentialRef, "webhookUrl", TypeId, ct);

        var payload = new JsonObject { ["text"] = text };
        if (ctx.Config.Get<string>("title") is { Length: > 0 } titleTemplate)
            payload["title"] = Engine.Interpolate(titleTemplate, ectx);
        await SndHttpSupport.PostJsonAsync(ctx, TypeId, webhookUrl, payload, new Dictionary<string, string>(), ct);

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. ctx.Input.Items.Select(i => i.WithJson(j =>
            {
                j["sent"] = true;
                return j;
            }))],
        });
    }
}

/// <summary>SND-05 WhatsAppSend: WhatsApp Cloud API (§4.11).</summary>
[Block("SND.WhatsAppSend", "1.0.0", Category = "SND", DisplayName = "WhatsAppSend")]
public sealed class WhatsAppSendBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "SND.WhatsAppSend";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "to": { "type": "string", "title": "Номер получателя (выражение)" },
            "text": { "type": "string" },
            "credential": { "type": "string", "title": "cred:// (apiUrl, phoneId, token)" }
          },
          "required": ["to", "text", "credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var to = Engine.Interpolate(ctx.Config.Get<string>("to")
            ?? throw new InvalidOperationException("SND.WhatsAppSend: config.to обязателен"), ectx);
        var text = Engine.Interpolate(ctx.Config.Get<string>("text")
            ?? throw new InvalidOperationException("SND.WhatsAppSend: config.text обязателен"), ectx);
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("SND.WhatsAppSend: config.credential обязателен");
        var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
        var apiUrl = credential["apiUrl"] ?? "https://graph.facebook.com";
        var phoneId = credential["phoneId"]
            ?? throw new InvalidOperationException("SND.WhatsAppSend: в креде нет phoneId");
        var token = credential["token"]
            ?? throw new InvalidOperationException("SND.WhatsAppSend: в креде нет token");

        await SndHttpSupport.PostJsonAsync(ctx, TypeId,
            $"{apiUrl.TrimEnd('/')}/v{phoneId}/messages",
            new JsonObject
            {
                ["messaging_product"] = "whatsapp",
                ["to"] = to,
                ["type"] = "text",
                ["text"] = new JsonObject { ["body"] = text },
            },
            new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }, ct);

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. ctx.Input.Items.Select(i => i.WithJson(j =>
            {
                j["sent"] = true;
                return j;
            }))],
        });
    }
}

/// <summary>SND-06 SmsSend: провайдер-независимый SMS-шлюз HTTP API (§4.11).</summary>
[Block("SND.SmsSend", "1.0.0", Category = "SND", DisplayName = "SmsSend")]
public sealed class SmsSendBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "SND.SmsSend";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "to": { "type": "string" },
            "text": { "type": "string" },
            "from": { "type": "string", "title": "Отправитель (выражение)" },
            "credential": { "type": "string", "title": "cred:// (apiUrl, token)" }
          },
          "required": ["to", "text", "credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var to = Engine.Interpolate(ctx.Config.Get<string>("to")
            ?? throw new InvalidOperationException("SND.SmsSend: config.to обязателен"), ectx);
        var text = Engine.Interpolate(ctx.Config.Get<string>("text")
            ?? throw new InvalidOperationException("SND.SmsSend: config.text обязателен"), ectx);
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("SND.SmsSend: config.credential обязателен");
        var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
        var apiUrl = credential["apiUrl"]
            ?? throw new InvalidOperationException("SND.SmsSend: в креде нет apiUrl");
        var token = credential["token"]
            ?? throw new InvalidOperationException("SND.SmsSend: в креде нет token");

        var payload = new JsonObject { ["to"] = to, ["text"] = text };
        if (ctx.Config.Get<string>("from") is { Length: > 0 } fromTemplate)
            payload["from"] = Engine.Interpolate(fromTemplate, ectx);
        await SndHttpSupport.PostJsonAsync(ctx, TypeId, apiUrl, payload,
            new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }, ct);

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. ctx.Input.Items.Select(i => i.WithJson(j =>
            {
                j["sent"] = true;
                return j;
            }))],
        });
    }
}

/// <summary>SND-07 DiscordSend: вебхук канала (§4.11).</summary>
[Block("SND.DiscordSend", "1.0.0", Category = "SND", DisplayName = "DiscordSend")]
public sealed class DiscordSendBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "SND.DiscordSend";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "text": { "type": "string" },
            "username": { "type": "string", "title": "Имя бота (выражение)" },
            "credential": { "type": "string", "title": "cred:// (webhookUrl)" }
          },
          "required": ["text", "credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var text = Engine.Interpolate(ctx.Config.Get<string>("text")
            ?? throw new InvalidOperationException("SND.DiscordSend: config.text обязателен"), ectx);
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("SND.DiscordSend: config.credential обязателен");
        var webhookUrl = await SndHttpSupport.RequireFieldAsync(ctx, credentialRef, "webhookUrl", TypeId, ct);

        var payload = new JsonObject { ["content"] = text };
        if (ctx.Config.Get<string>("username") is { Length: > 0 } usernameTemplate)
            payload["username"] = Engine.Interpolate(usernameTemplate, ectx);
        await SndHttpSupport.PostJsonAsync(ctx, TypeId, webhookUrl, payload, new Dictionary<string, string>(), ct);

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. ctx.Input.Items.Select(i => i.WithJson(j =>
            {
                j["sent"] = true;
                return j;
            }))],
        });
    }
}

/// <summary>SND-08 WebPushNotify: Web Push-протокол — POST на endpoint подписки (§4.11).</summary>
[Block("SND.WebPushNotify", "1.0.0", Category = "SND", DisplayName = "WebPushNotify")]
public sealed class WebPushNotifyBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "SND.WebPushNotify";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "endpoint": { "type": "string", "title": "URL подписки (выражение)" },
            "payload": { "type": "string", "title": "JSON-тело уведомления (выражение)" },
            "ttl": { "type": "integer", "default": 3600 },
            "urgency": { "type": "string", "enum": ["very-low", "low", "normal", "high"], "default": "normal" }
          },
          "required": ["endpoint", "payload"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var endpoint = Engine.Interpolate(ctx.Config.Get<string>("endpoint")
            ?? throw new InvalidOperationException("SND.WebPushNotify: config.endpoint обязателен"), ectx);
        var payload = Engine.Interpolate(ctx.Config.Get<string>("payload")
            ?? throw new InvalidOperationException("SND.WebPushNotify: config.payload обязателен"), ectx);
        var ttl = ctx.Config.Get<int?>("ttl") ?? 3_600;
        var urgency = ctx.Config.Get<string>("urgency") ?? "normal";

        using var client = ctx.Http.CreateClient("blocks");
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("TTL", ttl.ToString());
        request.Headers.TryAddWithoutValidation("Urgency", urgency);
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"SND.WebPushNotify: HTTP {(int)response.StatusCode}");

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. ctx.Input.Items.Select(i => i.WithJson(j =>
            {
                j["sent"] = true;
                return j;
            }))],
        });
    }
}

/// <summary>SND-09 MobilePushNotify: FCM legacy HTTP API (§4.11).</summary>
[Block("SND.MobilePushNotify", "1.0.0", Category = "SND", DisplayName = "MobilePushNotify (FCM)")]
public sealed class MobilePushNotifyBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "SND.MobilePushNotify";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "to": { "type": "string", "title": "Токен устройства (выражение)" },
            "title": { "type": "string" },
            "text": { "type": "string" },
            "credential": { "type": "string", "title": "cred:// (serverKey)" }
          },
          "required": ["to", "text", "credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var to = Engine.Interpolate(ctx.Config.Get<string>("to")
            ?? throw new InvalidOperationException("SND.MobilePushNotify: config.to обязателен"), ectx);
        var text = Engine.Interpolate(ctx.Config.Get<string>("text")
            ?? throw new InvalidOperationException("SND.MobilePushNotify: config.text обязателен"), ectx);
        var title = Engine.Interpolate(ctx.Config.Get<string>("title") ?? "FlowForge", ectx);
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("SND.MobilePushNotify: config.credential обязателен");
        var serverKey = await SndHttpSupport.RequireFieldAsync(ctx, credentialRef, "serverKey", TypeId, ct);

        await SndHttpSupport.PostJsonAsync(ctx, TypeId, "https://fcm.googleapis.com/fcm/send",
            new JsonObject
            {
                ["to"] = to,
                ["notification"] = new JsonObject { ["title"] = title, ["body"] = text },
            },
            new Dictionary<string, string> { ["Authorization"] = "key=" + serverKey }, ct);

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. ctx.Input.Items.Select(i => i.WithJson(j =>
            {
                j["sent"] = true;
                return j;
            }))],
        });
    }
}
