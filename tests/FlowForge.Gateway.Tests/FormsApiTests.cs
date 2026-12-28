using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FlowForge.GraphEngine;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FlowForge.Gateway.Tests;

/// <summary>M2.4a — API форм и согласований (§4.16): подписанные single-use токены,
/// submit формы запускает run, карточка собирает quorum и возобновляет run,
/// POST /runs/{id}/events валидирует ключ ожидаемого события.
/// Follow-up D (M6, ADR-0009): тикеты — DbFormTicketStore (persist в form_tickets).</summary>
public sealed class FormsApiTests
{
    private static WebApplicationFactory<Program> CreateFactory()
        => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.UseSetting("FlowForge:ConnectionString",
                $"Data Source={Path.Combine(Path.GetTempPath(), $"ff-forms-{Guid.NewGuid():N}.db")}"));

    private static async Task<JsonObject> PostAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.IsSuccessStatusCode,
            $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
    }

    private static async Task<JsonObject> WaitForStatusAsync(
        HttpClient client, string runId, params string[] statuses)
    {
        for (var i = 0; i < 100; i++)
        {
            var response = await client.GetAsync($"/api/v1/runs/{runId}");
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                await Task.Delay(50);
                continue;
            }
            var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            var status = (string?)json["status"];
            if (statuses.Contains(status))
                return json;
            await Task.Delay(50);
        }
        var last = await client.GetStringAsync($"/api/v1/runs/{runId}");
        throw new TimeoutException($"run {runId} не достиг [{string.Join(",", statuses)}]: {last}");
    }

    private static JsonObject WorkflowDsl(string id, string nodesJson, string edgesJson)
        => JsonNode.Parse($$"""
            { "schemaVersion": "1.0",
              "metadata": { "id": "{{id}}", "name": "Формы", "version": "1.0.0" },
              "graph": { "nodes": {{nodesJson}}, "edges": {{edgesJson}} } }
            """)!.AsObject();

    [Fact]
    public async Task Form_get_issues_signed_ticket_and_submit_starts_run()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-form", """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "form", "type": "INT.FormTrigger", "version": "1.0.0",
                "config": { "form": { "title": "Заявка", "fields": [
                  { "name": "email", "label": "E-mail", "type": "email", "required": true },
                  { "name": "plan", "label": "Тариф", "type": "select", "options": ["lite", "pro"] } ] } } },
              { "id": "noop", "type": "FLW.NoOp", "version": "1.0.0" } ]
            """, """
            [ { "from": "start", "to": "form" }, { "from": "form", "to": "noop" } ]
            """));

        var form = JsonNode.Parse(
            await client.GetStringAsync("/api/v1/forms/wf-form/form"))!.AsObject();
        Assert.Equal("Заявка", (string)form["title"]!);
        Assert.Equal(2, form["fields"]!.AsArray().Count);
        var token = (string)form["token"]!;
        var signature = (string)form["signature"]!;
        Assert.Equal(32, token.Length);                       // 128-бит, hex
        Assert.Equal(64, signature.Length);                   // HMAC-SHA256

        var started = await PostAsync(client, "/api/v1/forms/wf-form/form", new
        {
            token,
            answers = new { email = "ada@x.io", plan = "pro" },
        });
        var runId = (string)started["runId"]!;
        var state = await WaitForStatusAsync(client, runId, "Succeeded");
        Assert.Equal("Succeeded", (string?)state["status"]);
    }

    [Fact]
    public async Task Form_token_is_single_use()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-once", """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "form", "type": "INT.FormTrigger", "version": "1.0.0" } ]
            """, """
            [ { "from": "start", "to": "form" } ]
            """));

        var form = JsonNode.Parse(
            await client.GetStringAsync("/api/v1/forms/wf-once/form"))!.AsObject();
        var token = (string)form["token"]!;

        await PostAsync(client, "/api/v1/forms/wf-once/form", new
        {
            token,
            answers = new { a = 1 },
        });
        var replay = await client.PostAsJsonAsync("/api/v1/forms/wf-once/form", new
        {
            token,
            answers = new { a = 2 },
        });
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);   // single-use
    }

    [Fact]
    public async Task Form_with_wrong_token_signature_rejected()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-sig", """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "form", "type": "INT.FormTrigger", "version": "1.0.0" } ]
            """, """
            [ { "from": "start", "to": "form" } ]
            """));

        var response = await client.PostAsJsonAsync("/api/v1/forms/wf-sig/form", new
        {
            token = "00000000000000000000000000000000",
            answers = new { a = 1 },
        });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);   // токен не выдан
    }

    [Fact]
    public async Task Approval_card_collects_quorum_and_resumes_run()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-approval", """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "approval", "type": "INT.ApprovalRequest", "version": "1.0.0",
                "config": { "title": "Оплата счёта", "options": ["approve", "reject"], "quorum": 2 } },
              { "id": "noop", "type": "FLW.NoOp", "version": "1.0.0" } ]
            """, """
            [ { "from": "start", "to": "approval" },
              { "from": "approval:approve", "to": "noop" } ]
            """));

        var started = await PostAsync(client, "/api/v1/runs", new { workflowId = "wf-approval" });
        var runId = (string)started["runId"]!;
        await WaitForStatusAsync(client, runId, "Paused");           // ждёт согласования

        // follow-up D: тикеты в БД — находим карточку через IFormTicketStore из DI
        var forms = factory.Services.GetRequiredService<FlowForge.Blocks.IFormTicketStore>();
        var ticket = await forms.FindAsync(runId, "approval:approval");
        Assert.NotNull(ticket);

        var card = JsonNode.Parse(
            await client.GetStringAsync($"/api/v1/approvals/{ticket!.Token}"))!.AsObject();
        Assert.Equal("Оплата счёта", (string)card["title"]!);
        Assert.Equal(2, (int)card["quorum"]!);

        var first = await PostAsync(client, $"/api/v1/approvals/{ticket.Token}",
            new { decision = "approve", by = "boss1" });
        Assert.Equal("waiting", (string?)first["status"]);          // 1/2
        await WaitForStatusAsync(client, runId, "Paused", "Running");

        var second = await PostAsync(client, $"/api/v1/approvals/{ticket.Token}",
            new { decision = "approve", by = "boss2" });
        Assert.Equal("Succeeded", (string)second["status"]!);      // кворум собран → run завершён
    }

    [Fact]
    public async Task Run_events_endpoint_resumes_wait_event_and_validates_key()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-wait", """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "wait", "type": "FLW.WaitEvent", "version": "1.0.0",
                "config": { "eventKey": "user-input" } },
              { "id": "noop", "type": "FLW.NoOp", "version": "1.0.0" } ]
            """, """
            [ { "from": "start", "to": "wait" }, { "from": "wait", "to": "noop" } ]
            """));

        var started = await PostAsync(client, "/api/v1/runs", new { workflowId = "wf-wait" });
        var runId = (string)started["runId"]!;
        await WaitForStatusAsync(client, runId, "Paused");

        var wrongKey = await client.PostAsJsonAsync($"/api/v1/runs/{runId}/events", new
        {
            eventKey = "other-key",
            payload = 1,
        });
        Assert.Equal(HttpStatusCode.Conflict, wrongKey.StatusCode);  // ждёт другой ключ

        var resumed = await PostAsync(client, $"/api/v1/runs/{runId}/events", new
        {
            eventKey = "user-input",
            answer = 42,
        });
        Assert.Equal("Succeeded", (string?)resumed["status"]!);    // run завершён
    }
}
