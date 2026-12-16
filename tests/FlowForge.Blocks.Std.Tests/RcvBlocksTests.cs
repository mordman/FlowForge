using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Credentials;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M2.2e — RCV-остатки (§4.11): fake-HTTP для polling-API + fake IMailInbox.</summary>
public sealed class RcvBlocksTests
{
    private sealed class FakeHttp : IHttpClientFactory
    {
        private readonly Func<string, string> _respond;

        public FakeHttp(Func<string, string> respond) => _respond = respond;

        public readonly List<string> Requests = [];

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(FakeHttp owner) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
            {
                var url = request.RequestUri?.ToString() ?? "";
                owner.Requests.Add(url);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(owner._respond(url), Encoding.UTF8, "application/json"),
                });
            }
        }
    }

    private sealed class FakeInbox : IMailInbox
    {
        public MailInboxQuery? LastQuery;

        public Task<IReadOnlyList<ReceivedMail>> FetchAsync(
            MailInboxQuery query, CancellationToken ct)
        {
            LastQuery = query;
            return Task.FromResult<IReadOnlyList<ReceivedMail>>(
                new[]
                {
                    new ReceivedMail("ops@corp.test", new[] { "box@corp.test" }, "Отчёт готов",
                        DateTimeOffset.Parse("2026-12-16T10:00:00Z"), "тело письма"),
                });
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

    [Fact]
    public async Task EmailReceive_maps_messages_to_items()
    {
        var inbox = new FakeInbox();
        var hub = await HubAsync("mail", new Dictionary<string, string>
        {
            ["host"] = "imap.test", ["port"] = "993", ["username"] = "box", ["password"] = "pw",
        });
        var result = await new EmailReceiveBlock(inbox).ExecuteAsync(TestBlocks.Ctx(Config("""
            { "credential": "cred://mail", "maxMessages": 5 }
            """), credentials: hub), CancellationToken.None);

        var item = Assert.Single(Run(result));
        Assert.Equal("ops@corp.test", (string)item.Json["from"]!);
        Assert.Equal("Отчёт готов", (string)item.Json["subject"]!);
        Assert.Equal(993, inbox.LastQuery!.Port);
        Assert.Equal("INBOX", inbox.LastQuery.Folder);
        Assert.Equal(5, inbox.LastQuery.MaxMessages);
    }

    [Fact]
    public async Task EmailGraph_reads_me_messages()
    {
        var http = new FakeHttp(_ => """
            { "value": [ { "subject": "Счёт", "from": { "emailAddress": { "address": "b@corp.test" } },
                "bodyPreview": "preview" } ] }
            """);
        var hub = await HubAsync("graph", new Dictionary<string, string> { ["accessToken"] = "EY" });
        var result = await new EmailGraphBlock().ExecuteAsync(TestBlocks.Ctx(Config(
            """{ "credential": "cred://graph", "top": 5 }"""),
            credentials: hub, http: http), CancellationToken.None);

        var item = Assert.Single(Run(result));
        Assert.Equal("Счёт", (string)item.Json["subject"]!);
        Assert.Equal("b@corp.test", (string)item.Json["from"]!);
        Assert.Contains("$top=5", http.Requests[0]);
    }

    [Fact]
    public async Task TelegramReceive_passes_offset_cursor_and_reports_next()
    {
        var http = new FakeHttp(_ => """
            { "result": [
              { "update_id": 101, "message": { "chat": { "id": 55 }, "text": "hi", "from": { "username": "ada" } } },
              { "update_id": 102, "message": { "chat": { "id": 55 }, "text": "go" } } ] }
            """);
        var hub = await HubAsync("tg", new Dictionary<string, string> { ["botToken"] = "T" });
        var result = await new TelegramReceiveBlock().ExecuteAsync(TestBlocks.Ctx(Config("""
            { "credential": "cred://tg", "offset": "={{ 100 }}" }
            """), [ItemOf("{}")], credentials: hub, http: http), CancellationToken.None);

        var items = Run(result);
        Assert.Equal(3, items.Count);   // 2 апдейта + курсор
        Assert.Equal("hi", (string)items[0].Json["text"]!);
        Assert.Equal(102L, (long)items[1].Json["updateId"]!);
        Assert.Equal(103L, (long)items[^1].Json["nextOffset"]!);   // следующий offset
        Assert.Contains("offset=100", http.Requests[0]);           // курсор в запросе
    }

    [Fact]
    public async Task SlackEvents_reads_channel_history()
    {
        var http = new FakeHttp(_ => """
            { "messages": [ { "user": "U1", "text": "инцидент закрыт", "ts": "1702000000.001" } ] }
            """);
        var hub = await HubAsync("slack", new Dictionary<string, string> { ["botToken"] = "xoxb" });
        var result = await new SlackEventsBlock().ExecuteAsync(TestBlocks.Ctx(Config("""
            { "channel": "={{ 'C123' }}", "credential": "cred://slack", "limit": 3 }
            """), [ItemOf("{}")], credentials: hub, http: http), CancellationToken.None);

        var item = Assert.Single(Run(result));
        Assert.Equal("инцидент закрыт", (string)item.Json["text"]!);
        Assert.Contains("channel=C123", http.Requests[0]);
        Assert.Contains("limit=3", http.Requests[0]);
    }

    [Fact]
    public async Task WhatsAppReceive_reads_inbox()
    {
        var http = new FakeHttp(_ => """
            { "data": [ { "id": "wamid.1", "from": "7900", "text": { "body": "привет" } } ] }
            """);
        var hub = await HubAsync("wa", new Dictionary<string, string>
        {
            ["apiUrl"] = "https://graph.facebook.test", ["phoneId"] = "777", ["token"] = "EAAG",
        });
        var result = await new WhatsAppReceiveBlock().ExecuteAsync(TestBlocks.Ctx(Config(
            """{ "credential": "cred://wa" }"""), credentials: hub, http: http), CancellationToken.None);

        var item = Assert.Single(Run(result));
        Assert.Equal("привет", (string)item.Json["text"]!);
        Assert.Equal("https://graph.facebook.test/v777/messages?limit=10", http.Requests[0]);
    }

    [Fact]
    public async Task SmsReceive_reads_inbox()
    {
        var http = new FakeHttp(_ => """
            { "messages": [ { "from": "+7900", "text": "код 4321", "receivedAt": "2026-12-16T09:00:00Z" } ] }
            """);
        var hub = await HubAsync("sms", new Dictionary<string, string>
        {
            ["apiUrl"] = "https://sms.test", ["token"] = "t",
        });
        var result = await new SmsReceiveBlock().ExecuteAsync(TestBlocks.Ctx(Config(
            """{ "credential": "cred://sms" }"""), credentials: hub, http: http), CancellationToken.None);

        var item = Assert.Single(Run(result));
        Assert.Equal("код 4321", (string)item.Json["text"]!);
        Assert.Equal("https://sms.test/inbox?limit=10", http.Requests[0]);
    }

    [Fact]
    public async Task TeamsReceive_reads_channel_messages()
    {
        var http = new FakeHttp(_ => """
            { "value": [ { "id": "m1", "body": { "content": "канал активен" },
                "from": { "user": { "displayName": "Ада" } } } ] }
            """);
        var hub = await HubAsync("teams", new Dictionary<string, string> { ["accessToken"] = "EY" });
        var result = await new TeamsReceiveBlock().ExecuteAsync(TestBlocks.Ctx(Config("""
            { "teamId": "T1", "channelId": "C1", "credential": "cred://teams", "top": 2 }
            """), [ItemOf("{}")], credentials: hub, http: http), CancellationToken.None);

        var item = Assert.Single(Run(result));
        Assert.Equal("канал активен", (string)item.Json["body"]!);
        Assert.Equal("Ада", (string)item.Json["from"]!);
        Assert.Contains("/teams/T1/channels/C1/messages", http.Requests[0]);
    }

    [Fact]
    public async Task Rcv_missing_credential_field_is_a_clear_error()
    {
        var hub = await HubAsync("x", new Dictionary<string, string> { ["accessToken"] = "nope" });
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new TelegramReceiveBlock().ExecuteAsync(TestBlocks.Ctx(Config(
                """{ "credential": "cred://x" }"""), credentials: hub, http: new FakeHttp(_ => "{}")),
                CancellationToken.None));
    }
}
