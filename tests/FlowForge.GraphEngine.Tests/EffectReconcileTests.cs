using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.GraphEngine;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FlowForge.GraphEngine.Tests;

/// <summary>
/// B4-полный (аудит 2026-12-29): reconcile при resume по журналу эффектов. Узел, чей
/// сайд-эффект завершён (крэш «после эффекта, до сохранения RunState»), не
/// переисполняется: выходы восстанавливаются из outbox-payload записи журнала,
/// данные уезжают в буферы приёмников. Без reconcile узел Running переисполнялся —
/// дублирование сайд-эффекта.
/// </summary>
public sealed class EffectReconcileTests
{
    [Fact]
    public async Task Resume_reconciles_completed_effect_without_reexecution()
    {
        var once = new OnceBlock();
        var sink = new SinkBlock();
        var journal = new Journal();
        var harness = new Harness(journal, once, sink);
        var wf = Workflow("""
            { "nodes": [
                { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
                { "id": "once", "type": "TST.Once", "version": "1.0.0" },
                { "id": "sink", "type": "TST.Sink", "version": "1.0.0" } ],
              "edges": [ { "from": "start", "to": "once" }, { "from": "once", "to": "sink" } ] }
            """);
        await harness.Workflows.SaveAsync(wf);

        var runId = "run-reconcile";
        var state = await harness.Executor.ExecuteAsync(wf, new RunOptions(RunId: runId));
        Assert.Equal(RunStatus.Succeeded, state.Status);
        Assert.Equal(1, once.Executions);
        Assert.Single(sink.Seen);

        // имитация крэша «эффект есть — состояния нет»: журнал уже несёт completed+payload
        // (писал конвейер EffectJournalOutbox), а RunState не сохранился: узел Running,
        // выходов нет; приёмник не успел стартовать (Pending), буферы не дошли до диска.
        state.Status = RunStatus.Failed;
        state.SetNode("once", state.Node("once") with { Status = NodeStatus.Running, Outputs = [] });
        state.SetNode("sink", NodeRunState.PendingState("sink"));
        state.Buffers.Clear();
        sink.Seen.Clear();   // таймлайн крэша: приёмник ещё не исполнялся — увидит данные только через восстановленную диспетчеризацию

        var resumed = await harness.Executor.ResumeAsync(runId);

        Assert.Equal(RunStatus.Succeeded, resumed.Status);
        Assert.Equal(1, once.Executions);   // эффект НЕ переисполнен — инвариант B4
        Assert.Single(sink.Seen);           // данные дошли из восстановленных выходов
        Assert.Equal("effect-done", (string?)sink.Seen[0]["side"]);
        Assert.Equal(NodeStatus.Succeeded, resumed.Node("once").Status);
        Assert.NotEmpty(resumed.Node("once").Outputs);
        Assert.Contains(resumed.Events,
            e => e.Type == "node.reconciled" && e.NodeId == "once");
    }

    [Fact]
    public async Task Resume_without_completed_record_still_reexecutes_pending_node()
    {
        var once = new OnceBlock();
        var sink = new SinkBlock();
        var harness = new Harness(new Journal(), once, sink);
        var wf = Workflow("""
            { "nodes": [
                { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
                { "id": "once", "type": "TST.Once", "version": "1.0.0" },
                { "id": "sink", "type": "TST.Sink", "version": "1.0.0" } ],
              "edges": [ { "from": "start", "to": "once" }, { "from": "once", "to": "sink" } ] }
            """);
        await harness.Workflows.SaveAsync(wf);

        // «крэш до эффекта»: узел Running, в журнале НЕТ completed-записи — честное
        // переисполнение (эффекта не было — дубеля нет)
        var runId = "run-reconcile-2";
        var state = new RunState
        {
            RunId = runId,
            WorkflowId = wf.Id,
            WorkflowVersion = wf.Version,
            WorkflowName = wf.Metadata.Name,
            TenantId = "t",
            Status = RunStatus.Failed,
        };
        foreach (var nodeId in new[] { "start", "once", "sink" })
            state.SetNode(nodeId, NodeRunState.PendingState(nodeId));
        state.SetNode("once", NodeRunState.PendingState("once") with { Status = NodeStatus.Running });
        await harness.Store.SaveAsync(state);

        var resumed = await harness.Executor.ResumeAsync(runId);

        Assert.Equal(RunStatus.Succeeded, resumed.Status);
        Assert.Equal(1, once.Executions);   // исполнен ровно один раз — с нуля
        Assert.Single(sink.Seen);
    }

    private static WorkflowDefinition Workflow(string graphJson)
        => WorkflowDefinition.Parse(JsonNode.Parse($$"""
            { "schemaVersion": "1.0",
              "metadata": { "id": "wf-reconcile", "name": "Reconcile", "version": "1.0.0" },
              "graph": {{graphJson}} }
            """)!.AsObject());

    private sealed class Harness
    {
        public RunExecutor Executor { get; }
        public InMemoryRunStore Store { get; } = new();
        public InMemoryWorkflowRepository Workflows { get; } = new();

        public Harness(Journal journal, params IBlock[] blocks)
        {
            var services = new ServiceCollection();
            services.AddSingleton<ICredentialResolver>(new FileResolver());
            services.AddSingleton<IBinaryStore>(new EmptyStore());
            services.AddSingleton<IDbProviderFactory, ThrowingDb>();
            services.AddSingleton<FlowForge.Blocks.IHttpClientFactory>(new EmptyHttp());
            services.AddSingleton<IEffectJournal>(journal);
            services.AddBlockPipeline(p => p.UseDefaults());
            services.AddBlockPipelineDefaults();
            services.AddLogging();
            services.AddBlockRegistry();
            services.AddSingleton<IBlock>(new StartBlock());
            foreach (var block in blocks)
                services.AddSingleton<IBlock>(block);
            var provider = services.BuildServiceProvider();
            Executor = new RunExecutor(
                provider.GetRequiredService<BlockRegistry>(),
                provider.GetRequiredService<BlockPipeline>(),
                provider,
                Store,
                new NullCheckpoints(),
                Workflows);
        }
    }

    private sealed class OnceBlock : IBlock
    {
        public int Executions { get; private set; }
        public string TypeId => "TST.Once";
        public string Version => "1.0.0";
        public BlockSchema Schema => new(TypeId, Version, []);

        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        {
            Executions++;
            return Task.FromResult(BlockResult.Ok(
                new Item(new JsonObject { ["side"] = "effect-done" })));
        }
    }

    private sealed class SinkBlock : IBlock
    {
        public List<JsonObject> Seen { get; } = [];
        public string TypeId => "TST.Sink";
        public string Version => "1.0.0";
        public BlockSchema Schema => new(TypeId, Version, []);

        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        {
            Seen.AddRange(ctx.Input.Items.Select(i => i.Json.DeepClone().AsObject()));
            return Task.FromResult(new BlockResult(
                new Dictionary<string, List<Item>> { ["main"] = [.. ctx.Input.Items] }));
        }
    }

    /// <summary>InMemory-журнал эффектов с outbox-payload (как DbEffectJournal в persist).</summary>
    private sealed class Journal : IEffectJournal
    {
        private readonly List<EffectRecord> _records = [];
        private readonly object _gate = new();

        public Task<string> WriteIntentAsync(EffectIntent intent, CancellationToken ct)
        {
            var id = Guid.NewGuid().ToString("N");
            lock (_gate)
                _records.Add(new EffectRecord(id, intent.RunId, intent.BlockId, intent.BlockType,
                    intent.IdempotencyKey, "pending", null, null, DateTimeOffset.UtcNow, null));
            return Task.FromResult(id);
        }

        public Task CompleteAsync(string intentId, string externalId, CancellationToken ct)
            => CompleteWithResultAsync(intentId, externalId, "{\"ports\":{}}", ct);

        public Task CompleteWithResultAsync(
            string intentId, string? externalId, string resultJson, CancellationToken ct)
        {
            lock (_gate)
            {
                var idx = _records.FindIndex(r => r.Id == intentId);
                if (idx >= 0)
                    _records[idx] = _records[idx] with
                    {
                        Status = "completed",
                        ExternalId = externalId,
                        ResultJson = resultJson,
                        CompletedAt = DateTimeOffset.UtcNow,
                    };
            }
            return Task.CompletedTask;
        }

        public Task FailAsync(string intentId, string errorCode, CancellationToken ct)
        {
            lock (_gate)
            {
                var idx = _records.FindIndex(r => r.Id == intentId);
                if (idx >= 0)
                    _records[idx] = _records[idx] with
                    {
                        Status = "failed",
                        CompletedAt = DateTimeOffset.UtcNow,
                    };
            }
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<EffectRecord>> GetByRunAsync(string runId, CancellationToken ct)
        {
            lock (_gate)
                return Task.FromResult<IReadOnlyList<EffectRecord>>(
                    [.. _records.Where(r => r.RunId == runId)]);
        }
    }

    private sealed class FileResolver : ICredentialResolver
    {
        public Task<ResolvedCredential> ResolveAsync(string reference, CancellationToken ct)
            => Task.FromResult(new ResolvedCredential(
                reference, "httpBasic", new Dictionary<string, string>()));
    }

    private sealed class EmptyStore : IBinaryStore
    {
        public Task<string> PutAsync(Stream content, string? name, CancellationToken ct)
            => Task.FromResult("bin-ref");
        public Task<Stream> GetAsync(string reference, CancellationToken ct)
            => Task.FromResult<Stream>(new MemoryStream());
        public Task DeleteAsync(string reference, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class EmptyHttp : FlowForge.Blocks.IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException();
    }

    private sealed class ThrowingDb : IDbProviderFactory
    {
        public System.Data.Common.DbConnection Create(string provider, string connectionString)
            => throw new InvalidOperationException();
    }

    private sealed class NullCheckpoints : ICheckpointStore
    {
        public Task SaveAsync(BlockCheckpoint checkpoint, CancellationToken ct) => Task.CompletedTask;
    }
}
