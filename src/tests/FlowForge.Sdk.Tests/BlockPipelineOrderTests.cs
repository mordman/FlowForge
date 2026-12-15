using System.Text.Json.Nodes;
using FlowForge.Sdk;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FlowForge.Sdk.Tests;

// Тесты M0: канонический порядок 10 middleware (§12, §16 «pipeline order»)
// и базовая item-семантика (§1.2). Расширяются на M1 (выражения ≥ 50, onError и т.д.).
public sealed class BlockPipelineOrderTests
{
    [Fact]
    public void Default_pipeline_registers_canonical_ten_layer_order()
    {
        var services = new ServiceCollection();
        services.AddDefaultBlockPipeline();

        var descriptor = services
            .Select(d => d.ImplementationInstance)
            .OfType<BlockPipelineDescriptor>()
            .Single();

        Assert.Equal(new[]
        {
            "CorrelationLoggingMiddleware",
            "MetricsTracingMiddleware",
            "AuditMiddleware",
            "PermissionMiddleware",
            "ValidationMiddleware",
            "IdempotencyCacheMiddleware",
            "TimeoutMiddleware",
            "ResilienceMiddleware",
            "EffectJournalOutboxMiddleware",
            "CheckpointMiddleware"
        }, descriptor.MiddlewareOrder);
    }

    private sealed class Stamp(string name, List<string> log) : IBlockMiddleware
    {
        public async Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
        {
            log.Add(name + ":in");
            var result = await next(ctx, ct);
            log.Add(name + ":out");
            return result;
        }
    }

    private sealed class EchoBlock : IBlock
    {
        public string TypeId => "TEST.Echo";
        public string Version => "1.0.0";
        public BlockSchema Schema => BlockSchema.FromJson(TypeId, """{"type":"object"}""");

        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct) =>
            Task.FromResult(BlockResult.Single(
                [new Item("it_1", new JsonObject(), null, new Lineage(ctx.RunId, null, null, [], 1))]));
    }

    [Fact]
    public async Task Pipeline_preserves_registration_order()
    {
        var log = new List<string>();
        var builder = new BlockPipelineBuilder();
        builder.Use(new Stamp("A", log)).Use(new Stamp("B", log));

        var pipeline = builder.Build(new EchoBlock());
        await pipeline(NewContext(), CancellationToken.None);

        Assert.Equal(new[] { "A:in", "B:in", "B:out", "A:out" }, log);
    }

    [Fact]
    public void WithJson_is_immutable_and_keeps_item_id()
    {
        var item = new Item("it_1", new JsonObject { ["price"] = 10 }, null,
            new Lineage("r_1", "read1", "it_0", [], 1));
        var updated = item.WithJson(j => j["total"] = 42);

        Assert.Single(item.Json);            // оригинал не изменён
        Assert.Equal(2, updated.Json.Count); // обогащённая копия
        Assert.Equal("it_1", updated.ItemId);
        Assert.Same(item.Lineage, updated.Lineage);
    }

    [Fact]
    public void ErrorItem_carries_code_message_blockId()
    {
        var result = BlockResult.ErrorItem("E_TEST", "fail", "b1");
        Assert.Equal("error", result.Outcome);

        var item = Assert.Single(result.Ports["error"]);
        Assert.Equal("E_TEST", item.Json["error"]!["code"]!.GetValue<string>());
        Assert.Equal("b1", item.Json["error"]!["blockId"]!.GetValue<string>());
    }

    private static BlockContext NewContext() => new(
        "r_test", "b_test", "t_test", "wf_test", "TEST.Echo",
        0, 1, Batch.Empty("batch_test"), new JsonObject(),
        vars: null!, credentials: null!, binary: null!, db: null!, http: null!,
        Ct: CancellationToken.None);
}
