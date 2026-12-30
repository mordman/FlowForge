using System.Text.Json.Nodes;
using FlowForge.Blocks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FlowForge.Core.Tests;

/// <summary>
/// S6 (аудит 2026-12-29): JsonSchemaBlockValidator — валидация конфига блока против
/// JSON-Schema из реестра. Режимы: enforce (блокирует) и log (дефолт, только фиксация).
/// </summary>
public sealed class JsonSchemaBlockValidatorTests
{
    /// <summary>Парсер тестовых JSON-литералов: без null-forgiving (as ?? throw) — чистый C#.</summary>
    private static JsonObject J(string json)
        => JsonNode.Parse(json) as JsonObject ?? throw new InvalidOperationException("bad test json");

    private static readonly JsonObject FakeSchema = J("""
        {
          "type": "object",
          "required": ["url", "retries"],
          "properties": {
            "url": { "type": "string" },
            "retries": { "type": "integer", "minimum": 0, "maximum": 10 },
            "method": { "type": "string", "enum": ["GET", "POST"] },
            "tags": { "type": "array", "minItems": 1, "items": { "type": "string" } },
            "timeoutMs": { "type": ["integer", "null"] }
          },
          "additionalProperties": false
        }
        """);

    /// <summary>Блок со схемой FakeSchema — только для тестов валидатора.</summary>
    private sealed class FakeBlock : IBlock
    {
        public string TypeId => "TST.Fake";
        public string Version => "1.0.0";
        public BlockSchema Schema => new(TypeId, Version, FakeSchema.DeepClone().AsObject());
        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
            => throw new NotSupportedException("блок не исполняется в тестах валидатора");
    }

    private static JsonSchemaBlockValidator Validator(bool enforce)
        => new(new BlockRegistry([new FakeBlock()]), NullLogger<JsonSchemaBlockValidator>.Instance,
            enforce: enforce);

    private static BlockContext Ctx(JsonObject config)
        => TestContexts.Simple("run-v", "node-v") with { Config = config, BlockType = "TST.Fake" };

    [Fact]
    public async Task Valid_config_passes_in_enforce_mode()
    {
        var outcome = await Validator(enforce: true).ValidateAsync(Ctx(J("""
            { "url": "https://example.org", "retries": 3, "method": "POST", "tags": ["a"] }
            """)), CancellationToken.None);
        Assert.True(outcome.Valid);
        Assert.Empty(outcome.Errors);
    }

    [Fact]
    public async Task Missing_required_field_is_reported()
    {
        var outcome = await Validator(enforce: true).ValidateAsync(Ctx(J("""
            { "url": "https://example.org" }
            """)), CancellationToken.None);
        Assert.False(outcome.Valid);
        Assert.Contains(outcome.Errors, e => e.Contains("retries"));
    }

    [Fact]
    public async Task Wrong_type_is_reported()
    {
        var outcome = await Validator(enforce: true).ValidateAsync(Ctx(J("""
            { "url": "https://example.org", "retries": "3" }
            """)), CancellationToken.None);
        Assert.False(outcome.Valid);
        Assert.Contains(outcome.Errors, e => e.Contains("retries"));
    }

    [Fact]
    public async Task Enum_mismatch_is_reported()
    {
        var outcome = await Validator(enforce: true).ValidateAsync(Ctx(J("""
            { "url": "https://example.org", "retries": 1, "method": "PATCH" }
            """)), CancellationToken.None);
        Assert.False(outcome.Valid);
        Assert.Contains(outcome.Errors, e => e.Contains("enum"));
    }

    [Fact]
    public async Task Bounds_and_items_are_reported()
    {
        var outcome = await Validator(enforce: true).ValidateAsync(Ctx(J("""
            { "url": "https://example.org", "retries": 11, "tags": [] }
            """)), CancellationToken.None);
        Assert.False(outcome.Valid);
        Assert.Contains(outcome.Errors, e => e.Contains("maximum"));
        Assert.Contains(outcome.Errors, e => e.Contains("minItems"));
    }

    [Fact]
    public async Task Additional_properties_false_flags_unknown_fields()
    {
        var outcome = await Validator(enforce: true).ValidateAsync(Ctx(J("""
            { "url": "https://example.org", "retries": 1, "nope": 42 }
            """)), CancellationToken.None);
        Assert.False(outcome.Valid);
        Assert.Contains(outcome.Errors, e => e.Contains("nope"));
    }

    [Fact]
    public async Task Log_mode_does_not_block_the_run()
    {
        var outcome = await Validator(enforce: false).ValidateAsync(Ctx(J("""
            { "url": "https://example.org" }
            """)), CancellationToken.None);
        Assert.True(outcome.Valid);   // расхождение зафиксировано в лог, запуск не блокирован
    }

    [Fact]
    public async Task Unknown_block_type_passes_through()
    {
        var ctx = TestContexts.Simple("run-v", "node-v") with { Config = [], BlockType = "TST.Unheard" };
        var outcome = await Validator(enforce: true).ValidateAsync(ctx, CancellationToken.None);
        Assert.True(outcome.Valid);   // AlwaysValid-семантика: Resolve даст явную ошибку исполнения
    }

    [Fact]
    public async Task Multi_type_field_accepts_null()
    {
        var outcome = await Validator(enforce: true).ValidateAsync(Ctx(J("""
            { "url": "https://example.org", "retries": 2, "timeoutMs": null }
            """)), CancellationToken.None);
        Assert.True(outcome.Valid);
        Assert.Empty(outcome.Errors);
    }
}
