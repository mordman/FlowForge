using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Blocks.Std.Tests;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M3.3 — LLM-обёртки на fake-HTTP.</summary>
public sealed class LlmWrapperBlocksTests
{
    private sealed record CapturedRequest(string Url, string Body, string? ContentType);

    private sealed class FakeHttp : IHttpClientFactory
    {
        private readonly Func<CapturedRequest, (string Body, string ContentType)> _respond;
        public readonly List<CapturedRequest> Requests = [];

        public FakeHttp(Func<CapturedRequest, (string, string)> respond) => _respond = respond;

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(FakeHttp owner) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
            {
                var body = request.Content is null ? ""
                    : await request.Content.ReadAsStringAsync(ct);
                var captured = new CapturedRequest(
                    request.RequestUri?.ToString() ?? "",
                    body,
                    request.Content?.Headers.ContentType?.MediaType);
                owner.Requests.Add(captured);
                var (responseBody, contentType) = owner._respond(captured);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(responseBody, Encoding.UTF8, contentType),
                };
            }
        }
    }

    private sealed class MemoryCredentials : ICredentialResolver
    {
        public Task<ResolvedCredential> ResolveAsync(string reference, CancellationToken ct)
            => Task.FromResult(new ResolvedCredential(
                reference, "httpBearer", new Dictionary<string, string> { ["apiKey"] = "k" }));
    }

    private sealed class MemoryBinary : IBinaryStore
    {
        public readonly Dictionary<string, byte[]> Files = new(StringComparer.Ordinal);

        public Task<string> PutAsync(Stream content, string? name, CancellationToken ct)
        {
            using var buffer = new MemoryStream();
            content.CopyTo(buffer);
            var reference = name is { Length: > 0 } ? name : $"bin-{Files.Count}";
            Files[reference] = buffer.ToArray();
            return Task.FromResult(reference);
        }

        public Task<Stream> GetAsync(string reference, CancellationToken ct)
            => Files.TryGetValue(reference, out var bytes)
                ? Task.FromResult<Stream>(new MemoryStream(bytes))
                : throw new FileNotFoundException(reference);

        public Task DeleteAsync(string reference, CancellationToken ct)
        {
            Files.Remove(reference);
            return Task.CompletedTask;
        }
    }

    private static BlockContext Ctx(JsonObject config, IHttpClientFactory http,
        IBinaryStore? binary = null)
        => TestBlocks.Ctx(config, credentials: new MemoryCredentials(), http: http, binary: binary);

    private static string ChatResponse(string content) => JsonNode.Parse($$"""
        { "choices": [ { "message": { "role": "assistant", "content": {{JsonSerializer.Serialize(content)}} } } ],
          "usage": { "prompt_tokens": 3, "completion_tokens": 9 } }
        """)!.AsObject().ToJsonString();

    private static JsonObject SystemOf(CapturedRequest request)
        => JsonNode.Parse(request.Body)!["messages"]!.AsArray()[0]!.AsObject();

    // базовый JSON-конфиг без закрывающей скобки — срезы дописывают свои поля
    private const string Base = """{ "model": "gpt-4o-mini", "credential": "cred://llm", "text": "Текст для обработки" """;

    [Fact]
    public async Task Summarize_puts_style_into_system_prompt()
    {
        CapturedRequest? chatRequest = null;
        var http = new FakeHttp(r =>
        {
            chatRequest = r;
            return (ChatResponse("Краткое резюме."), "application/json");
        });

        var result = await new SummarizeBlock().ExecuteAsync(
            Ctx(TestBlocks.Json(Base + ", \"style\": \"bullets\" }"), http), CancellationToken.None);

        Assert.Equal("Краткое резюме.", (string?)Assert.Single(result.Ports["main"]).Json["summary"]!);
        var system = (string?)SystemOf(chatRequest!)["content"]!;
        Assert.Contains("тезисов", system);                          // стиль bullets в промпте
        Assert.EndsWith("/chat/completions", chatRequest!.Url);
    }

    [Fact]
    public async Task Translate_targets_language()
    {
        CapturedRequest? chatRequest = null;
        var http = new FakeHttp(r =>
        {
            chatRequest = r;
            return (ChatResponse("Text for processing"), "application/json");
        });

        var result = await new TranslateBlock().ExecuteAsync(
            Ctx(TestBlocks.Json(Base + ", \"targetLang\": \"English\" }"), http),
            CancellationToken.None);

        var item = Assert.Single(result.Ports["main"]).Json;
        Assert.Equal("Text for processing", (string?)item["translation"]!);
        Assert.Contains("English", (string?)SystemOf(chatRequest!)["content"]!);
    }

    [Fact]
    public async Task Classify_requires_label_from_the_list()
    {
        var http = new FakeHttp(_ => (ChatResponse("billing"), "application/json"));

        var result = await new ClassifyBlock().ExecuteAsync(
            Ctx(TestBlocks.Json(Base + ", \"labels\": [\"billing\", \"support\", \"sales\"] }"), http),
            CancellationToken.None);
        Assert.Equal("billing", (string?)Assert.Single(result.Ports["main"]).Json["label"]!);

        var offList = new FakeHttp(_ => (ChatResponse("не знаю"), "application/json"));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ClassifyBlock().ExecuteAsync(
                Ctx(TestBlocks.Json(Base + ", \"labels\": [\"billing\"] }"), offList),
                CancellationToken.None));
        Assert.Contains("вне списка", ex.Message);                    // детерминированный guard
    }

    [Fact]
    public async Task ExtractEntities_parses_json_entities()
    {
        var http = new FakeHttp(_ =>
            (ChatResponse("""{ "name": "ООО Ромашка", "inn": "7701234567" }"""), "application/json"));

        var result = await new ExtractEntitiesBlock().ExecuteAsync(
            Ctx(TestBlocks.Json(Base + ", \"fields\": [\"name\", \"inn\"] }"), http),
            CancellationToken.None);

        var item = Assert.Single(result.Ports["main"]).Json;
        Assert.Equal("ООО Ромашка", (string?)item["name"]!);
        Assert.Equal("7701234567", (string?)item["inn"]!);
    }

    [Fact]
    public async Task Moderation_parses_verdict_and_rejects_garbage()
    {
        var http = new FakeHttp(_ => (ChatResponse("""
            { "flagged": true, "categories": { "spam": true, "hate": false } }
            """), "application/json"));

        var result = await new ModerationBlock().ExecuteAsync(
            Ctx(TestBlocks.Json(Base + " }"), http), CancellationToken.None);
        var item = Assert.Single(result.Ports["main"]).Json;
        Assert.True((bool?)item["flagged"]!);
        Assert.True((bool?)item["categories"]!["spam"]!);

        var garbage = new FakeHttp(_ => (ChatResponse("чисто"), "application/json"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ModerationBlock().ExecuteAsync(
                Ctx(TestBlocks.Json(Base + " }"), garbage), CancellationToken.None));
    }

    [Fact]
    public async Task SpeechToText_posts_multipart_from_binary_store()
    {
        var binary = new MemoryBinary();
        await binary.PutAsync(new MemoryStream("fake-audio"u8.ToArray()), "msg.mp3",
            CancellationToken.None);
        CapturedRequest? sttRequest = null;
        var http = new FakeHttp(r =>
        {
            sttRequest = r;
            return ("""{ "text": "расшифрованное сообщение" }""", "application/json");
        });

        var result = await new SpeechToTextBlock().ExecuteAsync(
            Ctx(TestBlocks.Json("""
                { "model": "whisper-1", "credential": "cred://llm", "fileRef": "msg.mp3" }
                """), http, binary),
            CancellationToken.None);

        var item = Assert.Single(result.Ports["main"]).Json;
        Assert.Equal("расшифрованное сообщение", (string?)item["text"]!);
        Assert.EndsWith("/audio/transcriptions", sttRequest!.Url);
        Assert.StartsWith("multipart/form-data", sttRequest.ContentType);
        Assert.Contains("whisper-1", sttRequest.Body);                // model в форме
        Assert.Contains("msg.mp3", sttRequest.Body);                  // файл приложен
    }

    [Fact]
    public async Task TextToSpeech_saves_audio_to_binary_store()
    {
        var binary = new MemoryBinary();
        CapturedRequest? ttsRequest = null;
        var http = new FakeHttp(r =>
        {
            ttsRequest = r;
            return ("binary-audio-bytes", "audio/mpeg");
        });

        var result = await new TextToSpeechBlock().ExecuteAsync(
            Ctx(TestBlocks.Json(Base + ", \"voice\": \"nova\" }"), http, binary),
            CancellationToken.None);

        var item = Assert.Single(result.Ports["main"]).Json;
        var audioRef = (string?)item["audioRef"]!;
        Assert.EndsWith(".mp3", audioRef);
        Assert.Equal("binary-audio-bytes"u8.ToArray(), binary.Files[audioRef]);  // сохранён ответ
        Assert.Equal(18, (int?)item["bytes"]!);
        var payload = JsonNode.Parse(ttsRequest!.Body)!.AsObject();
        Assert.Equal("nova", (string?)payload["voice"]!);            // голос в запросе
        Assert.EndsWith("/audio/speech", ttsRequest.Url);
    }
}
