// Тесты REST-клиента через fake HttpMessageHandler (контракты M6.0+).
using System.Net;
using FlowForge.ClientCore;
using Xunit;

namespace FlowForge.ClientCore.Tests;

public sealed class FlowForgeClientTests
{
    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public readonly List<HttpRequestMessage> Requests = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Json(int status, string body)
        => new((HttpStatusCode)status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    [Fact]
    public async Task ListRuns_builds_filter_and_paging_query()
    {
        var handler = new FakeHandler(_ => Json(200, """{"total":0,"page":2,"pageSize":25,"items":[]}"""));
        var client = new FlowForgeClient(new HttpClient(handler) { BaseAddress = new Uri("http://x") });
        await client.ListRunsAsync("wf-a", "Failed", page: 2, pageSize: 25);
        Assert.Equal("/api/v1/runs?page=2&pageSize=25&workflowId=wf-a&status=Failed",
            handler.Requests[0].RequestUri!.PathAndQuery);
    }

    [Fact]
    public async Task StartRun_posts_workflowId()
    {
        var handler = new FakeHandler(_ => Json(202, """{"runId":"run-x"}"""));
        var client = new FlowForgeClient(new HttpClient(handler) { BaseAddress = new Uri("http://x") });
        var result = await client.StartRunAsync("wf-a", "test");
        Assert.Equal("run-x", result.GetProperty("runId").GetString());
        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal("/api/v1/runs", handler.Requests[0].RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task Http_error_maps_to_ApiError()
    {
        var handler = new FakeHandler(_ => Json(404, "{\"error\":\"run не найден\"}"));
        var client = new FlowForgeClient(new HttpClient(handler) { BaseAddress = new Uri("http://x") });
        var error = await Assert.ThrowsAsync<ApiError>(() => client.GetRunAsync("nope"));
        Assert.Equal(404, error.Status);
        Assert.Contains("run не найден", error.Message);
    }

    [Fact]
    public async Task Bearer_token_header_applied()
    {
        var handler = new FakeHandler(_ => Json(200, "[]"));
        var client = new FlowForgeClient(new HttpClient(handler) { BaseAddress = new Uri("http://x") }, "jwt-1");
        await client.ListWorkflowsAsync();
        Assert.Equal("Bearer jwt-1", handler.Requests[0].Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task GetWorkflow_parses_dsl()
    {
        var handler = new FakeHandler(_ => Json(200, """
            {"schemaVersion":"1.0","metadata":{"id":"wf-a","name":"Сценарий","version":"1.1.0"},
             "graph":{"nodes":[{"id":"start","type":"FLW.Start","x":10,"y":20}],
                      "edges":[{"from":"start","to":"start"}]}}
            """));
        var client = new FlowForgeClient(new HttpClient(handler) { BaseAddress = new Uri("http://x") });
        var dsl = await client.GetWorkflowAsync("wf-a");
        Assert.Equal("wf-a", dsl.Metadata.Id);
        Assert.Single(dsl.Graph.Nodes);
    }

    [Fact]
    public async Task EvaluateExpression_posts_expression_and_json()
    {
        var handler = new FakeHandler(req =>
        {
            var body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            Assert.Contains("={{ $json.a }}", body);
            return Json(200, """{"result":42}""");
        });
        var client = new FlowForgeClient(new HttpClient(handler) { BaseAddress = new Uri("http://x") });
        var result = await client.EvaluateExpressionAsync("={{ $json.a }}", new { a = 21 });
        Assert.Equal(42, result.Result!.Value.GetInt32());
    }
}
