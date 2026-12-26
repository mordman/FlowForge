using System.Globalization;
using System.Text.Json.Nodes;
using FlowForge.Expressions;
using Xunit;

namespace FlowForge.Expressions.Tests;

/// <summary>§2: ≥ 50 автотестов выражений — доступ к данным, даты, секреты, песочница, лимиты, типы, ошибки.</summary>
public sealed class ExpressionEngineTests
{
    private static readonly ExpressionEngine Engine = new();

    private static readonly DateTimeOffset FixedNow = new(2026, 12, 15, 14, 30, 45, TimeSpan.Zero);

    private static ExpressionContext Ctx(
        JsonObject? json = null,
        IReadOnlyDictionary<string, object?>? vars = null,
        IReadOnlyDictionary<string, JsonObject>? nodes = null,
        IReadOnlyList<JsonObject>? items = null,
        int itemIndex = 0,
        Func<string, string>? secrets = null,
        bool preview = false,
        IReadOnlyDictionary<string, object?>? parameters = null,
        IReadOnlyDictionary<string, string>? env = null) => new()
    {
        Json = json ?? [],
        ItemIndex = itemIndex,
        Items = items ?? (json is null ? [] : [json]),
        Vars = vars ?? new Dictionary<string, object?>(),
        Params = parameters ?? new Dictionary<string, object?>(),
        Env = env ?? new Dictionary<string, string>(),
        NodeOutputs = nodes ?? new Dictionary<string, JsonObject>(),
        Now = FixedNow,
        RunId = "run-1",
        RunIndex = 3,
        WorkflowId = "wf-1",
        WorkflowName = "Test WF",
        NodeId = "node-1",
        NodeName = "Prepare",
        SecretResolver = secrets,
        Preview = preview,
    };

    // ── 1. Полное поле-выражение: типизированный результат ─────────────────────
    [Theory]
    [InlineData("={{ 40 + 2 }}", 42L)]
    [InlineData("={{ 7 / 2 }}", 3.5)]
    [InlineData("={{ 10 === 10 }}", true)]
    [InlineData("={{ 10 !== 10 }}", false)]
    [InlineData("={{ 'a' + 'b' }}", "ab")]
    public void Full_field_returns_typed_value(string expression, object expected)
        => Assert.Equal(expected, Engine.Evaluate(expression, Ctx()));

    [Fact]
    public void Full_field_null_and_undefined_return_null()
    {
        Assert.Null(Engine.Evaluate("={{ null }}", Ctx()));
        Assert.Null(Engine.Evaluate("={{ $json.nosuch }}", Ctx()));
    }

    [Fact]
    public void Full_field_object_and_array_return_json_nodes()
    {
        var obj = Assert.IsType<JsonObject>(Engine.Evaluate("={{ { a: 1, b: 'x' } }}", Ctx()));
        Assert.Equal(1, (int)obj["a"]!);
        var arr = Assert.IsType<JsonArray>(Engine.Evaluate("={{ [1, 2, 3] }}", Ctx()));
        Assert.Equal(3, arr.Count);
    }

    [Fact]
    public void Literal_without_expression_returns_as_is()
        => Assert.Equal("just a text", Engine.Evaluate("just a text", Ctx()));

    // ── 2. Доступ к данным ─────────────────────────────────────────────────────
    [Theory]
    [InlineData("={{ $json.name }}", "World")]
    [InlineData("={{ $json.amount * 2 }}", 200L)]
    [InlineData("={{ $json.nested.deep }}", 7L)]
    [InlineData("={{ $json.flag }}", false)]
    public void Json_access(string expression, object expected)
    {
        var json = JsonNode.Parse("""{ "name": "World", "amount": 100, "nested": { "deep": 7 }, "flag": false }""")!.AsObject();
        Assert.Equal(expected, Engine.Evaluate(expression, Ctx(json)));
    }

    [Theory]
    [InlineData("={{ 2 + 3 * 4 }}", 14L)]
    [InlineData("={{ (2 + 3) * 4 }}", 20L)]
    [InlineData("={{ -5 + 10 }}", 5L)]
    [InlineData("={{ 100 % 7 }}", 2L)]
    [InlineData("={{ 'ab'.toUpperCase() }}", "AB")]
    [InlineData("={{ 'ab'.length }}", 2L)]
    [InlineData("={{ [1, 2, 3].reduce((s, v) => s + v, 0) }}", 6L)]
    public void Arithmetic_and_strings(string expression, object expected)
        => Assert.Equal(expected, Engine.Evaluate(expression, Ctx()));

    [Theory]
    [InlineData("={{ $vars.counter + 1 }}", 42L)]
    [InlineData("={{ $vars.missing || 'none' }}", "none")]
    public void Vars_access(string expression, object expected)
        => Assert.Equal(expected, Engine.Evaluate(expression,
            Ctx(vars: new Dictionary<string, object?> { ["counter"] = 41L })));

    [Theory]
    [InlineData("={{ $params.depth * 2 }}", 10L)]
    [InlineData("={{ $params.name }}", "ETL")]
    public void Params_access(string expression, object expected)
        => Assert.Equal(expected, Engine.Evaluate(expression,
            Ctx(parameters: new Dictionary<string, object?> { ["depth"] = 5L, ["name"] = "ETL" })));

    [Theory]
    [InlineData("={{ $env.TZ }}", "Europe/Moscow")]
    public void Env_access(string expression, object expected)
        => Assert.Equal(expected, Engine.Evaluate(expression,
            Ctx(env: new Dictionary<string, string> { ["TZ"] = "Europe/Moscow" })));

    [Theory]
    [InlineData("={{ $item.index }}", 2L)]
    [InlineData("={{ $item.json.name }}", "World")]
    [InlineData("={{ $items.length }}", 1L)]
    public void Item_and_items(string expression, object expected)
    {
        var json = JsonNode.Parse("""{ "name": "World" }""")!.AsObject();
        Assert.Equal(expected, Engine.Evaluate(expression, Ctx(json, itemIndex: 2)));
    }

    [Theory]
    [InlineData("={{ $('Read File').fileName }}", "invoice.pdf")]
    [InlineData("={{ $('Read File').size + 1 }}", 1025L)]
    public void Node_output_access(string expression, object expected)
    {
        var nodes = new Dictionary<string, JsonObject>
        {
            ["Read File"] = JsonNode.Parse("""{ "fileName": "invoice.pdf", "size": 1024 }""")!.AsObject(),
        };
        Assert.Equal(expected, Engine.Evaluate(expression, Ctx(nodes: nodes)));
    }

    [Fact]
    public void Unknown_node_throws_expr_error()
    {
        var ex = Assert.Throws<ExpressionException>(
            () => Engine.Evaluate("={{ $('Nope').x }}", Ctx()));
        Assert.StartsWith("EXPR_ERROR", ex.Message);
    }

    [Theory]
    [InlineData("={{ $execution.id }}", "run-1")]
    [InlineData("={{ $execution.runIndex }}", 3L)]
    [InlineData("={{ $workflow.id }}", "wf-1")]
    [InlineData("={{ $workflow.name }}", "Test WF")]
    [InlineData("={{ $node.id }}", "node-1")]
    [InlineData("={{ $node.name }}", "Prepare")]
    public void Execution_workflow_node_context(string expression, object expected)
        => Assert.Equal(expected, Engine.Evaluate(expression, Ctx()));

    // ── 3. Даты: $now фиксируется контекстом; JS Date рендерит в таймзоне хоста ──
    [Fact]
    public void Dates_are_fixed_by_context_in_host_timezone()
    {
        var local = FixedNow.ToLocalTime();
        Assert.Equal((long)local.Year, Engine.Evaluate("={{ $now.getFullYear() }}", Ctx()));
        Assert.Equal((long)local.Month - 1, Engine.Evaluate("={{ $now.getMonth() }}", Ctx()));   // 0-based
        Assert.Equal((long)local.Hour, Engine.Evaluate("={{ $now.getHours() }}", Ctx()));
        Assert.Equal(0L, Engine.Evaluate("={{ $today.getHours() }}", Ctx()));
        Assert.Equal((long)local.Day, Engine.Evaluate("={{ $today.getDate() }}", Ctx()));
    }

    [Fact]
    public void Format_date_helper_uses_host_timezone()
    {
        var local = FixedNow.ToLocalTime();
        Assert.Equal(local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Engine.Evaluate("={{ formatDate($now, 'yyyy-MM-dd') }}", Ctx()));
        Assert.Equal(local.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            Engine.Evaluate("={{ formatDate($now, 'HH:mm:ss') }}", Ctx()));
        Assert.Equal(local.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
            Engine.Evaluate("={{ formatDate($today, 'dd.MM.yyyy') }}", Ctx()));
    }

    // ── 4. Хелперы: base64, хэши ────────────────────────────────────────────────
    [Theory]
    [InlineData("={{ base64('abc') }}", "YWJj")]
    [InlineData("={{ base64Decode('YWJj') }}", "abc")]
    public void Base64_helpers(string expression, string expected)
        => Assert.Equal(expected, Engine.Evaluate(expression, Ctx()));

    [Fact]
    public void Sha256_known_vector()
        => Assert.Equal(
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            Engine.Evaluate("={{ sha256('abc') }}", Ctx()));

    [Fact]
    public void Sha512_returns_128_hex_chars()
    {
        var hash = Assert.IsType<string>(Engine.Evaluate("={{ sha512('abc') }}", Ctx()));
        Assert.Equal(128, hash.Length);
    }

    // ── 5. Интерполяция ─────────────────────────────────────────────────────────
    [Theory]
    [InlineData("Hello {{ $json.name }}!", "Hello World!")]
    [InlineData("a{{ 1 }}b{{ 2 }}c", "a1b2c")]
    [InlineData("{{'x'}}{{'y'}}", "xy")]
    [InlineData("no placeholders", "no placeholders")]
    [InlineData("{{ $json.amount * 3 }}", "300")]
    [InlineData("{{ true }} and {{ false }}", "true and false")]
    [InlineData("{{ null }}", "")]
    [InlineData("{{ $json.nested.deep + 1 }}", "8")]
    public void Interpolation(string text, string expected)
    {
        var json = JsonNode.Parse("""{ "name": "World", "amount": 100, "nested": { "deep": 7 } }""")!.AsObject();
        Assert.Equal(expected, Engine.Interpolate(text, Ctx(json)));
    }

    [Fact]
    public void Full_field_string_inside_interpolate_returns_typed_to_string()
        => Assert.Equal("42", Engine.Interpolate("={{ 40 + 2 }}", Ctx()));

    [Fact]
    public void Too_many_interpolations_throws()
    {
        var text = string.Concat(Enumerable.Repeat("{{ 1 }}", 70));
        var ex = Assert.Throws<ExpressionException>(() => Engine.Interpolate(text, Ctx()));
        Assert.StartsWith("EXPR_ERROR", ex.Message);
    }

    // ── 6. Секреты: только по ссылке, redaction в предпросмотре ─────────────────
    [Fact]
    public void Secret_ref_is_redacted_in_preview()
        => Assert.Equal("[REDACTED]", Engine.Evaluate("={{ $secrets.ref('smtp-password') }}", Ctx(preview: true)));

    [Fact]
    public void Secret_ref_resolves_just_in_time()
        => Assert.Equal("s3cr3t", Engine.Evaluate(
            "={{ $secrets.ref('smtp-password') }}",
            Ctx(secrets: name => name == "smtp-password" ? "s3cr3t" : "unknown")));

    [Fact]
    public void Secret_ref_without_resolver_throws()
    {
        var ex = Assert.Throws<ExpressionException>(
            () => Engine.Evaluate("={{ $secrets.ref('x') }}", Ctx()));
        Assert.StartsWith("EXPR_ERROR", ex.Message);
    }

    // ── 7. Truthiness (IfElse / FilterRows, §1.4) ──────────────────────────────
    [Theory]
    [InlineData("={{ 1 }}", true)]
    [InlineData("={{ 0 }}", false)]
    [InlineData("={{ '' }}", false)]
    [InlineData("={{ 'x' }}", true)]
    [InlineData("={{ null }}", false)]
    [InlineData("={{ $json.amount > 100 }}", false)]
    [InlineData("={{ $json.amount >= 100 }}", true)]
    [InlineData("={{ $json.items.length > 0 }}", true)]
    public void Truthiness(string expression, bool expected)
    {
        var json = JsonNode.Parse("""{ "amount": 100, "items": [1] }""")!.AsObject();
        Assert.Equal(expected, Engine.IsTrue(expression, Ctx(json)));
    }

    // ── 8. Песочница: побеги блокируются, лимиты работают ───────────────────────
    [Fact]
    public void Infinite_loop_is_cut_by_statement_limit()
    {
        var ex = Assert.Throws<ExpressionException>(
            () => Engine.Evaluate("={{ (function () { while (true) { } })() }}", Ctx()));
        Assert.StartsWith("EXPR_ERROR", ex.Message);
    }

    [Fact]
    public void Deep_recursion_is_cut_by_limits()
    {
        var ex = Assert.Throws<ExpressionException>(
            () => Engine.Evaluate("={{ (function f (n) { return n <= 0 ? 0 : f(n - 1); })(100000) }}", Ctx()));
        Assert.StartsWith("EXPR_ERROR", ex.Message);
    }

    [Fact]
    public void Huge_string_is_cut_by_limits()
    {
        // 20 МБ строки: бюджет памяти песочницы + лимит результата 1 МБ — оба ниже
        var ex = Assert.Throws<ExpressionException>(
            () => Engine.Evaluate("={{ 'x'.repeat(20000000) }}", Ctx()));
        Assert.StartsWith("EXPR_ERROR", ex.Message);
    }

    [Fact]
    public void Oversized_result_is_rejected()
    {
        var ex = Assert.Throws<ExpressionException>(
            () => Engine.Evaluate("={{ 'x'.repeat(1500000) }}", Ctx()));
        Assert.StartsWith("EXPR_ERROR", ex.Message);
    }

    [Theory]
    [InlineData("={{ process.env }}")]
    [InlineData("={{ require('fs') }}")]
    [InlineData("={{ import('fs') }}")]
    public void No_globals_no_fs_no_require(string expression)
    {
        var ex = Assert.Throws<ExpressionException>(() => Engine.Evaluate(expression, Ctx()));
        Assert.StartsWith("EXPR_ERROR", ex.Message);
    }

    [Fact]
    public void Engines_do_not_share_state_between_calls()
    {
        Assert.Equal(5L, Engine.Evaluate("={{ globalThis.__leak = 5 }}", Ctx()));
        Assert.Equal("undefined", Engine.Evaluate("={{ typeof globalThis.__leak }}", Ctx()));
    }

    // ── 9. Ошибки ───────────────────────────────────────────────────────────────
    [Fact]
    public void Syntax_error_becomes_expr_error()
    {
        var ex = Assert.Throws<ExpressionException>(() => Engine.Evaluate("={{ 1 + }}", Ctx()));
        Assert.StartsWith("EXPR_ERROR", ex.Message);
    }

    [Fact]
    public void Function_result_type_is_rejected()
    {
        var ex = Assert.Throws<ExpressionException>(() => Engine.Evaluate("={{ () => 1 }}", Ctx()));
        Assert.StartsWith("EXPR_ERROR", ex.Message);
    }

    // ── 10. Сырые скрипты (SCR.JavaScript) ─────────────────────────────────────
    [Fact]
    public void Script_mutates_json()
    {
        var json = JsonNode.Parse("""{ "price": 10, "qty": 5 }""")!.AsObject();
        var result = Engine.ScriptJson("$json.total = $json.price * $json.qty;", Ctx(json));
        Assert.NotNull(result);
        Assert.Equal(50, (int)result!["total"]!);
    }

    [Fact]
    public void Script_result_array()
    {
        var result = Engine.ScriptResultArray("result = [1, 2, 3];", Ctx());
        Assert.Equal(3, result.Count);
    }
}
