using System.Text.Json.Nodes;
using FlowForge.Blocks;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FlowForge.Core.Tests;

/// <summary>
/// §12: конвейер из 10 middleware в заданном порядке — инвариант платформы (§18.6).
/// Полный прогон конвейера с реальными зависимостями — тестами M1 (§16).
/// </summary>
public sealed class PipelineOrderTests
{
    [Fact]
    public void Default_pipeline_matches_canonical_order_of_10()
    {
        var services = new ServiceCollection()
            .AddBlockPipeline(p => p.UseDefaults());
        using var provider = services.BuildServiceProvider();

        var pipeline = provider.GetRequiredService<BlockPipeline>();

        Assert.Equal(
            BlockPipelineOrder.CanonicalNames,
            pipeline.MiddlewareNames);
    }

    [Fact]
    public void Canonical_order_is_exactly_ten_stages()
        => Assert.Equal(10, BlockPipelineOrder.CanonicalNames.Length);

    [Fact]
    public async Task Pipeline_reaches_block_business_logic()
    {
        var services = new ServiceCollection()
            .AddBlockPipeline(p => p.UseDefaults())
            .AddBlockPipelineDefaults()
            .AddLogging();
        using var provider = services.BuildServiceProvider();

        var pipeline = provider.GetRequiredService<BlockPipeline>();
        var result = await pipeline.ExecuteAsync(
            provider, new EchoBlock(), TestContexts.Simple("run-1", "echo1"),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Single(result.EffectivePorts["main"]);
    }
}

/// <summary>Тестовый блок: без внешних зависимостей, порождает один item.</summary>
public sealed class EchoBlock : IBlock
{
    public string TypeId => "TEST.Echo";
    public string Version => "1.0.0";
    public BlockSchema Schema => new(TypeId, Version, []);

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => Task.FromResult(BlockResult.Ok(
            new Item(new JsonObject { ["echo"] = ctx.RunId })));
}

internal static class TestContexts
{
    public static BlockContext Simple(string runId, string blockId) => new(
        RunId: runId,
        BlockId: blockId,
        TenantId: "t-test",
        Input: new Batch([new Item(new JsonObject())]),
        Config: [],
        Vars: new VariableScope(),
        Credentials: new NullCredentialResolver(),
        Binary: new NullBinaryStore(),
        Db: new NullDbProviderFactory(),
        Http: new NullHttpClientFactory(),
        Ct: CancellationToken.None,
        BlockType: "TEST.Echo",
        WorkflowId: "wf-test");

    private sealed class NullCredentialResolver : ICredentialResolver
    {
        public Task<ResolvedCredential> ResolveAsync(string credentialRef, CancellationToken ct)
            => throw new InvalidOperationException("no credentials in unit tests");
    }

    private sealed class NullBinaryStore : IBinaryStore
    {
        public Task<string> PutAsync(Stream stream, string? contentType, CancellationToken ct)
            => throw new InvalidOperationException("no binary in unit tests");
        public Task<Stream> GetAsync(string reference, CancellationToken ct)
            => throw new InvalidOperationException("no binary in unit tests");
        public Task DeleteAsync(string reference, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class NullDbProviderFactory : IDbProviderFactory
    {
        public System.Data.Common.DbConnection Create(string provider, string connectionString)
            => throw new InvalidOperationException("no db in unit tests");
    }

    private sealed class NullHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
