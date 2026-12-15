using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>SND-01 EmailSend: SMTP, HTML/текст, вложения из BinaryStore; креды — из CredentialHub (§4.11).</summary>
[Block("SND.EmailSend", "1.0.0", Category = "SND", DisplayName = "EmailSend (SMTP)")]
public sealed class EmailSendBlock(ISmtpClient smtp) : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "SND.EmailSend";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "to": { "type": "string", "title": "Получатели через запятую/точку с запятой (выражение)" },
            "subject": { "type": "string" },
            "html": { "type": "string", "title": "HTML-тело" },
            "text": { "type": "string", "title": "Текст-тело" },
            "credential": { "type": "string", "title": "cred:// ссылка (host/port/userName/password/from)" },
            "attachments": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "fileName": { "type": "string" },
                  "binaryRef": { "type": "string", "title": "Ссылка BinaryStore" }
                }
              }
            }
          },
          "required": ["to", "subject", "credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var to = SplitRecipients(Engine.Interpolate(
            ctx.Config.Get<string>("to") ?? throw new InvalidOperationException("SND.EmailSend: config.to обязателен"),
            ectx));
        if (to.Count == 0)
            throw new InvalidOperationException("SND.EmailSend: список получателей пуст");
        var subject = Engine.Interpolate(ctx.Config.Get<string>("subject") ?? "", ectx);
        var html = ctx.Config.Get<string>("html") is { } htmlTemplate
            ? Engine.Interpolate(htmlTemplate, ectx)
            : null;
        var text = ctx.Config.Get<string>("text") is { } textTemplate
            ? Engine.Interpolate(textTemplate, ectx)
            : null;

        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("SND.EmailSend: config.credential обязателен (§4.11: креды не в DSL)");
        var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
        var host = credential["host"] ?? throw new InvalidOperationException("SND.EmailSend: в креде нет поля host");
        var port = int.TryParse(credential["port"], out var parsedPort) ? parsedPort : 587;

        var attachments = new List<EmailAttachment>();
        if (ctx.Config["attachments"] is JsonArray attachmentList)
        {
            foreach (var node in attachmentList)
            {
                if (node is not JsonObject attachment) continue;
                var fileName = Engine.Interpolate(attachment.Get<string>("fileName") ?? "attachment", ectx);
                var reference = Engine.Interpolate(
                    attachment.Get<string>("binaryRef") ?? throw new InvalidOperationException("SND.EmailSend: attachment.binaryRef обязателен"),
                    ectx);
                var stream = await ctx.Binary.GetAsync(reference, ct);
                attachments.Add(new EmailAttachment(fileName, stream));
            }
        }

        var delivery = new SmtpDelivery(
            host,
            port,
            UseSsl: credential["useSsl"] == "true",
            UserName: credential["userName"],
            Password: credential["password"],
            From: credential["from"] ?? "flowforge@localhost",
            To: to,
            Subject: subject,
            HtmlBody: html,
            TextBody: text,
            Attachments: attachments);
        await smtp.SendAsync(delivery, ct);

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["to"] = new JsonArray([.. to]),
                ["subject"] = subject,
                ["sent"] = true,
            })],
        });
    }

    internal static List<string> SplitRecipients(string raw)
        => [.. raw.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(r => r.Length > 0)];
}
