using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Blocks.Std.Tests;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M5.1e — FLW 6 + TIM 3 + SCR 2: финал каталога 202/202 (§4.2/§4.5/§4.15).</summary>
public sealed class FinalFlowBlocksTests
{
    private static Item J(string json) => new(TestBlocks.Json(json));

    [Fact]
    public void Sequence_passes_items_through()
    {
        var result = new SequenceBlock().ExecuteSync(
            TestBlocks.Ctx(new JsonObject { ["title"] = "Группа шагов" },
                items: [J("""{ "v": 1 }"""), J("""{ "v": 2 }""")]));
        Assert.Equal(2, result.Ports["main"].Count);
        Assert.Equal(1, (int)result.Ports["main"][0].Json["v"]!);
    }

    [Fact]
    public void While_generates_iterations_until_condition()
    {
        var result = new WhileBlock().ExecuteSync(TestBlocks.Ctx(new JsonObject
        { ["condition"] = "={{ $item.index < 4 }}", ["maxIterations"] = 100 },
            items: [J("""{ "seed": "s" }""")]));
        var items = result.Ports["main"];
        Assert.Equal(4, items.Count);
        Assert.Equal(0, (int)items[0].Json["__whileIndex"]!);
        Assert.Equal(3, (int)items[^1].Json["__whileIndex"]!);
        Assert.Equal("s", (string?)items[0].Json["seed"]!);

        // предохранитель
        var capped = new WhileBlock().ExecuteSync(TestBlocks.Ctx(new JsonObject
        { ["condition"] = "={{ true }}", ["maxIterations"] = 3 }, items: [J("{}")]));
        Assert.Equal(3, capped.Ports["main"].Count);
    }

    [Fact]
    public void BreakContinue_routes_break_continue_pass()
    {
        var result = new BreakContinueBlock().ExecuteSync(TestBlocks.Ctx(new JsonObject
        {
            ["breakCondition"] = "={{ $json.stop }}",
            ["continueCondition"] = "={{ $json.skip }}",
        }, items:
        [
            J("""{ "id": 1, "stop": true }"""),
            J("""{ "id": 2, "skip": true }"""),
            J("""{ "id": 3 }"""),
        ]));
        Assert.Single(result.Ports["break"]);
        Assert.Single(result.Ports["continue"]);
        Assert.Single(result.Ports["pass"]);
        Assert.Equal(1, (int)result.Ports["break"][0].Json["id"]!);
        Assert.True((bool)result.Ports["break"][0].Json["__loopBreak"]!);
    }

    [Fact]
    public void Throw_raises_workflow_exception_with_code()
    {
        var ex = Assert.Throws<WorkflowException>(() => new ThrowBlock().ExecuteSync(
            TestBlocks.Ctx(new JsonObject
            { ["code"] = "LIMIT", ["message"] = "превышен лимит {{ 2 + 3 }}" }, items: [J("{}")])));
        Assert.Equal("LIMIT", ex.Code);
        Assert.Equal("превышен лимит 5", ex.Message);
    }

    [Fact]
    public void Compensate_registers_in_workflow_vars()
    {
        var vars = new VariableScope();
        var result = new CompensateBlock().ExecuteSync(TestBlocks.Ctx(new JsonObject
        {
            ["subWorkflowId"] = "wf-undo-payment",
            ["reason"] = "оплата не прошла",
            ["params"] = new JsonObject { ["orderId"] = "={{ $json.order }}" },
        }, items: [J("""{ "order": "A-42" }""")], vars: vars));

        Assert.Equal("wf-undo-payment",
            (string?)result.Ports["main"].Single().Json["__compensationRegistered"]!);
        vars.TryGet("__compensations", out var list);
        var registration = ((JsonArray)list!)[0]!.AsObject();
        Assert.Equal("wf-undo-payment", (string?)registration["subWorkflowId"]!);
        Assert.Equal("A-42", (string?)registration["params"]!["orderId"]!);
        Assert.Equal("оплата не прошла", (string?)registration["reason"]!);
    }

    [Fact]
    public void RemoveDuplicates_keeps_first_by_key()
    {
        var result = new RemoveDuplicatesBlock().ExecuteSync(TestBlocks.Ctx(
            new JsonObject { ["key"] = "={{ $json.orderId }}" }, items:
            [
                J("""{ "orderId": "A", "n": 1 }"""),
                J("""{ "orderId": "B", "n": 2 }"""),
                J("""{ "orderId": "A", "n": 3 }"""),
                J("""{ "orderId": "A", "n": 4 }"""),
                J("""{ "orderId": "B", "n": 5 }"""),
            ]));
        var unique = result.Ports["main"];
        Assert.Equal(2, unique.Count);
        Assert.Equal(1, (int)unique[0].Json["n"]!);
        Assert.Equal(2, (int)unique[1].Json["n"]!);
    }

    [Fact]
    public void IntervalTrigger_validates_and_emits_next_run()
    {
        var result = new IntervalTriggerBlock().ExecuteSync(TestBlocks.Ctx(new JsonObject
        { ["intervalSec"] = 900 }));
        var payload = result.Ports["main"].Single().Json;
        Assert.Equal(900, (int)payload["__intervalSec"]!);
        Assert.NotNull(payload["__nextRun"]);

        Assert.Throws<InvalidOperationException>(() => new IntervalTriggerBlock().ExecuteSync(
            TestBlocks.Ctx(new JsonObject { ["intervalSec"] = 0 })));
    }

    [Fact]
    public void ScheduleOnce_is_empty_before_time_and_fires_after()
    {
        var future = DateTimeOffset.UtcNow.AddHours(1).ToString("O");
        var early = new ScheduleOnceBlock().ExecuteSync(TestBlocks.Ctx(new JsonObject
        { ["at"] = future }));
        Assert.Empty(early.Ports["main"]);

        var past = DateTimeOffset.UtcNow.AddHours(-1).ToString("O");
        var fired = new ScheduleOnceBlock().ExecuteSync(TestBlocks.Ctx(new JsonObject
        { ["at"] = past, ["payload"] = new JsonObject { ["kind"] = "напоминание" } }));
        Assert.Single(fired.Ports["main"]);
        Assert.Equal("напоминание", (string?)fired.Ports["main"].Single().Json["kind"]!);

        Assert.Throws<InvalidOperationException>(() => new ScheduleOnceBlock().ExecuteSync(
            TestBlocks.Ctx(new JsonObject { ["at"] = "не-дата" })));
    }

    [Fact]
    public void BusinessCalendar_routes_workday_weekend_and_holiday()
    {
        // дата — глобальный параметр блока; по одному вызову на дату:
        // 2026-12-17 — четверг (рабочий), 2026-12-19 — суббота, 2026-12-31 — четверг, но праздник

        foreach (var (date, expectBusiness) in new[]
                 { ("2026-12-17", true), ("2026-12-19", false), ("2026-12-31", false) })
        {
            var single = new BusinessCalendarBlock().ExecuteSync(TestBlocks.Ctx(new JsonObject
            {
                ["date"] = date,
                ["workdays"] = new JsonArray(1, 2, 3, 4, 5),
                ["holidays"] = new JsonArray("2026-12-31"),
            }, items: [J("{}")]));
            Assert.Equal(expectBusiness ? 1 : 0, single.Ports["business"].Count);
            Assert.Equal(expectBusiness ? 0 : 1, single.Ports["nonBusiness"].Count);
        }
    }

    [Fact]
    public async Task CSharpScript_evaluates_with_globals()
    {
        var result = await new CSharpScriptBlock().ExecuteAsync(TestBlocks.Ctx(new JsonObject
        {
            ["script"] = """
                var total = 0;
                foreach (var property in Json!) total += property.Value?.GetValue<int>() ?? 0;
                return $"сумма={total}; индекс={Index}";
                """,
        }, items:
        [
            new Item(new JsonObject { ["a"] = 10, ["b"] = 32 }),
        ]), CancellationToken.None);
        Assert.Equal("сумма=42; индекс=0",
            (string?)result.Ports["main"].Single().Json["scriptResult"]!);
    }

    private sealed class SandboxHttp : FlowForge.Blocks.IHttpClientFactory
    {
        public System.Net.Http.HttpRequestMessage? Last { get; private set; }
        public string? LastBody { get; private set; }

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(SandboxHttp owner) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
            {
                owner.Last = request;
                owner.LastBody = request.Content is null ? null
                    : await request.Content.ReadAsStringAsync(ct);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{ "exitCode": 0, "stdout": "OK: файл скопирован", "stderr": "", "timedOut": false }""",
                        Encoding.UTF8, "application/json"),
                };
            }
        }
    }

    [Fact]
    public async Task PowerShell_runs_via_sandbox_process()
    {
        var http = new SandboxHttp();
        var result = await new PowerShellBlock().ExecuteAsync(TestBlocks.Ctx(new JsonObject
        { ["script"] = "Copy-Item a b" }, http: http), CancellationToken.None);

        Assert.Equal("OK: файл скопирован", (string?)result.Ports["main"].Single().Json["stdout"]!);
        Assert.Equal(0, (int)result.Ports["main"].Single().Json["exitCode"]!);
        var payload = JsonNode.Parse(http.LastBody!)!.AsObject();
        Assert.Equal("pwsh", (string?)payload["command"]!);
        var args = payload["args"]!.AsArray();
        Assert.Equal("-Command", (string?)args[2]!);
        Assert.Equal("Copy-Item a b", (string?)args[3]!);
    }
}

internal static class BlockExecuteSyncExtensions
{
    /// <summary>Синхронный прогон для простых блоков в тестах.</summary>
    public static BlockResult ExecuteSync(this IBlock block, BlockContext ctx) =>
        block.ExecuteAsync(ctx, CancellationToken.None).GetAwaiter().GetResult();
}
