using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace FlowForge.Gateway.Tests;

/// <summary>M5.3a — §17 M5 нагрузка: smoke-профиль параллельных запусков через
/// полный REST-стек (маршруты + SQLite + движок). Полный k6-профиль — load/k6.</summary>
public sealed class LoadSmokeTests
{
    private static WebApplicationFactory<Program> CreateFactory()
        => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.UseSetting("FlowForge:ConnectionString",
                $"Data Source={Path.Combine(Path.GetTempPath(), $"ff-load-{Guid.NewGuid():N}.db")}"));

    private static async Task<JsonObject> PostAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.IsSuccessStatusCode,
            $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
    }

    private static JsonObject WorkflowDsl(string id, string nodesExtra, string edgesExtra) =>
        JsonNode.Parse($$"""
            { "schemaVersion": "1.0",
              "metadata": { "id": "{{id}}", "name": "Нагрузка", "version": "1.0.0" },
              "graph": {
                "nodes": [
                  { "id": "start", "type": "FLW.Start", "version": "1.0.0" }{{nodesExtra}}
                ],
                "edges": [ {{edgesExtra}} ] } }
            """)!.AsObject();

    private async Task<string> RunToSucceededAsync(HttpClient client, string workflowId)
        => await RunToTerminalAsync(client, workflowId, "Succeeded");

    private async Task<string> RunToFailedAsync(HttpClient client, string workflowId)
        => await RunToTerminalAsync(client, workflowId, "Failed");

    // порядок исходов параллельных ранов (instance: xUnit — новый объект на тест)
    private readonly List<string> _runResults = [];

    private async Task<string> RunToTerminalAsync(HttpClient client, string workflowId, string terminal)
    {
        var started = await PostAsync(client, "/api/v1/runs", new { workflowId });
        var runId = (string)started["runId"]!;
        for (var i = 0; i < 300; i++)
        {
            var response = await client.GetAsync($"/api/v1/runs/{runId}");
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                await Task.Delay(50);
                continue;
            }
            var state = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            if ((string?)state["status"] == terminal)
            {
                _runResults.Add(terminal);
                return runId;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException($"run {runId} не завершился");
    }

    [Fact]
    public async Task Sixtyfour_parallel_runs_all_succeed_and_isolated()
    {
        const int workers = 8, perWorker = 8;
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-load",
            """, { "id": "noop", "type": "FLW.NoOp", "version": "1.0.0" }""",
            """{ "from": "start", "to": "noop" }"""));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var runIds = new List<string>();
        var results = await Task.WhenAll(Enumerable.Range(0, workers).Select(async w =>
        {
            var ids = new List<string>(perWorker);
            for (var i = 0; i < perWorker; i++)
                ids.Add(await RunToSucceededAsync(client, "wf-load"));
            return ids;
        }));
        foreach (var ids in results)
            runIds.AddRange(ids);

        Assert.Equal(workers * perWorker, runIds.Count);
        Assert.Equal(runIds.Count, runIds.Distinct().Count());   // изоляция ранов
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(120),
            $"нагрузочный smoke: {runIds.Count} ранов за {sw.Elapsed.TotalSeconds:F1}s — выше CI-потолка");
    }

    [Fact]
    public async Task Concurrent_different_workflows_do_not_mix_results()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        // два сценария с разными исходами: успех и плановый отказ (сага не участвует)
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-ok",
            """, { "id": "ok", "type": "FLW.NoOp", "version": "1.0.0" }""",
            """{ "from": "start", "to": "ok" }"""));
        // плановый отказ — ETL.FilterRows с битым выражением (как в ApiTests)
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-bad",
            """, { "id": "bad", "type": "ETL.FilterRows", "version": "1.0.0", "config": { "condition": "={{ не-выражение }}" } }""",
            """{ "from": "start", "to": "bad" }"""));

        var tasks = Enumerable.Range(0, 6).Select(i =>
            i % 2 == 0 ? RunToSucceededAsync(client, "wf-ok") : RunToFailedAsync(client, "wf-bad"));
        await Task.WhenAll(tasks);                                     // каждый ран — свой сценарий
        Assert.Equal(6, _runResults.Count);
        Assert.Equal(3, _runResults.Count(o => o == "Succeeded"));
        Assert.Equal(3, _runResults.Count(o => o == "Failed"));
    }
}
