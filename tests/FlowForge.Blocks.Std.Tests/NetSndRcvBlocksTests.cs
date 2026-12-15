using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Credentials;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>NET-01, SND-01/02, RCV-08 (§4.13/4.11/3.2) — фейковые HTTP/SMTP + креды из хаба, секрет-канарейка.</summary>
public sealed class NetSndRcvBlocksTests
{
    private const string CanaryToken = "CANARY-TOKEN-42";

    private sealed record CapturedRequest(
        string Method,
        string Url,
        string? ContentType,
        IReadOnlyDictionary<string, string> Headers,
        string? Body);

    private sealed class RecordingHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Requests.Add(new CapturedRequest(
                request.Method.Method,
                request.RequestUri?.ToString() ?? "",
                request.Content?.Headers.ContentType?.ToString(),
                request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value)),
                body));
            return await respond(request);
        }
    }

    private sealed class FakeHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class FakeSmtpClient : ISmtpClient
    {
        public SmtpDelivery? LastDelivery { get; private set; }

        public Task SendAsync(SmtpDelivery delivery, CancellationToken ct)
        {
            LastDelivery = delivery;
            return Task.CompletedTask;
        }
    }

    private static async Task<InMemoryCredentialHub> HubWith(string id, string kind, Dictionary<string, string> fields)
    {
        var hub = new InMemoryCredentialHub("t-test");
        await hub.UpsertAsync(id, kind, fields);
        return hub;
    }

    [Fact]
    public async Task Http_request_get_json_response()
    {
        var handler = new RecordingHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{ "ok": true, "count": 3 }""", Encoding.UTF8, "application/json"),
        }));
        var block = new HttpRequestBlock();

        var result = await block.ExecuteAsync(TestBlocks.Ctx(
            TestBlocks.Json("""{ "method": "GET", "url": "https://api.example.test/users" }"""),
            http: new FakeHttpClientFactory(new HttpClient(handler))), CancellationToken.None);

        var item = TestBlocks.Output(result)[0];
        Assert.Equal(200, (int)item.Json["statusCode"]!);
        Assert.True((bool)item.Json["body"]!.AsObject()["ok"]!);
        Assert.Equal(3L, (long)item.Json["body"]!.AsObject()["count"]!);
        Assert.Equal("GET", Assert.Single(handler.Requests).Method);
    }

    [Fact]
    public async Task Http_request_post_body_and_custom_header()
    {
        var handler = new RecordingHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        }));
        var block = new HttpRequestBlock();

        await block.ExecuteAsync(TestBlocks.Ctx(TestBlocks.Json("""
            {
              "method": "POST",
              "url": "https://api.example.test/users",
              "headers": { "X-Custom": "yes-{{ $json.tag }}" },
              "body": "={{ { name: $json.name, age: 36 } }}"
            }
            """), TestBlocks.Items("""{ "name": "Ada", "tag": "t1" }"""),
            http: new FakeHttpClientFactory(new HttpClient(handler))), CancellationToken.None);

        var captured = Assert.Single(handler.Requests);
        Assert.Equal("POST", captured.Method);
        Assert.Equal("yes-t1", captured.Headers["X-Custom"]);
        Assert.Contains("\"name\":\"Ada\"", captured.Body);
        Assert.Contains("\"age\":36", captured.Body);
    }

    [Fact]
    public async Task Http_request_bearer_auth_canary_does_not_leak_into_items()
    {
        var handler = new RecordingHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{ "ok": true }""", Encoding.UTF8, "application/json"),
        }));
        var hub = await HubWith("api", "oauth2", new Dictionary<string, string> { ["token"] = CanaryToken });
        var block = new HttpRequestBlock();

        var result = await block.ExecuteAsync(TestBlocks.Ctx(TestBlocks.Json("""
            { "url": "https://api.example.test/me", "auth": { "kind": "bearer", "credential": "cred://api" } }
            """), credentials: hub, http: new FakeHttpClientFactory(new HttpClient(handler))), CancellationToken.None);

        Assert.Equal("Bearer " + CanaryToken, Assert.Single(handler.Requests).Headers["Authorization"]);
        Assert.DoesNotContain(CanaryToken, TestBlocks.Output(result)[0].Json.ToJsonString());   // секрет-канарейка §16
    }

    [Fact]
    public async Task Http_request_non_2xx_throws()
    {
        var handler = new RecordingHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        var block = new HttpRequestBlock();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => block.ExecuteAsync(TestBlocks.Ctx(
                TestBlocks.Json("""{ "url": "https://api.example.test/fail" }"""),
                http: new FakeHttpClientFactory(new HttpClient(handler))), CancellationToken.None));
    }

    [Fact]
    public async Task Email_send_assembles_delivery_with_attachments_and_keeps_secret_out_of_items()
    {
        var smtp = new FakeSmtpClient();
        var hub = await HubWith("smtp", "httpBasic", new Dictionary<string, string>
        {
            ["host"] = "smtp.example.test",
            ["port"] = "587",
            ["userName"] = "user",
            ["password"] = "CANARY-PASSWORD",
            ["from"] = "bot@example.test",
        });
        var binaries = new FlowForge.Storage.FsBinaryStore(new FlowForge.Storage.StorageOptions
        {
            BinaryRoot = Path.Combine(Path.GetTempPath(), "ff-mail-" + Guid.NewGuid().ToString("N")),
        });
        var reference = await binaries.PutAsync(
            new MemoryStream(Encoding.UTF8.GetBytes("отчёт")), "text/plain", CancellationToken.None);

        var block = new EmailSendBlock(smtp);
        var result = await block.ExecuteAsync(TestBlocks.Ctx(TestBlocks.Json("""
            {
              "to": "a@example.test, b@example.test",
              "subject": "Счёт {{ $json.no }}",
              "text": "во вложении",
              "credential": "cred://smtp",
              "attachments": [ { "fileName": "report.txt", "binaryRef": "{{ $json.attachment }}" } ]
            }
            """), TestBlocks.Items($$"""{ "no": 7, "attachment": "{{ reference }}" }"""),
            credentials: hub, binary: binaries.AsPort()), CancellationToken.None);

        Assert.NotNull(smtp.LastDelivery);
        var delivery = smtp.LastDelivery!;
        Assert.Equal("smtp.example.test", delivery.Host);
        Assert.Equal(587, delivery.Port);
        Assert.Equal("bot@example.test", delivery.From);
        Assert.Equal(new[] { "a@example.test", "b@example.test" }, delivery.To.ToArray());
        Assert.Equal("Счёт 7", delivery.Subject);
        var attachment = Assert.Single(delivery.Attachments);
        using var reader = new StreamReader(attachment.Content);
        Assert.Equal("отчёт", await reader.ReadToEndAsync());
        Assert.DoesNotContain("CANARY", TestBlocks.Output(result)[0].Json.ToJsonString());   // канарейка §16
    }

    [Fact]
    public async Task Email_send_without_recipients_throws()
    {
        var hub = await HubWith("smtp", "httpBasic", new Dictionary<string, string> { ["host"] = "smtp.example.test" });
        var block = new EmailSendBlock(new FakeSmtpClient());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => block.ExecuteAsync(TestBlocks.Ctx(
                TestBlocks.Json("""{ "to": " , ", "subject": "s", "credential": "cred://smtp" }"""),
                credentials: hub), CancellationToken.None));
    }

    [Fact]
    public async Task Telegram_send_text_uses_token_from_credential_only()
    {
        var handler = new RecordingHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{ "ok": true, "result": { "message_id": 42 } }""", Encoding.UTF8, "application/json"),
        }));
        var hub = await HubWith("tg", "apiKey", new Dictionary<string, string> { ["botToken"] = CanaryToken });
        var block = new TelegramSendBlock();

        var result = await block.ExecuteAsync(TestBlocks.Ctx(TestBlocks.Json("""
            { "chatId": "-100123", "text": "Привет из {{ $json.src }}", "credential": "cred://tg" }
            """), TestBlocks.Items("""{ "src": "FlowForge" }"""),
            credentials: hub, http: new FakeHttpClientFactory(new HttpClient(handler))), CancellationToken.None);

        var captured = Assert.Single(handler.Requests);
        Assert.Equal("https://api.telegram.org/bot" + CanaryToken + "/sendMessage", captured.Url);
        Assert.Contains("\"chat_id\":\"-100123\"", captured.Body);
        var item = TestBlocks.Output(result)[0];
        Assert.True((bool)item.Json["sent"]!);
        Assert.Equal(42L, (long)item.Json["messageId"]!);
        Assert.DoesNotContain(CanaryToken, item.Json.ToJsonString());                        // канарейка §16
    }

    [Fact]
    public async Task Telegram_send_document_via_multipart()
    {
        var handler = new RecordingHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{ "ok": true, "result": { "message_id": 43 } }""", Encoding.UTF8, "application/json"),
        }));
        var hub = await HubWith("tg", "apiKey", new Dictionary<string, string> { ["botToken"] = "111:AAA" });
        var binaries = new FlowForge.Storage.FsBinaryStore(new FlowForge.Storage.StorageOptions
        {
            BinaryRoot = Path.Combine(Path.GetTempPath(), "ff-tg-" + Guid.NewGuid().ToString("N")),
        });
        var reference = await binaries.PutAsync(new MemoryStream(Encoding.UTF8.GetBytes("file-body")), null, CancellationToken.None);

        var block = new TelegramSendBlock();
        await block.ExecuteAsync(TestBlocks.Ctx(TestBlocks.Json("""
            { "chatId": "42", "binaryRef": "{{ $json.ref }}", "fileName": "doc.txt", "credential": "cred://tg" }
            """), TestBlocks.Items($$"""{ "ref": "{{ reference }}" }"""),
            credentials: hub, binary: binaries.AsPort(), http: new FakeHttpClientFactory(new HttpClient(handler))), CancellationToken.None);

        var captured = Assert.Single(handler.Requests);
        Assert.EndsWith("/sendDocument", captured.Url);
        Assert.NotNull(captured.ContentType);
        Assert.StartsWith("multipart/form-data", captured.ContentType);
        Assert.Contains("file-body", captured.Body);
    }

    [Fact]
    public async Task HttpWebhook_payload_when_empty_and_passthrough_when_items()
    {
        var block = new HttpWebhookBlock();

        var payload = await block.ExecuteAsync(
            TestBlocks.Ctx(TestBlocks.Json("""{ "payload": { "body": { "x": 1 } } }""")), CancellationToken.None);
        Assert.Single(TestBlocks.Output(payload));
        Assert.Equal(1, (int)TestBlocks.Output(payload)[0].Json["body"]!.AsObject()["x"]!);

        var passthrough = await block.ExecuteAsync(
            TestBlocks.Ctx(TestBlocks.Json("{}"), TestBlocks.Items("""{ "y": 2 }""")), CancellationToken.None);
        Assert.Single(TestBlocks.Output(passthrough));
        Assert.Equal(2, (int)TestBlocks.Output(passthrough)[0].Json["y"]!);
    }
}
