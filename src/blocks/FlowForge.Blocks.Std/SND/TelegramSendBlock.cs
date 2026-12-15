using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>SND-02 TelegramSend: сообщение или файл в чат через Bot API; токен — из CredentialHub (§4.11).</summary>
[Block("SND.TelegramSend", "1.0.0", Category = "SND", DisplayName = "TelegramSend (Bot API)")]
public sealed class TelegramSendBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "SND.TelegramSend";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "chatId": { "type": "string" },
            "text": { "type": "string", "title": "Текст (sendMessage)" },
            "binaryRef": { "type": "string", "title": "Или файл: ссылка BinaryStore (sendDocument)" },
            "fileName": { "type": "string", "default": "file" },
            "credential": { "type": "string", "title": "cred:// ссылка (botToken)" }
          },
          "required": ["chatId", "credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var chatId = Engine.Interpolate(
            ctx.Config.Get<string>("chatId") ?? throw new InvalidOperationException("SND.TelegramSend: config.chatId обязателен"),
            ectx);

        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("SND.TelegramSend: config.credential обязателен");
        var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
        var token = credential["botToken"]
            ?? throw new InvalidOperationException("SND.TelegramSend: в креде нет поля botToken");

        string api;
        HttpContent? payload = null;
        Stream? binaryStream = null;
        try
        {
            if (ctx.Config.Get<string>("binaryRef") is { } referenceTemplate)
            {
                var reference = Engine.Interpolate(referenceTemplate, ectx);
                var fileName = Engine.Interpolate(ctx.Config.Get<string>("fileName") ?? "file", ectx);
                api = "https://api.telegram.org/bot" + token + "/sendDocument";
                binaryStream = await ctx.Binary.GetAsync(reference, ct);
                var form = new MultipartFormDataContent
                {
                    { new StringContent(chatId), "chat_id" },
                };
                var fileContent = new StreamContent(binaryStream);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                form.Add(fileContent, "document", fileName);
                payload = form;
            }
            else
            {
                var text = Engine.Interpolate(
                    ctx.Config.Get<string>("text") ?? throw new InvalidOperationException("SND.TelegramSend: нужен text или binaryRef"),
                    ectx);
                api = "https://api.telegram.org/bot" + token + "/sendMessage";
                payload = new StringContent(
                    new JsonObject { ["chat_id"] = chatId, ["text"] = text }.ToJsonString(),
                    Encoding.UTF8, "application/json");
            }

            using var client = ctx.Http.CreateClient("blocks");
            using var response = await client.PostAsync(api, payload, ct);
            var responseBody = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"SND.TelegramSend: Telegram API HTTP {(int)response.StatusCode}");

            var result = JsonNode.Parse(responseBody)?.AsObject();
            var ok = result is not null && result["ok"]?.GetValue<bool>() is true;

            return new BlockResult(new Dictionary<string, List<Item>>
            {
                ["main"] = [new Item(new JsonObject
                {
                    ["chatId"] = chatId,
                    ["sent"] = ok,
                    ["messageId"] = result?["result"]?.AsObject()?["message_id"]?.GetValue<long>(),
                })],
            });
        }
        finally
        {
            binaryStream?.Dispose();
            payload?.Dispose();
        }
    }
}
