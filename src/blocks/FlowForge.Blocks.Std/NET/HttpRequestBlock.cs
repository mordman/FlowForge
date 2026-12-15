using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>NET-01 HttpRequest: REST — метод, заголовки, тело, auth из CredentialHub (§4.13, §13).</summary>
[Block("NET.HttpRequest", "1.0.0", Category = "NET", DisplayName = "HttpRequest (REST)")]
public sealed class HttpRequestBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "NET.HttpRequest";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "method": { "type": "string", "enum": ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD"], "default": "GET" },
            "url": { "type": "string", "title": "URL (выражение)" },
            "headers": { "type": "object", "additionalProperties": { "type": "string" } },
            "body": { "type": "string", "title": "Тело: ={{ json }} или текст-шаблон" },
            "contentType": { "type": "string", "default": "application/json" },
            "auth": {
              "type": "object",
              "properties": {
                "kind": { "type": "string", "enum": ["basic", "bearer", "apiKey"], "title": "Тип (§7)" },
                "credential": { "type": "string", "title": "cred:// ссылка" },
                "headerName": { "type": "string", "default": "X-API-Key" }
              }
            },
            "responseType": { "type": "string", "enum": ["json", "text"], "default": "json" },
            "timeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["url"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var url = Engine.Interpolate(
            ctx.Config.Get<string>("url") ?? throw new InvalidOperationException("NET.HttpRequest: config.url обязателен"),
            ectx);
        var method = ctx.Config.Get<string>("method") ?? "GET";
        var contentType = ctx.Config.Get<string>("contentType") ?? "application/json";
        var responseType = ctx.Config.Get<string>("responseType") ?? "json";
        var timeoutMs = ctx.Config.Get<int?>("timeoutMs") ?? 30_000;

        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (ctx.Config["headers"] is JsonObject headers)
            foreach (var (name, valueNode) in headers)
                if (!request.Headers.TryAddWithoutValidation(name, Engine.Interpolate(valueNode?.ToString() ?? "", ectx)))
                    throw new InvalidOperationException($"NET.HttpRequest: некорректный заголовок: {name}");

        if (ctx.Config["auth"] is JsonObject auth
            && auth.Get<string>("kind") is { } kind
            && auth.Get<string>("credential") is { } credentialRef)
        {
            var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
            switch (kind)
            {
                case "basic":
                    request.Headers.TryAddWithoutValidation("Authorization",
                        "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(
                            (credential["userName"] ?? "") + ":" + (credential["password"] ?? ""))));
                    break;
                case "bearer":
                    request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + (credential["token"] ?? credential["accessToken"]));
                    break;
                case "apiKey":
                    request.Headers.TryAddWithoutValidation(auth.Get<string>("headerName") ?? "X-API-Key",
                        credential["token"] ?? credential["apiKey"] ?? credential["value"]);
                    break;
                default:
                    throw new InvalidOperationException($"NET.HttpRequest: неизвестный auth.kind: {kind}");
            }
        }

        if (ctx.Config.Get<string>("body") is { } bodyTemplate)
        {
            var body = Engine.EvaluateToNode(bodyTemplate, ectx);
            request.Content = new StringContent(body?.ToJsonString() ?? "null", Encoding.UTF8, contentType);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeoutMs);
        using var client = ctx.Http.CreateClient("blocks");
        using var response = await client.SendAsync(request, timeout.Token);
        var responseText = await response.Content.ReadAsStringAsync(timeout.Token);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"NET.HttpRequest: HTTP {(int)response.StatusCode} от {url}");

        var responseContentType = response.Content.Headers.ContentType?.ToString() ?? "";
        Item item;
        if (responseType == "text")
        {
            item = new Item(new JsonObject
            {
                ["statusCode"] = (int)response.StatusCode,
                ["contentType"] = responseContentType,
                ["body"] = responseText,
            });
        }
        else
        {
            item = new Item(new JsonObject
            {
                ["statusCode"] = (int)response.StatusCode,
                ["contentType"] = responseContentType,
                ["body"] = JsonNode.Parse(responseText),
            });
        }

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = [item] });
    }
}
