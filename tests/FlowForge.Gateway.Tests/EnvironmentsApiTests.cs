using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FlowForge.GraphEngine;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace FlowForge.Gateway.Tests;

/// <summary>M2.5 — API §6: экспорт/импорт DSL, синк-каталог (Git-worktree), шаблоны.</summary>
public sealed class EnvironmentsApiTests
{
    private static WebApplicationFactory<Program> CreateFactory()
        => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.UseSetting("FlowForge:ConnectionString",
                $"Data Source={Path.Combine(Path.GetTempPath(), $"ff-env-{Guid.NewGuid():N}.db")}"));

    private static async Task<JsonObject> PostAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.IsSuccessStatusCode,
            $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
    }

    private static JsonObject WorkflowDsl(string id) => JsonNode.Parse($$"""
        { "schemaVersion": "1.0",
          "metadata": { "id": "{{id}}", "name": "Сценарий", "version": "1.0.0" },
          "params": [ { "name": "maxRows", "type": "number", "default": 100 } ],
          "environments": { "dev": { "maxRows": 10 }, "prod": { "maxRows": 10000 } },
          "graph": {
            "nodes": [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "a", "type": "FLW.NoOp", "version": "1.0.0", "group": "g" } ],
            "edges": [ { "from": "start", "to": "a" } ],
            "groups": [ { "id": "g", "title": "Группа", "concurrency": 1 } ] } }
        """)!.AsObject();

    [Fact]
    public async Task Export_import_roundtrip_preserves_environments()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-env"));

        var exported = await client.GetStreamAsync("/api/v1/workflows/wf-env/export");
        var dsl = JsonNode.Parse(exported)!.AsObject();
        Assert.NotNull(dsl["environments"]);
        Assert.NotNull(dsl["graph"]!["groups"]);

        dsl["metadata"]!["id"] = "wf-imported";                     // импорт под новым id
        var imported = await PostAsync(client, "/api/v1/workflows/import", dsl);
        Assert.Equal("wf-imported", (string)imported["id"]!);

        var stored = JsonNode.Parse(
            await client.GetStringAsync("/api/v1/workflows/wf-imported"))!.AsObject();
        Assert.NotNull(stored["environments"]);
        Assert.Equal("g", (string?)stored["graph"]!["nodes"]!.AsArray()[1]!["group"]);
    }

    [Fact]
    public async Task Sync_export_writes_and_import_reads_worktree_directory()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ff-sync-{Guid.NewGuid():N}");
        using var factory = CreateFactory().WithWebHostBuilder(b =>
        {
            b.UseSetting("FlowForge:ConnectionString",
                $"Data Source={Path.Combine(Path.GetTempPath(), $"ff-env-{Guid.NewGuid():N}.db")}");
            b.UseSetting("FlowForge:SyncDirectory", dir);
        });
        using var client = factory.CreateClient();
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-a"));
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-b"));

        var exported = await PostAsync(client, "/api/v1/sync/export", new { });
        Assert.Equal(2, (int)exported["exported"]!);
        Assert.True(Directory.Exists(dir));
        Assert.Equal(2, Directory.EnumerateFiles(dir, "*.json").Count());
        var file = JsonNode.Parse(
            await File.ReadAllTextAsync(Path.Combine(dir, "wf-a.json")))!.AsObject();
        Assert.NotNull(file["environments"]);                     // Git-worktree: полный DSL

        var imported = await PostAsync(client, "/api/v1/sync/import", new { });
        Assert.Equal(2, imported["imported"]!.AsArray().Count);
        Assert.Empty(imported["failed"]!.AsArray());
    }

    [Fact]
    public async Task Templates_are_listed_and_instantiated()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var templates = JsonNode.Parse(
            await client.GetStringAsync("/api/v1/templates"))!.AsArray();
        Assert.True(templates.Count >= 3, $"шаблонов {templates.Count} < 3");
        Assert.Contains(templates, t => (string?)t!["id"] == "etl-nightly");
        Assert.Contains(templates, t => (string?)t!["id"] == "form-approval");
        Assert.Contains(templates, t => (string?)t!["id"] == "chat-bot");

        var created = await PostAsync(client, "/api/v1/templates/etl-nightly/instantiate",
            new { id = "wf-from-template", name = "Ночной ETL" });
        Assert.Equal("wf-from-template", (string)created["id"]!);

        var stored = JsonNode.Parse(
            await client.GetStringAsync("/api/v1/workflows/wf-from-template"))!.AsObject();
        Assert.Equal("Ночной ETL", (string?)stored["metadata"]!["name"]);
        Assert.NotNull(stored["environments"]);                    // шаблон пронёс окружения
        Assert.Equal(2, stored["graph"]!["groups"]!.AsArray().Count);

        var missing = await client.PostAsJsonAsync(
            "/api/v1/templates/no-such/instantiate", new { id = "x" });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Run_accepts_explicit_environment()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-run-env"));

        var started = await PostAsync(client, "/api/v1/runs",
            new { workflowId = "wf-run-env", environment = "dev" });
        var runId = (string)started["runId"]!;

        for (var i = 0; i < 80; i++)
        {
            var response = await client.GetAsync($"/api/v1/runs/{runId}");
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                await Task.Delay(50);   // run ещё не зафиксирован (202 + фон)
                continue;
            }
            var state = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            if ((string?)state["status"] == "Succeeded")
                return;   // явное окружение не роняет run
            await Task.Delay(50);
        }
        throw new TimeoutException($"run {runId} не завершился");
    }
}
