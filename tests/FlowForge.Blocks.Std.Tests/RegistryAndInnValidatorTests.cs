using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Storage;
using FlowForge.Blocks.Std;
using FlowForge.Examples;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>Runtime-реестр блоков + пример кастомного блока InnValidator (§5.2).</summary>
public sealed class RegistryAndInnValidatorTests
{
    [Fact]
    public async Task Registry_lists_all_standard_blocks_plus_custom()
    {
        var services = new ServiceCollection()
            .AddBlockPipelineDefaults()   // IAuditSink/DevNull для AuditEventBlock
            .AddStandardBlocks()
            .AddFlowForgeStorage()
            .AddBlock<InnValidatorBlock>();
        using var provider = services.BuildServiceProvider();

        var registry = provider.GetRequiredService<BlockRegistry>();

        Assert.Equal(148, registry.List().Count);   // 136 + HW 10 (M4.1) + SCR.Python/RunProcess (M4.3)

        // артефакт runtime-состава (генерация FF_GEN_RUNTIME=1): CI сверяет L2-множество реестра
        if (Environment.GetEnvironmentVariable("FF_GEN_RUNTIME") == "1")
        {
            var root = Directory.GetCurrentDirectory()
                .Split("tests" + Path.DirectorySeparatorChar)[0];
            var artifact = new JsonObject
            {
                ["count"] = registry.List().Count,
                ["types"] = new JsonArray(
                    [.. registry.List().Select(b => (System.Text.Json.Nodes.JsonNode?)b.TypeId)]),
            };
            await File.WriteAllTextAsync(
                Path.Combine(root, "artifacts/runtime-blocks.json"),
                artifact.ToJsonString());
        }
        Assert.True(registry.Exists("ETL.ReadCsv"));
        Assert.True(registry.Exists("FLW.Merge"));
        Assert.True(registry.Exists("FS.ReadFile"));
        Assert.True(registry.Exists("ZIP.ExtractZip"));
        Assert.True(registry.Exists("NET.HttpRequest"));
        Assert.True(registry.Exists("DB.Upsert"));
        Assert.True(registry.Exists("FLW.ForEach"));
        Assert.True(registry.Exists("FLW.Retry"));
        Assert.True(registry.Exists("HW.PrintFile"));   // M4.1
        Assert.True(registry.Exists("HW.SmartCard"));
        Assert.True(registry.Exists("TIM.CronTrigger"));
        Assert.True(registry.Exists("OPS.AuditEvent"));
        Assert.True(registry.Exists("SCR.JavaScript"));
        Assert.True(registry.Exists("CUSTOM.InnValidator"));
        Assert.IsType<ReadCsvBlock>(registry.Resolve("ETL.ReadCsv"));
    }

    [Fact]
    public void Registry_unknown_block_throws()
    {
        var services = new ServiceCollection().AddBlockPipelineDefaults().AddStandardBlocks().AddFlowForgeStorage();
        using var provider = services.BuildServiceProvider();

        var registry = provider.GetRequiredService<BlockRegistry>();
        Assert.Throws<KeyNotFoundException>(() => registry.Resolve("ETL.Nope"));
    }

    [Fact]
    public void Registry_descriptor_carries_category_and_schema()
    {
        var services = new ServiceCollection().AddBlockPipelineDefaults().AddStandardBlocks().AddFlowForgeStorage();
        using var provider = services.BuildServiceProvider();

        var registry = provider.GetRequiredService<BlockRegistry>();
        var descriptor = registry.List().Single(d => d.TypeId == "ETL.ReadCsv");

        Assert.Equal("ETL", descriptor.Category);
        Assert.Equal("ReadCsv (CSV → items)", descriptor.DisplayName);
        Assert.Equal("object", descriptor.Schema["type"]!.ToString());
    }

    [Fact]
    public async Task InnValidator_routes_valid_and_invalid()
    {
        var block = new InnValidatorBlock();
        var config = TestBlocks.Json("""{ "field": "inn" }""");
        var items = TestBlocks.Items(
            """{ "inn": "7816335188" }""",     // контрольная цифра корректна (10)
            """{ "inn": "781633518930" }""",   // корректен (12)
            """{ "inn": "7816335189" }""",      // неверная контрольная (10)
            """{ "inn": "ABC" }""",             // не цифры
            """{ "inn": "123" }""");            // неверная длина

        var result = await block.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var valid = TestBlocks.Output(result, "valid");
        var invalid = TestBlocks.Output(result, "invalid");
        Assert.Equal(2, valid.Count);
        Assert.Equal(3, invalid.Count);
        Assert.True((bool)valid[0].Json["innValid"]!);
    }

    [Fact]
    public void InnValidator_schema_loads_from_embedded_resource()
    {
        var block = new InnValidatorBlock();
        Assert.Equal("CUSTOM.InnValidator", block.Schema.TypeId);
        var field = block.Schema.Json["properties"]!.AsObject()["field"]!.AsObject();
        Assert.Equal("string", field["type"]!.ToString());
    }
}
