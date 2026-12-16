using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Credentials;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M2.2d — SND-остатки (§4.11): fake-HTTP проверяет URL/заголовки/тела.</summary>
public sealed class SndBlocksTests
{
    private sealed record CapturedRequest(
        string Url, string Body, IReadOnlyDictionary<string, string> Headers);

    private sealed class FakeHttp : IHttpClientFactory
    {
        public readonly List<CapturedRequest> Requests = [];

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(FakeHttp owner) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
            {
                owner.Requests.Add(new CapturedRequest(
                    request.RequestUri?.ToString() ?? "",
                    request.Content is null ? "" : request.Content.ReadAsStringAsync(ct).Result,
                    request.Headers.ToDictionary(
                        h => h.Key, h => string.Join(",", h.Value))));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json"),
                });
            }
        }
    }

    private static async Task<ICredentialResolver> HubAsync(
        string id, IReadOnlyDictionary<string, string> fields)
    {
        var hub = new InMemoryCredentialHub("t-test");
        await hub.UpsertAsync(id, "httpBasic", fields);
        return hub;
    }

    private static JsonObject Config(string json) => (JsonNode.Parse(json) as JsonObject)!;
    private static List<Item> Run(BlockResult result) => [.. result.EffectivePorts["main"]];
    private static Item ItemOf(string json) => new((JsonNode.Parse(json) as JsonObject)!);

    private static JsonObject Body(CapturedRequest request)
        => (JsonNode.Parse(request.Body) as JsonObject)!;

    [Fact]
    public async Task Slack_bot_token_posts_to_chat_postMessage()
    {
        var http = new FakeHttp();
        var hub = await HubAsync("slack", new Dictionary<string, string> { ["botToken"] = "xoxb-1" });
        var block = new SlackSendBlock();
        var result = await block.ExecuteAsync(TestBlocks.Ctx(Config("""
            { "text": "Алерт: {{ 'диск 90%' }}", "channel": "ops", "credential": "cred://slack" }
            """), [ItemOf("{}")], credentials: hub, http: http), CancellationToken.None);

        Assert.True((bool)Run(result)[0].Json["sent"]!);
        var request = Assert.Single(http.Requests);
        Assert.Equal("https://slack.com/api/chat.postMessage", request.Url);
        Assert.Equal("Bearer xoxb-1", request.Headers["Authorization"]);
        Assert.Equal("ops", (string)Body(request)["channel"]!);
        Assert.Equal("Алерт: диск 90%", (string)Body(request)["text"]!);
    }

    [Fact]
    public async Task Slack_webhook_path_posts_text_only()
    {
        var http = new FakeHttp();
        var hub = await HubAsync("slack", new Dictionary<string, string> { ["webhookUrl"] = "https://hooks.slack.test/T1" });
        await new SlackSendBlock().ExecuteAsync(TestBlocks.Ctx(Config(
            """{ "text": "hi", "credential": "cred://slack" }"""),
            [ItemOf("{}")], credentials: hub, http: http), CancellationToken.None);

        var request = Assert.Single(http.Requests);
        Assert.Equal("https://hooks.slack.test/T1", request.Url);
        Assert.Equal("hi", (string)Body(request)["text"]!);
    }

    [Fact]
    public async Task Teams_webhook_post_message_with_title()
    {
        var http = new FakeHttp();
        var hub = await HubAsync("teams", new Dictionary<string, string> { ["webhookUrl"] = "https://outlook.office.test/hook" });
        await new TeamsSendBlock().ExecuteAsync(TestBlocks.Ctx(Config("""
            { "text": "инцидент закрыт", "title": "Мониторинг", "credential": "cred://teams" }
            """), [ItemOf("{}")], credentials: hub, http: http), CancellationToken.None);

        var request = Assert.Single(http.Requests);
        Assert.Equal("https://outlook.office.test/hook", request.Url);
        Assert.Equal("Мониторинг", (string)Body(request)["title"]!);
        Assert.Equal("инцидент закрыт", (string)Body(request)["text"]!);
    }

    [Fact]
    public async Task WhatsApp_cloud_api_path_and_bearer()
    {
        var http = new FakeHttp();
        var hub = await HubAsync("wa", new Dictionary<string, string>
        {
            ["apiUrl"] = "https://graph.facebook.test",
            ["phoneId"] = "777",
            ["token"] = "EAAG",
        });
        await new WhatsAppSendBlock().ExecuteAsync(TestBlocks.Ctx(Config("""
            { "to": "+79001234567", "text": "Заказ {{ '42' }} готов", "credential": "cred://wa" }
            """), [ItemOf("{}")], credentials: hub, http: http), CancellationToken.None);

        var request = Assert.Single(http.Requests);
        Assert.Equal("https://graph.facebook.test/v777/messages", request.Url);
        Assert.Equal("Bearer EAAG", request.Headers["Authorization"]);
        var body = Body(request);
        Assert.Equal("whatsapp", (string)body["messaging_product"]!);
        Assert.Equal("+79001234567", (string)body["to"]!);
        Assert.Equal("Заказ 42 готов", (string)body["text"]!["body"]!);
    }

    [Fact]
    public async Task Sms_gateway_post_with_from()
    {
        var http = new FakeHttp();
        var hub = await HubAsync("sms", new Dictionary<string, string>
        {
            ["apiUrl"] = "https://sms.test/send",
            ["token"] = "sms-token",
        });
        await new SmsSendBlock().ExecuteAsync(TestBlocks.Ctx(Config("""
            { "to": "+7900", "text": "код 1234", "from": "FlowForge", "credential": "cred://sms" }
            """), [ItemOf("{}")], credentials: hub, http: http), CancellationToken.None);

        var request = Assert.Single(http.Requests);
        Assert.Equal("https://sms.test/send", request.Url);
        Assert.Equal("Bearer sms-token", request.Headers["Authorization"]);
        var body = Body(request);
        Assert.Equal("+7900", (string)body["to"]!);
        Assert.Equal("FlowForge", (string)body["from"]!);
    }

    [Fact]
    public async Task Discord_webhook_content_and_username()
    {
        var http = new FakeHttp();
        var hub = await HubAsync("dc", new Dictionary<string, string> { ["webhookUrl"] = "https://discord.test/hook" });
        await new DiscordSendBlock().ExecuteAsync(TestBlocks.Ctx(Config("""
            { "text": "деплой готов", "username": "FlowForge Bot", "credential": "cred://dc" }
            """), [ItemOf("{}")], credentials: hub, http: http), CancellationToken.None);

        var request = Assert.Single(http.Requests);
        var body = Body(request);
        Assert.Equal("деплой готов", (string)body["content"]!);
        Assert.Equal("FlowForge Bot", (string)body["username"]!);
    }

    [Fact]
    public async Task WebPush_post_to_endpoint_with_ttl_and_urgency()
    {
        var http = new FakeHttp();
        await new WebPushNotifyBlock().ExecuteAsync(TestBlocks.Ctx(Config("""
            { "endpoint": "https://push.test/sub/abc", "payload": "{\"title\": \"готово\"}", "ttl": 600, "urgency": "high" }
            """), [ItemOf("{}")], http: http), CancellationToken.None);

        var request = Assert.Single(http.Requests);
        Assert.Equal("https://push.test/sub/abc", request.Url);
        Assert.Equal("600", request.Headers["TTL"]);
        Assert.Equal("high", request.Headers["Urgency"]);
        Assert.Contains("готово", request.Body);
    }

    [Fact]
    public async Task MobilePush_fcm_legacy_with_server_key()
    {
        var http = new FakeHttp();
        var hub = await HubAsync("fcm", new Dictionary<string, string> { ["serverKey"] = "AAAA-key" });
        await new MobilePushNotifyBlock().ExecuteAsync(TestBlocks.Ctx(Config("""
            { "to": "device-token-1", "title": "Отчёт", "text": "готов", "credential": "cred://fcm" }
            """), [ItemOf("{}")], credentials: hub, http: http), CancellationToken.None);

        var request = Assert.Single(http.Requests);
        Assert.Equal("https://fcm.googleapis.com/fcm/send", request.Url);
        Assert.Equal("key=AAAA-key", request.Headers["Authorization"]);
        var body = Body(request);
        Assert.Equal("device-token-1", (string)body["to"]!);
        Assert.Equal("готов", (string)body["notification"]!["body"]!);
    }

    [Fact]
    public async Task Sms_missing_credential_field_is_a_clear_error()
    {
        var http = new FakeHttp();
        var hub = await HubAsync("sms", new Dictionary<string, string> { ["apiUrl"] = "https://sms.test" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SmsSendBlock().ExecuteAsync(
            TestBlocks.Ctx(Config("""{ "to": "1", "text": "t", "credential": "cred://sms" }"""),
                [ItemOf("{}")], credentials: hub, http: http), CancellationToken.None));
    }
}
