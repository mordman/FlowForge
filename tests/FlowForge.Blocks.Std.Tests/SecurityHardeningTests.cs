using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Blocks.Std.Tests;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M5.2b — §13 security-escape: изоляция Roslyn-скрипта + allow-list меток §11.3.</summary>
public sealed class SecurityHardeningTests
{
    private static Task<BlockResult> RunScriptAsync(string script)
        => new CSharpScriptBlock().ExecuteAsync(TestBlocks.Ctx(new JsonObject
        { ["script"] = script }, items: [new Item(new JsonObject { ["a"] = 1 })]),
            CancellationToken.None);

    [Fact]
    public async Task CSharpScript_cannot_reach_platform_types()
    {
        // Скрипту видны только Globals (Json/Vars/Params/Index): платформенные
        // порты (Db/Binary/Credentials) и типы SDK недоступны компиляции
        await Assert.ThrowsAsync<Microsoft.CodeAnalysis.Scripting.CompilationErrorException>(
            () => RunScriptAsync(
                "return typeof(FlowForge.Blocks.BlockContext).FullName!;"));
        await Assert.ThrowsAsync<Microsoft.CodeAnalysis.Scripting.CompilationErrorException>(
            () => RunScriptAsync("return Globals.Db is null;"));
    }

    [Fact]
    public async Task CSharpScript_linq_and_json_available()
    {
        var result = await RunScriptAsync(
            "return Json is null ? \"нет\" : \"json+\" + new[] { 1, 2, 3 }.Sum().ToString();");
        Assert.Equal("json+6", (string?)result.Ports["main"].Single().Json["scriptResult"]!);
    }

    [Fact]
    public void Metrics_tags_follow_allow_list()
    {
        // §11.3: только низкокардинальные ключи; run.id/block.id/секреты в labels запрещены
        var ctx = TestBlocks.Ctx(new JsonObject(), items: [new Item(new JsonObject())]);
        var tags = ctx.Tags(BlockOutcome.Ok, "TimeoutException", "текучесть");

        var allowed = new HashSet<string>
        {
            "block.type", "workflow", "tenant", "attempt",
            "outcome", "retry.attempt", "reason", "exception",
        };
        foreach (var (key, value) in tags)
        {
            Assert.Contains(key, allowed);
            Assert.IsNotType<DBNull>(value);
        }
        var keys = tags.Select(t => t.Key).ToHashSet();
        Assert.DoesNotContain("run.id", keys);
        Assert.DoesNotContain("block.id", keys);
        Assert.Contains("outcome", keys);
        Assert.Contains("exception", keys);
        Assert.Contains("reason", keys);
    }
}
