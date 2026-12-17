using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.GraphEngine;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace FlowForge.Gateway.Tests;

/// <summary>
/// M1.3c: REST /api/v1 (14 эндпоинтов §14) через WebApplicationFactory на SQLite-файле;
/// запуск/статус/cancel/resume через реальный движок; каталог блоков; креды write-only.
/// </summary>
public sealed class ApiTests
{
    private static WebApplicationFactory<Program> CreateFactory()
        => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.UseSetting("FlowForge:ConnectionString",
                $"Data Source={Path.Combine(Path.GetTempPath(), $"ff-gw-{Guid.NewGuid():N}.db")}"));

    private static async Task<JsonObject> PostAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.IsSuccessStatusCode, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
    }

    private static async Task<JsonObject> PutAsync(HttpClient client, string url, object body)
    {
        var response = await client.PutAsJsonAsync(url, body);
        Assert.True(response.IsSuccessStatusCode, $"{url}: {(int)response.StatusCode}");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
    }

    private static async Task<RunState> WaitForTerminalAsync(HttpClient client, string runId, string terminal = "Succeeded")
    {
        for (var i = 0; i < 60; i++)
        {
            var response = await client.GetAsync($"/api/v1/runs/{runId}");
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                await Task.Delay(100);   // run ещё не зафиксирован (202 + фон)
                continue;
            }

            Assert.True(response.IsSuccessStatusCode, $"GET run: {(int)response.StatusCode}");
            var state = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            if ((string?)state["status"] == terminal)
                return DeserializeRun(state);
            await Task.Delay(100);
        }

        var last = await client.GetStringAsync($"/api/v1/runs/{runId}");
        throw new TimeoutException($"run {runId} не достиг статуса {terminal}: {last}");
    }

    private static RunState DeserializeRun(JsonObject json) => new()
    {
        RunId = (string)json["runId"]!,
        WorkflowId = (string)json["workflowId"]!,
        Status = Enum.Parse<RunStatus>((string)json["status"]!),
    };

    [Fact]
    public async Task Health_and_block_catalog_exposed()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
        var blocks = JsonNode.Parse(await client.GetStringAsync("/api/v1/blocks"))!.AsArray();
        Assert.True(blocks.Count >= 45, $"каталог: {blocks.Count} < 45");   // CUSTOM-блок — пример, не сервис
        Assert.Contains(blocks, b => (string?)b!["typeId"] == "FLW.Start");
        Assert.Contains(blocks, b => (string?)b!["typeId"] == "TIM.CronTrigger");
    }

    [Fact]
    public async Task Projects_roundtrip()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var created = await PostAsync(client, "/api/v1/projects", new { name = "Интеграции" });
        Assert.NotNull(created["id"]);

        var list = JsonNode.Parse(await client.GetStringAsync("/api/v1/projects"))!.AsArray();
        Assert.Contains(list, p => (string?)p!["name"] == "Интеграции");
    }

    private static JsonObject WorkflowDsl(string id, string version, string nodesExtra = "", string edgesExtra = "") =>
        JsonNode.Parse($$"""
            { "schemaVersion": "1.0",
              "metadata": { "id": "{{id}}", "name": "Сценарий", "version": "{{version}}" },
              "graph": {
                "nodes": [
                  { "id": "start", "type": "FLW.Start", "version": "1.0.0" }{{nodesExtra}}
                ],
                "edges": [ {{edgesExtra}} ] } }
            """)!.AsObject();

    [Fact]
    public async Task Workflow_crud_versions_and_activation()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var created = await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-api", "1.0.0"));
        Assert.Equal("wf-api", (string)created["id"]!);

        var stored = JsonNode.Parse(await client.GetStringAsync("/api/v1/workflows/wf-api"))!.AsObject();
        Assert.Equal("wf-api", (string)stored["metadata"]!["id"]!);

        await PutAsync(client, "/api/v1/workflows/wf-api", WorkflowDsl("wf-api", "1.1.0"));
        var list = JsonNode.Parse(await client.GetStringAsync("/api/v1/workflows"))!.AsArray();
        var mine = list.Single(w => (string?)w!["id"] == "wf-api");
        Assert.Equal("1.1.0", (string)mine["version"]!);   // latest

        var activated = await PostAsync(client, "/api/v1/workflows/wf-api/activate", new { version = "1.0.0" });
        Assert.Equal("1.0.0", (string)activated["active"]!);

        // неизвестный блок → 400
        var bad = await client.PostAsJsonAsync("/api/v1/workflows", WorkflowDsl("wf-bad", "1.0.0",
            ", { \"id\": \"x\", \"type\": \"NOPE.Missing\", \"version\": \"1.0.0\" }"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        // нет сценария → 404
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/workflows/nope")).StatusCode);
    }

    [Fact]
    public async Task Run_starts_and_reaches_succeeded()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-run", "1.0.0"));

        var started = await PostAsync(client, "/api/v1/runs", new { workflowId = "wf-run" });
        var runId = (string)started["runId"]!;

        var state = await WaitForTerminalAsync(client, runId);
        Assert.Equal(RunStatus.Succeeded, state.Status);

        var full = JsonNode.Parse(await client.GetStringAsync($"/api/v1/runs/{runId}"))!.AsObject();
        var events = full["events"]!.AsArray();
        Assert.Contains(events, e => (string?)e!["type"] == "run.started");
        Assert.Contains(events, e => (string?)e!["type"] == "run.succeeded");
        var nodes = full["nodes"]!.AsArray();
        Assert.Contains(nodes, n => (string?)n!["nodeId"] == "start" && (string?)n!["status"] == "Succeeded");
    }

    [Fact]
    public async Task Run_cancel_mid_flight()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-cancel", "1.0.0",
            """, { "id": "hold", "type": "FLW.Delay", "version": "1.0.0", "config": { "ms": 3000 } }""",
            "{ \"from\": \"start\", \"to\": \"hold\" }"));

        var started = await PostAsync(client, "/api/v1/runs", new { workflowId = "wf-cancel" });
        var runId = (string)started["runId"]!;
        // ждём фактической фиксации run (202 + фон): на нагруженном раннере
        // фиксированная пауза гонится с записью run — cancel мог прийти раньше её
        for (var i = 0; i < 40; i++)
        {
            if ((await client.GetAsync($"/api/v1/runs/{runId}")).StatusCode != HttpStatusCode.NotFound)
                break;
            await Task.Delay(100);
        }

        var cancelled = await client.PostAsync($"/api/v1/runs/{runId}/cancel", null);
        Assert.Equal(HttpStatusCode.Accepted, cancelled.StatusCode);

        var state = await WaitForTerminalAsync(client, runId, "Cancelled");
        Assert.Equal(RunStatus.Cancelled, state.Status);
    }

    [Fact]
    public async Task Run_failed_and_resume_endpoint()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-fail", "1.0.0",
            ", { \"id\": \"boom\", \"type\": \"ETL.FilterRows\", \"version\": \"1.0.0\", \"config\": { \"condition\": \"={{ не-выражение }}\" } }",
            "{ \"from\": \"start\", \"to\": \"boom\" }"));

        var started = await PostAsync(client, "/api/v1/runs", new { workflowId = "wf-fail" });
        var runId = (string)started["runId"]!;
        var state = await WaitForTerminalAsync(client, runId, "Failed");
        Assert.Equal(RunStatus.Failed, state.Status);

        // resume доступен и возвращает состояние (сценарий всё ещё падает — детерминированно)
        var resumed = await client.PostAsync($"/api/v1/runs/{runId}/resume", null);
        Assert.True(resumed.IsSuccessStatusCode, $"resume: {(int)resumed.StatusCode}");
        var body = JsonNode.Parse(await resumed.Content.ReadAsStringAsync())!.AsObject();
        Assert.Equal("Failed", (string?)body["status"]);
    }

    [Fact]
    public async Task Credentials_are_write_only()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var put = await PutAsync(client, "/api/v1/credentials/smtp", new
        {
            kind = "httpBasic",
            fields = new Dictionary<string, string> { ["login"] = "u", ["password"] = "p" },
        });
        Assert.Equal("smtp", (string)put["id"]!);

        var list = JsonNode.Parse(await client.GetStringAsync("/api/v1/credentials"))!.AsArray();
        var row = list.Single(c => (string?)c!["id"] == "smtp");
        Assert.Equal("httpBasic", (string?)row["kind"]!);
        Assert.Null(row["fields"]);   // значения недоступны (§7 write-only)
    }

    [Fact]
    public async Task Editor_page_is_served()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/editor/index.html");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("FlowForge", html);          // тулбокс/канвас MVP (ADR-0005)
        Assert.Contains("/api/v1/blocks", html);     // каталог блоков
    }
}
