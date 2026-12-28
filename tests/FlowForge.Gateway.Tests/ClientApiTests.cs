using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace FlowForge.Gateway.Tests;

/// <summary>
/// M6.0: API-гэпы для клиента (§6, §18-27): каталог запусков (фильтры/пагинация),
/// превью выражений редактора (§2), вебхук-маршруты test/prod с раздельными URL.
/// </summary>
public sealed class ClientApiTests
{
    private static WebApplicationFactory<Program> CreateFactory()
        => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.UseSetting("FlowForge:ConnectionString",
                $"Data Source={Path.Combine(Path.GetTempPath(), $"ff-cli-{Guid.NewGuid():N}.db")}"));

    private static async Task<JsonObject> PostAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.IsSuccessStatusCode,
            $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
    }

    private static JsonObject WorkflowDsl(string id, string extraNode = "", string extraEdge = "") =>
        JsonNode.Parse($$"""
            { "schemaVersion": "1.0",
              "metadata": { "id": "{{id}}", "name": "Сценарий {{id}}", "version": "1.0.0" },
              "graph": {
                "nodes": [
                  { "id": "start", "type": "FLW.Start", "version": "1.0.0" }{{extraNode}}
                ],
                "edges": [ {{extraEdge}} ] } }
            """)!.AsObject();

    private static async Task<JsonObject> StartRunAsync(HttpClient client, string workflowId)
    {
        var response = await client.PostAsJsonAsync("/api/v1/runs", new { workflowId });
        Assert.True(response.IsSuccessStatusCode, $"POST /runs: {(int)response.StatusCode}");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
    }

    private static async Task WaitForTerminalAsync(HttpClient client, string runId)
    {
        for (var i = 0; i < 80; i++)
        {
            var response = await client.GetAsync($"/api/v1/runs/{runId}");
            if (!response.IsSuccessStatusCode) { await Task.Delay(100); continue; }
            var state = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            var status = (string?)state["status"];
            if (status is "Succeeded" or "Failed" or "Cancelled")
                return;
            await Task.Delay(100);
        }
        throw new TimeoutException($"run {runId} не завершился");
    }

    [Fact]
    public async Task Runs_list_filters_paging_and_summaries()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-list-a"));
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-list-b"));

        var runA1 = (string)(await StartRunAsync(client, "wf-list-a"))["runId"]!;
        var runA2 = (string)(await StartRunAsync(client, "wf-list-a"))["runId"]!;
        var runB1 = (string)(await StartRunAsync(client, "wf-list-b"))["runId"]!;
        await WaitForTerminalAsync(client, runA1);
        await WaitForTerminalAsync(client, runA2);
        await WaitForTerminalAsync(client, runB1);

        // полный список
        var all = JsonNode.Parse(await client.GetStringAsync("/api/v1/runs"))!.AsObject();
        Assert.Equal(3, (int)all["total"]!);
        Assert.Equal(3, all["items"]!.AsArray().Count);
        var first = all["items"]!.AsArray()[0]!.AsObject();
        Assert.Contains(new[] { runA2, runB1, runA1 }, id => id == (string?)first["runId"]);
        Assert.Equal("Succeeded", (string?)first["status"]);
        Assert.True((int)first["nodesTotal"]! >= 1, "сводка: nodesTotal");
        Assert.True(first["startedAt"]!.GetValue<DateTimeOffset>() > DateTimeOffset.MinValue);

        // фильтр по workflowId
        var onlyA = JsonNode.Parse(await client.GetStringAsync("/api/v1/runs?workflowId=wf-list-a"))!.AsObject();
        Assert.Equal(2, (int)onlyA["total"]!);
        Assert.All(onlyA["items"]!.AsArray(), n => Assert.Equal("wf-list-a", (string?)n!["workflowId"]!));

        // фильтр по статусу
        var succeeded = JsonNode.Parse(await client.GetStringAsync("/api/v1/runs?status=Succeeded"))!.AsObject();
        Assert.Equal(3, (int)succeeded["total"]!);
        var failed = JsonNode.Parse(await client.GetStringAsync("/api/v1/runs?status=Failed"))!.AsObject();
        Assert.Equal(0, (int)failed["total"]!);
        Assert.Empty(failed["items"]!.AsArray());

        // пагинация: pageSize=2 → вторая страница с одним элементом
        var page1 = JsonNode.Parse(await client.GetStringAsync("/api/v1/runs?page=1&pageSize=2"))!.AsObject();
        Assert.Equal(2, page1["items"]!.AsArray().Count);
        var page2 = JsonNode.Parse(await client.GetStringAsync("/api/v1/runs?page=2&pageSize=2"))!.AsObject();
        Assert.Single(page2["items"]!.AsArray());

        // неизвестный статус → 400 с пояснением
        var bad = await client.GetAsync("/api/v1/runs?status=NoSuch");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("статус", await bad.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Expressions_evaluate_full_field_interpolation_and_errors()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        // полное поле-выражение → типизированный результат
        var full = await PostAsync(client, "/api/v1/expressions/evaluate", new
        {
            expression = "={{ $json.price * 2 }}",
            json = new { price = 21 },
        });
        Assert.Equal(42, (int)full["result"]!);

        // интерполяция внутри строки
        var interp = await PostAsync(client, "/api/v1/expressions/evaluate", new
        {
            expression = "счёт №{{ $json.number }} на {{ $json.total }} ₽",
            json = new { number = "A-117", total = 1200 },
        });
        Assert.Equal("счёт №A-117 на 1200 ₽", (string)interp["result"]!);

        // $vars/$params доступны
        var vars = await PostAsync(client, "/api/v1/expressions/evaluate", new
        {
            expression = "={{ $vars.threshold + $params.step }}",
            vars = new { threshold = 10 },
            @params = new { step = 5 },
        });
        Assert.Equal(15, (int)vars["result"]!);

        // секреты в предпросмотре — [REDACTED] (§7)
        var secret = await PostAsync(client, "/api/v1/expressions/evaluate", new
        {
            expression = "={{ $secrets.ref('smtp/password') }}",
            json = new { },
        });
        Assert.Equal("[REDACTED]", (string)secret["result"]!);

        // ошибка выражения → 422 EXPR_ERROR
        var error = await client.PostAsJsonAsync("/api/v1/expressions/evaluate",
            new { expression = "={{ $json.a + }}" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, error.StatusCode);
        Assert.Contains("EXPR_ERROR", await error.Content.ReadAsStringAsync());

        // пустое выражение → 400
        var empty = await client.PostAsJsonAsync("/api/v1/expressions/evaluate", new { expression = "" });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
    }

    [Fact]
    public async Task Webhook_routes_test_and_prod_urls_start_runs()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        // сценарий с вебхук-узлом (маршрут invoice-hook, onReceived)
        var dsl = WorkflowDsl("wf-hook",
            ", { \"id\": \"hook\", \"type\": \"RCV.HttpWebhook\", \"version\": \"1.0.0\", " +
            "\"config\": { \"path\": \"invoice-hook\", \"method\": \"POST\", \"responseMode\": \"onReceived\" } }",
            "{ \"from\": \"start\", \"to\": \"hook\" }");
        await PostAsync(client, "/api/v1/workflows", dsl);

        // список маршрутов
        var routes = JsonNode.Parse(await client.GetStringAsync("/api/v1/webhooks"))!.AsArray();
        var hook = routes.Single(r => (string?)r!["route"] == "invoice-hook").AsObject();
        Assert.Equal("wf-hook", (string?)hook["workflowId"]);
        Assert.Equal("POST", (string?)hook["method"]);
        Assert.Equal("onReceived", (string?)hook["responseMode"]);

        // тестовый URL: тело → run, 202 Accepted
        var testResponse = await client.PostAsJsonAsync("/api/v1/webhooks/test/invoice-hook",
            new { amount = 1500, currency = "RUB" });
        Assert.Equal(HttpStatusCode.Accepted, testResponse.StatusCode);
        var testBody = JsonNode.Parse(await testResponse.Content.ReadAsStringAsync())!.AsObject();
        Assert.True((bool)testBody["test"]!);
        var runId = (string)testBody["runId"]!;
        await WaitForTerminalAsync(client, runId);
        var run = JsonNode.Parse(await client.GetStringAsync($"/api/v1/runs/{runId}"))!.AsObject();
        Assert.Equal("Succeeded", (string)run["status"]!);

        // прод-URL: тот же маршрут, test=false
        var prodResponse = await client.PostAsJsonAsync("/api/v1/webhooks/invoice-hook", new { amount = 1 });
        Assert.Equal(HttpStatusCode.Accepted, prodResponse.StatusCode);
        var prodBody = JsonNode.Parse(await prodResponse.Content.ReadAsStringAsync())!.AsObject();
        Assert.False((bool)prodBody["test"]!);
        await WaitForTerminalAsync(client, (string)prodBody["runId"]!);

        // неизвестный маршрут → 404
        var missing = await client.PostAsJsonAsync("/api/v1/webhooks/no-such-route", new { });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        // GET /webhooks/test/{route} — GET-маршрут тоже принимает (метод не ограничивается per-route: сервер -> журнал)
        var getProbe = await client.GetAsync("/api/v1/webhooks/invoice-hook");
        Assert.True(getProbe.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.OK,
            $"GET вебхук: {(int)getProbe.StatusCode}");
    }

    [Fact]
    public async Task Webhook_lastNode_mode_waits_for_run_result()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var dsl = WorkflowDsl("wf-hook-sync",
            ", { \"id\": \"hook\", \"type\": \"RCV.HttpWebhook\", \"version\": \"1.0.0\", " +
            "\"config\": { \"path\": \"echo-hook\", \"responseMode\": \"lastNode\" } }",
            "{ \"from\": \"start\", \"to\": \"hook\" }");
        await PostAsync(client, "/api/v1/workflows", dsl);

        // lastNode: ждём завершения run и отдаём последний выход (≤30 с)
        var response = await client.PostAsJsonAsync("/api/v1/webhooks/echo-hook", new { hello = "мир" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        Assert.Equal("Succeeded", (string?)body["status"]);
        Assert.False((bool)body["test"]!);
        Assert.NotNull(body["output"]);
    }

    [Fact]
    public async Task Webhook_route_cache_invalidated_on_workflow_save()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        // сценарий с вебхук-маршрутом cache-hook (onReceived)
        var dsl = WorkflowDsl("wf-cache-hook",
            ", { \"id\": \"hook\", \"type\": \"RCV.HttpWebhook\", \"version\": \"1.0.0\", " +
            "\"config\": { \"path\": \"cache-hook\", \"responseMode\": \"onReceived\" } }",
            "{ \"from\": \"start\", \"to\": \"hook\" }");
        await PostAsync(client, "/api/v1/workflows", dsl);

        var before = JsonNode.Parse(await client.GetStringAsync("/api/v1/webhooks"))!.AsArray();
        Assert.True(before.Any(r => (string?)r!["route"]! == "cache-hook"), "маршрут cache-hook в списке");

        // путь узла изменён — маршрут должен обновиться сразу, не дожидаясь TTL (M4: инвалидация при сохранении)
        dsl["graph"]!["nodes"]!.AsArray()
            .Single(n => (string?)n!["id"]! == "hook")!["config"]!["path"] = "cache-hook-2";
        var put = await client.PutAsJsonAsync("/api/v1/workflows/wf-cache-hook", dsl);
        Assert.True(put.IsSuccessStatusCode,
            $"PUT: {(int)put.StatusCode} {await put.Content.ReadAsStringAsync()}");

        var after = JsonNode.Parse(await client.GetStringAsync("/api/v1/webhooks"))!.AsArray();
        Assert.False(after.Any(r => (string?)r!["route"]! == "cache-hook"), "старый маршрут исчез сразу (кеш инвалидирован)");
        Assert.True(after.Any(r => (string?)r!["route"]! == "cache-hook-2"), "новый маршрут в списке");
    }
}
