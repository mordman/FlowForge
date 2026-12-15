using System.Text.Json.Nodes;
using FlowForge.Blocks.Std;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>FLW/VAR/SCR/OPS-блоки (§4.5/4.6/4.4/4.19): ветвление, merge, чанки, переменные, скрипты.</summary>
public sealed class FlwVarScrOpsBlocksTests
{
    private static readonly StartBlock Start = new();
    private static readonly IfElseBlock IfElse = new();
    private static readonly SwitchBlock Switch = new();
    private static readonly DelayBlock Delay = new();
    private static readonly MergeBlock Merge = new();
    private static readonly SplitInBatchesBlock SplitInBatches = new();
    private static readonly RespondToWebhookBlock Respond = new();
    private static readonly ErrorTriggerBlock ErrorTrigger = new();
    private static readonly NoOpBlock NoOp = new();
    private static readonly SetVariableBlock SetVariable = new();
    private static readonly GetVariableBlock GetVariable = new();
    private static readonly JavaScriptBlock JavaScript = new();
    private static readonly ExpressionBlock Expression = new();
    private static readonly LogBlock Log = new();

    [Fact]
    public async Task Start_emits_payload_when_no_items()
    {
        var config = TestBlocks.Json("""{ "payload": { "params": { "x": 1 } } }""");

        var result = await Start.ExecuteAsync(TestBlocks.Ctx(config), CancellationToken.None);

        var items = TestBlocks.Output(result);
        Assert.Single(items);
        Assert.Equal(1, (int)items[0].Json["params"]!.AsObject()["x"]!);
    }

    [Fact]
    public async Task Start_passes_items_through()
    {
        var items = TestBlocks.Items("""{ "a": 1 }""");

        var result = await Start.ExecuteAsync(TestBlocks.Ctx(TestBlocks.Json("{}"), items), CancellationToken.None);

        Assert.Single(TestBlocks.Output(result));
    }

    [Fact]
    public async Task IfElse_splits_by_condition()
    {
        var config = TestBlocks.Json("""{ "condition": "={{ $json.age >= 18 }}" }""");
        var items = TestBlocks.Items("""{ "age": 21 }""", """{ "age": 15 }""", """{ "age": 30 }""");

        var result = await IfElse.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        Assert.Equal(2, TestBlocks.Output(result, "true").Count);
        Assert.Single(TestBlocks.Output(result, "false"));
    }

    [Fact]
    public async Task Switch_expr_routes_and_fallback()
    {
        var config = TestBlocks.Json("""
            { "routes": [
                { "name": "big", "expr": "={{ $json.n > 100 }}" },
                { "name": "small", "expr": "={{ $json.n < 10 }}" }
            ] }
            """);
        var items = TestBlocks.Items("""{ "n": 500 }""", """{ "n": 5 }""", """{ "n": 50 }""");

        var result = await Switch.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        Assert.Single(TestBlocks.Output(result, "big"));
        Assert.Single(TestBlocks.Output(result, "small"));
        Assert.Single(TestBlocks.Output(result, "fallback"));
    }

    [Fact]
    public async Task Switch_value_mode()
    {
        var config = TestBlocks.Json("""
            { "mode": "value", "routes": [
                { "name": "red", "field": "color", "value": "red" },
                { "name": "blue", "field": "color", "value": "blue" }
            ] }
            """);
        var items = TestBlocks.Items("""{ "color": "blue" }""", """{ "color": "green" }""");

        var result = await Switch.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        Assert.Single(TestBlocks.Output(result, "blue"));
        Assert.Single(TestBlocks.Output(result, "fallback"));
    }

    [Fact]
    public async Task Delay_passes_items_after_pause()
    {
        var config = TestBlocks.Json("""{ "ms": 20 }""");
        var items = TestBlocks.Items("""{ "a": 1 }""");

        var result = await Delay.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        Assert.Single(TestBlocks.Output(result));
    }

    [Fact]
    public async Task Merge_append_and_byPosition_and_byKey_and_chooseBranch()
    {
        var items = TestBlocks.Items(
            """{ "__branch": "a", "a1": 1 }""",
            """{ "__branch": "b", "b1": 10 }""",
            """{ "__branch": "a", "a1": 2 }""",
            """{ "__branch": "b", "b1": 20 }""");

        var append = await Merge.ExecuteAsync(
            TestBlocks.Ctx(TestBlocks.Json("""{ "mode": "append" }"""), items), CancellationToken.None);
        Assert.Equal(4, TestBlocks.Output(append).Count);

        var byPosition = await Merge.ExecuteAsync(
            TestBlocks.Ctx(TestBlocks.Json("""{ "mode": "byPosition" }"""), items), CancellationToken.None);
        var positioned = TestBlocks.Output(byPosition);
        Assert.Equal(2, positioned.Count);
        Assert.Equal(1, (int)positioned[0].Json["a1"]!);
        Assert.Equal(10, (int)positioned[0].Json["b1"]!);

        var byKey = await Merge.ExecuteAsync(
            TestBlocks.Ctx(TestBlocks.Json("""{ "mode": "byKey", "key": "id", "primary": "left" }"""),
                TestBlocks.Items(
                    """{ "__branch": "left", "id": 1, "l": "x" }""",
                    """{ "__branch": "right", "id": 1, "r": "y" }""",
                    """{ "__branch": "right", "id": 2, "r": "z" }""")),
            CancellationToken.None);
        var joined = TestBlocks.Output(byKey);
        Assert.Single(joined);
        Assert.Equal("x", joined[0].Json["l"]!.ToString());
        Assert.Equal("y", joined[0].Json["r"]!.ToString());

        var chosen = await Merge.ExecuteAsync(
            TestBlocks.Ctx(TestBlocks.Json("""{ "mode": "chooseBranch", "branch": "b" }"""), items),
            CancellationToken.None);
        Assert.Equal(2, TestBlocks.Output(chosen).Count);
    }

    [Fact]
    public async Task SplitInBatches_chunks_then_done()
    {
        var config = TestBlocks.Json("""{ "batchSize": 2 }""");
        var items = TestBlocks.Items("""{ "i": 1 }""", """{ "i": 2 }""", """{ "i": 3 }""", """{ "i": 4 }""", """{ "i": 5 }""");
        var vars = new VariableScope();

        var first = await SplitInBatches.ExecuteAsync(TestBlocks.Ctx(config, items, vars), CancellationToken.None);
        var second = await SplitInBatches.ExecuteAsync(TestBlocks.Ctx(config, items, vars), CancellationToken.None);
        var third = await SplitInBatches.ExecuteAsync(TestBlocks.Ctx(config, items, vars), CancellationToken.None);
        var fourth = await SplitInBatches.ExecuteAsync(TestBlocks.Ctx(config, items, vars), CancellationToken.None);

        Assert.Equal(2, TestBlocks.Output(first).Count);
        Assert.Equal(2, TestBlocks.Output(second).Count);
        Assert.Single(TestBlocks.Output(third));
        Assert.Empty(TestBlocks.Output(third, "done"));
        var done = TestBlocks.Output(fourth, "done");
        Assert.Equal(5, done.Count);
        Assert.Empty(TestBlocks.Output(fourth, "main"));
    }

    [Fact]
    public async Task RespondToWebhook_sets_response_descriptor()
    {
        var config = TestBlocks.Json("""{ "statusCode": 201, "body": "={{ { ok: true } }}" }""");
        var items = TestBlocks.Items("""{ "a": 1 }""");

        var result = await Respond.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var output = TestBlocks.Output(result);
        var response = output[0].Json["__webhookResponse"]!.AsObject();
        Assert.Equal(201, (int)response["statusCode"]!);
        Assert.True((bool)response["body"]!.AsObject()["ok"]!);
    }

    [Fact]
    public async Task ErrorTrigger_payload_when_no_items()
    {
        var config = TestBlocks.Json("""{ "payload": { "error": { "code": "X" } } }""");

        var result = await ErrorTrigger.ExecuteAsync(TestBlocks.Ctx(config), CancellationToken.None);

        var items = TestBlocks.Output(result);
        Assert.Single(items);
        Assert.Equal("X", items[0].Json["error"]!.AsObject()["code"]!.ToString());
    }

    [Fact]
    public async Task NoOp_passthrough_and_drop()
    {
        var items = TestBlocks.Items("""{ "a": 1 }""");

        var pass = await NoOp.ExecuteAsync(TestBlocks.Ctx(TestBlocks.Json("{}"), items), CancellationToken.None);
        var drop = await NoOp.ExecuteAsync(
            TestBlocks.Ctx(TestBlocks.Json("""{ "dropItems": true }"""), items), CancellationToken.None);

        Assert.Single(TestBlocks.Output(pass));
        Assert.Single(TestBlocks.Output(drop));
        Assert.Equal(0, TestBlocks.Output(drop)[0].Json.Count);
    }

    [Fact]
    public async Task Variables_set_and_get_roundtrip()
    {
        var vars = new VariableScope();
        var items = TestBlocks.Items("""{ "a": 1 }""");

        await SetVariable.ExecuteAsync(
            TestBlocks.Ctx(TestBlocks.Json("""{ "name": "total", "value": "={{ 40 + 2 }}", "scope": "run" }"""), items, vars),
            CancellationToken.None);

        var result = await GetVariable.ExecuteAsync(
            TestBlocks.Ctx(TestBlocks.Json("""{ "name": "total" }"""), items, vars), CancellationToken.None);

        Assert.Equal(42L, (long)TestBlocks.Output(result)[0].Json["value"]!);
    }

    [Fact]
    public async Task GetVariable_default_when_missing()
    {
        var items = TestBlocks.Items("""{ "a": 1 }""");

        var result = await GetVariable.ExecuteAsync(
            TestBlocks.Ctx(TestBlocks.Json("""{ "name": "nope", "default": "none" }"""), items),
            CancellationToken.None);

        Assert.Equal("none", TestBlocks.Output(result)[0].Json["value"]!.ToString());
    }

    [Fact]
    public async Task JavaScript_per_item_mutation()
    {
        var config = TestBlocks.Json("""{ "mode": "perItem", "code": "$json.doubled = $json.v * 2;" }""");
        var items = TestBlocks.Items("""{ "v": 4 }""", """{ "v": 5 }""");

        var result = await JavaScript.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var output = TestBlocks.Output(result);
        Assert.Equal(2, output.Count);
        Assert.Equal(8, (int)output[0].Json["doubled"]!);
        Assert.Equal(10, (int)output[1].Json["doubled"]!);
    }

    [Fact]
    public async Task JavaScript_all_items_result_array()
    {
        var config = TestBlocks.Json("""{ "mode": "allItems", "code": "result = [ { s: 1 }, { s: 2 } ];" }""");

        var result = await JavaScript.ExecuteAsync(TestBlocks.Ctx(config, TestBlocks.Items("""{ "v": 1 }""")),
            CancellationToken.None);

        var output = TestBlocks.Output(result);
        Assert.Equal(2, output.Count);
        Assert.Equal(2, (int)output[1].Json["s"]!);
    }

    [Fact]
    public async Task Expression_block_writes_result_field()
    {
        var config = TestBlocks.Json("""{ "expr": "={{ $json.price * $json.qty }}" }""");
        var items = TestBlocks.Items("""{ "price": 7, "qty": 6 }""");

        var result = await Expression.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        Assert.Equal(42L, (long)TestBlocks.Output(result)[0].Json["result"]!);
    }

    [Fact]
    public async Task Log_block_interpolates_message()
    {
        var config = TestBlocks.Json("""{ "level": "warn", "message": "amount is {{ $json.amount }}" }""");
        var items = TestBlocks.Items("""{ "amount": 42 }""");

        var result = await Log.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var entry = TestBlocks.Output(result)[0].Json["__log"]!.AsObject();
        Assert.Equal("warn", entry["level"]!.ToString());
        Assert.Equal("amount is 42", entry["message"]!.ToString());
        Assert.Equal("run-1", entry["runId"]!.ToString());
    }
}
