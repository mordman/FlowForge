using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>NET-02 SoapCall: SOAP 1.1/1.2 конверт, параметры через интерполяцию тела (§4.7).</summary>
[Block("NET.SoapCall", "1.0.0", Category = "NET", DisplayName = "SoapCall (SOAP-запрос)")]
public sealed class SoapCallBlock : IBlock
{
    public string TypeId => "NET.SoapCall";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "url": { "type": "string", "title": "Endpoint WSDL-сервиса (выражение)" },
            "soapAction": { "type": "string" },
            "bodyTemplate": { "type": "string", "title": "XML-тело конверта с {{ }}" },
            "soapVersion": { "type": "string", "enum": ["1.1", "1.2"], "default": "1.1" },
            "timeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["url", "bodyTemplate"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var url = engine.Interpolate(ctx.Config.Get<string>("url")
            ?? throw new InvalidOperationException("NET.SoapCall: config.url обязателен"), ectx);
        var body = engine.Interpolate(ctx.Config.Get<string>("bodyTemplate")
            ?? throw new InvalidOperationException("NET.SoapCall: config.bodyTemplate обязателен"), ectx);
        var action = engine.Interpolate(ctx.Config.Get<string>("soapAction") ?? "", ectx);
        var version = ctx.Config.Get<string>("soapVersion") ?? "1.1";

        using var client = ctx.Http.CreateClient("blocks");
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body, Encoding.UTF8,
                version == "1.2" ? "application/soap+xml" : "text/xml"),
        };
        if (version == "1.1" && action.Length > 0)
            request.Headers.TryAddWithoutValidation("SOAPAction", $"\"{action}\"");

        using var response = await client.SendAsync(request, ct);
        var responseXml = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"NET.SoapCall: HTTP {(int)response.StatusCode}: {Truncate(responseXml)}");

        var outputs = new List<Item>();
        var doc = XDocument.Parse(responseXml);
        foreach (var item in ctx.Input.Items)
        {
            outputs.Add(item.WithJson(j =>
            {
                j["soapBody"] = doc.Root?.ToString(SaveOptions.None);
                j["httpStatus"] = (int)response.StatusCode;
                return j;
            }));
        }

        if (outputs.Count == 0)
            outputs.Add(new Item(new JsonObject
            {
                ["soapBody"] = doc.Root?.ToString(SaveOptions.None),
                ["httpStatus"] = (int)response.StatusCode,
            }));
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = outputs });

        static string Truncate(string s) => s.Length <= 200 ? s : s[..200] + "…";
    }
}

/// <summary>NET-03 GraphQL: POST {query, variables}; ответ data/errors (§4.7).</summary>
[Block("NET.GraphQL", "1.0.0", Category = "NET", DisplayName = "GraphQL (запрос)")]
public sealed class GraphQlBlock : IBlock
{
    public string TypeId => "NET.GraphQL";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "url": { "type": "string", "title": "GraphQL endpoint (выражение)" },
            "query": { "type": "string" },
            "variables": { "type": "object", "additionalProperties": { "type": "string" } },
            "timeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["url", "query"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var url = engine.Interpolate(ctx.Config.Get<string>("url")
            ?? throw new InvalidOperationException("NET.GraphQL: config.url обязателен"), ectx);
        var query = ctx.Config.Get<string>("query")
            ?? throw new InvalidOperationException("NET.GraphQL: config.query обязателен");

        var variables = new JsonObject();
        if (ctx.Config["variables"] is JsonObject configured)
            foreach (var kv in configured)
                variables[kv.Key] = JsonValue.Create(
                    engine.Interpolate(kv.Value?.ToString() ?? "", ectx));

        using var client = ctx.Http.CreateClient("blocks");
        using var response = await client.PostAsync(url, new StringContent(
            new JsonObject { ["query"] = query, ["variables"] = variables }.ToJsonString(),
            Encoding.UTF8, "application/json"), ct);
        var payload = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"NET.GraphQL: HTTP {(int)response.StatusCode}");

        var parsed = JsonNode.Parse(payload)?.AsObject()
            ?? throw new InvalidOperationException("NET.GraphQL: некорректный ответ");
        if (parsed["errors"] is JsonArray errors && errors.Count > 0)
            throw new InvalidOperationException(
                $"NET.GraphQL: errors в ответе: {errors.ToJsonString()}");

        var data = parsed["data"]?.AsObject() ?? [];
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. ctx.Input.Items.Select(i => i.WithJson(j =>
            {
                foreach (var kv in data)
                    j[kv.Key] = kv.Value?.DeepClone();
                return j;
            }))],
        });
    }
}

/// <summary>NET-04 HttpDownload: GET → IBinaryStore (ref в item) (§4.7).</summary>
[Block("NET.HttpDownload", "1.0.0", Category = "NET", DisplayName = "HttpDownload (скачивание)")]
public sealed class HttpDownloadBlock : IBlock
{
    public string TypeId => "NET.HttpDownload";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "url": { "type": "string", "title": "URL (выражение)" },
            "refField": { "type": "string", "default": "binaryRef" },
            "contentType": { "type": "string", "title": "Переопределение content-type" },
            "timeoutMs": { "type": "integer", "default": 60000 }
          },
          "required": ["url"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var url = engine.Interpolate(ctx.Config.Get<string>("url")
            ?? throw new InvalidOperationException("NET.HttpDownload: config.url обязателен"), ectx);
        var refField = ctx.Config.Get<string>("refField") ?? "binaryRef";

        using var client = ctx.Http.CreateClient("blocks");
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var contentType = ctx.Config.Get<string>("contentType")
            ?? response.Content.Headers.ContentType?.MediaType;

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var reference = await ctx.Binary.PutAsync(stream, contentType, ct);

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. ctx.Input.Items.Select(i => i.WithJson(j =>
            {
                j[refField] = reference;
                j["contentType"] = contentType;
                return j;
            }))],
        });
    }
}
