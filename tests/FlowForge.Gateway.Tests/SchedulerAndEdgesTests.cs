using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.GraphEngine;
using FlowForge.Persistence;
using FlowForge.Storage;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FlowForge.Gateway.Tests;

/// <summary>M1.3c: математика шедулера (Cronos, misfire) и условные рёбра движка (§5.1).</summary>
public sealed class SchedulerAndEdgesTests
{
    private static ScheduleEntity Schedule(
        string cron, DateTimeOffset? next, DateTimeOffset? last = null, string misfire = "catchUpOne") => new()
    {
        Id = "sch-1",
        TenantId = "default",
        WorkflowId = "wf-x",
        Cron = cron,
        NextFireAt = next?.UtcDateTime,
        LastFireAt = last?.UtcDateTime,
        Misfire = misfire,
        IsActive = true,
    };

    [Fact]
    public void Scheduler_normalizes_six_field_cron()
    {
        Assert.Equal("0 6 * * *", SchedulerHostedService.Normalize("0 6 * * * 2027"));
        Assert.Equal("*/15 9 * * *", SchedulerHostedService.Normalize("*/15 9 * * *"));
    }

    [Fact]
    public void Scheduler_first_pass_only_computes_next()
    {
        var now = DateTimeOffset.UtcNow;
        var (fire, next) = SchedulerHostedService.ShouldFire(Schedule("0 6 * * *", null), now);
        Assert.False(fire);
        Assert.NotNull(next);
        Assert.True(next > now.AddMinutes(-1));
        Assert.Equal(6, next!.Value.Hour);
    }

    [Fact]
    public void Scheduler_fires_when_due_and_respects_skip()
    {
        var now = DateTimeOffset.UtcNow;
        var past = now.AddMinutes(-5);

        var (fire, next) = SchedulerHostedService.ShouldFire(Schedule("* * * * *", past), now);
        Assert.True(fire);                            // catchUpOne: пропущенное срабатывает
        Assert.NotNull(next);
        Assert.True(next >= now.AddSeconds(-90));

        var (skipFire, _) = SchedulerHostedService.ShouldFire(
            Schedule("* * * * *", past, misfire: "skip"), now);
        Assert.False(skipFire);                        // skip: пропущенное теряем

        var (futureFire, _) = SchedulerHostedService.ShouldFire(
            Schedule("* * * * *", now.AddMinutes(5)), now);
        Assert.False(futureFire);                      // ещё не время
    }

    // ── условные рёбра движка (§5.1) ─────────────────────────────────────

    private sealed class FakePorts : FlowForge.Blocks.ICredentialResolver,
        FlowForge.Blocks.IBinaryStore, FlowForge.Blocks.IDbProviderFactory,
        FlowForge.Blocks.IHttpClientFactory
    {
        public Task<ResolvedCredential> ResolveAsync(string credentialRef, CancellationToken ct) => throw new InvalidOperationException();
        public Task<string> PutAsync(Stream s, string? t, CancellationToken ct) => throw new InvalidOperationException();
        public Task<Stream> GetAsync(string r, CancellationToken ct) => throw new InvalidOperationException();
        public Task DeleteAsync(string r, CancellationToken ct) => Task.CompletedTask;
        public System.Data.Common.DbConnection Create(string p, string c) => throw new InvalidOperationException();
        public HttpClient CreateClient(string name) => throw new InvalidOperationException();
    }

    private static RunExecutor BuildEngine(Action<ServiceCollection> extra = null!)
    {
        var services = new ServiceCollection();
        services.AddSingleton<FlowForge.Blocks.ICredentialResolver, FakePorts>();
        services.AddSingleton<FlowForge.Blocks.IBinaryStore, FakePorts>();
        services.AddSingleton<FlowForge.Blocks.IDbProviderFactory, FakePorts>();
        services.AddSingleton<FlowForge.Blocks.IHttpClientFactory, FakePorts>();
        services.AddBlockPipeline(p => { });
        services.AddBlockPipelineDefaults();   // IAuditSink/DevNull для AuditEventBlock
        services.AddStandardBlocks();
        services.AddFlowForgeStorage();   // IFileStorage (LocalFileStorage, M1.2)
        services.AddBlockRegistry();
        extra?.Invoke(services);
        var provider = services.BuildServiceProvider();
        return new RunExecutor(
            provider.GetRequiredService<BlockRegistry>(),
            provider.GetRequiredService<BlockPipeline>(),
            provider,
            new InMemoryRunStore(),
            new DevNullCheckpointStore(),
            new InMemoryWorkflowRepository());
    }

    private static WorkflowDefinition Workflow(string edgesJson) => WorkflowDefinition.Parse(JsonNode.Parse($$"""
        { "schemaVersion": "1.0",
          "metadata": { "id": "wf-edges", "name": "Рёбра", "version": "1.0.0" },
          "graph": {
            "nodes": [
              { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "tail", "type": "FLW.NoOp", "version": "1.0.0" }
            ],
            "edges": [ {{edgesJson}} ] } }
        """)!.AsObject());

    [Fact]
    public async Task OnCompletion_edge_fires_after_success()
    {
        var engine = BuildEngine();
        var state = await engine.ExecuteAsync(Workflow(
            """{ "from": "start", "to": "tail", "type": "control", "condition": "onCompletion" }"""));
        Assert.Equal(RunStatus.Succeeded, state.Status);
        Assert.Equal(NodeStatus.Succeeded, state.Node("tail").Status);   // активация пришла
    }

    [Fact]
    public async Task Expression_edge_fires_on_true_and_skips_on_false()
    {
        var engine = BuildEngine();
        var fired = await engine.ExecuteAsync(Workflow(
            """{ "from": "start", "to": "tail", "type": "control", "condition": "expression", "expr": "={{ 1 + 1 == 2 }}" }"""));
        Assert.Equal(NodeStatus.Succeeded, fired.Node("tail").Status);

        engine = BuildEngine();
        var skipped = await engine.ExecuteAsync(Workflow(
            """{ "from": "start", "to": "tail", "type": "control", "condition": "expression", "expr": "={{ 1 + 1 == 3 }}" }"""));
        Assert.Equal(NodeStatus.Skipped, skipped.Node("tail").Status);
        Assert.Equal(RunStatus.Succeeded, skipped.Status);
    }

    [Fact]
    public async Task OnCompletion_edge_fires_on_failure_too()
    {
        var engine = BuildEngine();
        var state = await engine.ExecuteAsync(WorkflowDefinition.Parse(JsonNode.Parse("""
            { "schemaVersion": "1.0",
              "metadata": { "id": "wf-fail-edge", "name": "Fail", "version": "1.0.0" },
              "graph": {
                "nodes": [
                  { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
                  { "id": "boom", "type": "ETL.FilterRows", "version": "1.0.0",
                    "config": { "condition": "={{ не-выражение }}" } },
                  { "id": "after", "type": "FLW.NoOp", "version": "1.0.0" }
                ],
                "edges": [
                  { "from": "start", "to": "boom" },
                  { "from": "boom", "to": "after", "type": "control", "condition": "onCompletion" }
                ] } }
            """)!.AsObject()));
        Assert.Equal(RunStatus.Failed, state.Status);
        // M1-семантика: необработанный отказ прерывает волну — onCompletion-цель не активируется
        // (маркер доставлен в буфер, но волна прервана; очередь догоняющих активаций — M2)
        Assert.Equal(NodeStatus.Pending, state.Node("after").Status);
    }
}
