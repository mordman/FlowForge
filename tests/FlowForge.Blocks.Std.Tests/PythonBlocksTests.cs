using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Blocks.Std.Tests;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M4.3 — SCR.Python / SCR.RunProcess: HTTP-клиенты Sandbox-сервиса.</summary>
public sealed class PythonBlocksTests
{
    private sealed record CapturedRequest(string Url, string Body);

    private sealed class FakeHttp : FlowForge.Blocks.IHttpClientFactory
    {
        private readonly Func<CapturedRequest, (int Status, string Body)> _respond;
        public readonly List<CapturedRequest> Requests = [];

        public FakeHttp(Func<CapturedRequest, (int, string)> respond) => _respond = respond;

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(FakeHttp owner) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
            {
                var body = request.Content is null ? ""
                    : await request.Content.ReadAsStringAsync(ct);
                var captured = new CapturedRequest(request.RequestUri?.ToString() ?? "", body);
                owner.Requests.Add(captured);
                var (status, responseBody) = owner._respond(captured);
                return new HttpResponseMessage((HttpStatusCode)status)
                {
                    Content = new StringContent(responseBody, Encoding.UTF8, "application/json"),
                };
            }
        }
    }

    [Fact]
    public async Task Python_posts_code_and_parses_json_result()
    {
        var http = new FakeHttp(_ => (200, """
            { "exitCode": 0, "stdout": "работаю\n{\"sum\": 42}\n",
              "stderr": "", "timedOut": false, "durationMs": 15 }
            """));
        var block = new PythonBlock();
        var result = await block.ExecuteAsync(TestBlocks.Ctx(new JsonObject
        {
            ["code"] = "print(sum([1, 2, 3]) * 7)",
            ["stdin"] = "входные данные",
            ["timeoutMs"] = 1500,
        }, http: http), CancellationToken.None);

        var request = Assert.Single(http.Requests);
        Assert.EndsWith("/api/v1/python", request.Url);
        var payload = JsonNode.Parse(request.Body)!.AsObject();
        Assert.Equal("print(sum([1, 2, 3]) * 7)", (string?)payload["code"]!);
        Assert.Equal("входные данные", (string?)payload["stdin"]!);
        Assert.Equal(1500, (int)payload["timeoutMs"]!);

        var item = result.Ports["main"].Single().Json;
        Assert.Equal(0, (int)item["exitCode"]!);
        Assert.Equal(42, (int)item["result"]!["sum"]!);   // последний JSON-объект stdout
    }

    [Fact]
    public async Task Python_timeout_fails_and_code_is_required()
    {
        var http = new FakeHttp(_ => (200,
            """{ "exitCode": -9, "stdout": "", "stderr": "", "timedOut": true, "durationMs": 1500 }"""));
        var block = new PythonBlock();
        await Assert.ThrowsAsync<InvalidOperationException>(() => block.ExecuteAsync(
            TestBlocks.Ctx(new JsonObject { ["code"] = "import time; time.sleep(60)" }, http: http),
            CancellationToken.None));

        await Assert.ThrowsAsync<InvalidOperationException>(() => block.ExecuteAsync(
            TestBlocks.Ctx(new JsonObject(), http: http), CancellationToken.None));
    }

    [Fact]
    public async Task RunProcess_posts_command_args_and_maps_exit_code()
    {
        var http = new FakeHttp(_ => (200, """
            { "exitCode": 3, "stdout": "done\n", "stderr": "warn\n",
              "timedOut": false, "durationMs": 40 }
            """));
        var block = new RunProcessBlock();
        var result = await block.ExecuteAsync(TestBlocks.Ctx(new JsonObject
        {
            ["command"] = "python3",
            ["args"] = new JsonArray("script.py", "--mode", "fast"),
        }, http: http), CancellationToken.None);

        var request = Assert.Single(http.Requests);
        Assert.EndsWith("/api/v1/process", request.Url);
        var payload = JsonNode.Parse(request.Body)!.AsObject();
        Assert.Equal("python3", (string?)payload["command"]!);
        Assert.Equal(["script.py", "--mode", "fast"],
            payload["args"]!.AsArray().Select(a => a!.ToString()));

        var item = result.Ports["main"].Single().Json;
        Assert.Equal(3, (int)item["exitCode"]!);   // exit code — данные, не ошибка
        Assert.Equal("done\n", (string?)item["stdout"]!);
        Assert.Equal("warn\n", (string?)item["stderr"]!);
    }

    [Fact]
    public async Task RunProcess_requires_command()
    {
        var block = new RunProcessBlock();
        await Assert.ThrowsAsync<InvalidOperationException>(() => block.ExecuteAsync(
            TestBlocks.Ctx(new JsonObject(), http: new FakeHttp(_ => (200, "{}"))),
            CancellationToken.None));
    }
}
