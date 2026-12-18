using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FlowForge.GraphEngine.Tests;

/// <summary>M5.2c — §9 сага-откат: __compensations исполняются движком при Failed.</summary>
public sealed class SagaCompensationTests
{
    /// <summary>Пишет имя в общий журнал при исполнении (проверка порядка отката).</summary>
    private sealed class ProbeBlock : IBlock
    {
        private readonly List<string> _calls;
        public ProbeBlock(List<string> calls) => _calls = calls;
        public string TypeId => "TST.Probe";
        public string Version => "1.0.0";
        public BlockSchema Schema => new(TypeId, Version, []);
        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        {
            // имя из входного item (params компенсации) или конфига узла
            _calls.Add(ctx.Input.Items.FirstOrDefault()?.Json["name"]?.GetValue<string>()
                ?? ctx.Config.Get<string>("name") ?? "?");
            return Task.FromResult(new BlockResult(
                new Dictionary<string, List<Item>> { ["main"] = [new(new JsonObject())] }));
        }
    }

    private sealed class FailBlock : IBlock
    {
        public string TypeId => "TST.Fail";
        public string Version => "1.0.0";
        public BlockSchema Schema => new(TypeId, Version, []);
        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
            => throw new InvalidOperationException(ctx.Config.Get<string>("message") ?? "отказ");
    }

    private sealed class SagaHarness
    {
        public RunExecutor Executor { get; }
        public InMemoryWorkflowRepository Workflows { get; } = new();
        public List<string> Calls { get; } = [];

        public SagaHarness(bool cleanupFails = false)
        {
            var probe = new ProbeBlock(Calls);
            var services = new ServiceCollection();
            RunExecutorTests.EngineHarness.EngineHarnessDefaults(services);
            services.AddBlockPipeline(p => { });
            services.AddBlockRegistry();
            foreach (var block in new IBlock[] { probe, new FailBlock(),
                     new CompensateBlock(), new StartBlock() })
                services.AddSingleton<IBlock>(block);
            var provider = services.BuildServiceProvider();
            Executor = new RunExecutor(
                provider.GetRequiredService<BlockRegistry>(),
                provider.GetRequiredService<BlockPipeline>(),
                provider, new InMemoryRunStore(), new RunExecutorTests.CaptureCheckpointStore(), Workflows);

            // компенсирующие суб-сценарии: probe (имя) или отказ
            var ok = Workflow(Nodes(
                """
                [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
                  { "id": "p", "type": "TST.Probe", "version": "1.0.0", "config": { "name": "%NAME%" } } ]
                """,
                """[ { "from": "start", "to": "p" } ]"""), "wf-cleanup-ok");
            var failing = Workflow(Nodes(
                """
                [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
                  { "id": "f", "type": "TST.Fail", "version": "1.0.0", "config": { "message": "компенсация упала" } } ]
                """,
                """[ { "from": "start", "to": "f" } ]"""), "wf-cleanup-fail");
            Workflows.SaveAsync(ok).GetAwaiter().GetResult();
            Workflows.SaveAsync(failing).GetAwaiter().GetResult();
            _ = cleanupFails; // выбор сценария — в самих тестах через subWorkflowId
        }
    }

    [Fact]
    public async Task Failed_run_compensates_in_reverse_order()
    {
        var harness = new SagaHarness();
        var outer = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "c1", "type": "FLW.Compensate", "version": "1.0.0",
                "config": { "subWorkflowId": "wf-cleanup-ok", "params": { "name": "первый" } } },
              { "id": "c2", "type": "FLW.Compensate", "version": "1.0.0",
                "config": { "subWorkflowId": "wf-cleanup-ok", "params": { "name": "второй" } } },
              { "id": "boom", "type": "TST.Fail", "version": "1.0.0", "config": { "message": "исходный отказ" } } ]
            """,
            """
            [ { "from": "start", "to": "c1" }, { "from": "c1", "to": "c2" }, { "from": "c2", "to": "boom" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(outer);

        Assert.Equal(RunStatus.Failed, state.Status);
        Assert.Equal("исходный отказ", state.Error);
        Assert.Equal(2, harness.Calls.Count);
        Assert.Equal(["второй", "первый"], harness.Calls);      // обратный порядок §9
        Assert.Equal(2, state.Events.Count(e => e.Type == "run.compensated"));
    }

    [Fact]
    public async Task Succeeded_run_does_not_compensate()
    {
        var harness = new SagaHarness();
        var outer = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "c1", "type": "FLW.Compensate", "version": "1.0.0",
                "config": { "subWorkflowId": "wf-cleanup-ok", "params": { "name": "x" } } },
              { "id": "p", "type": "TST.Probe", "version": "1.0.0", "config": { "name": "main" } } ]
            """,
            """
            [ { "from": "start", "to": "c1" }, { "from": "c1", "to": "p" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(outer);

        Assert.Equal(RunStatus.Succeeded, state.Status);
        Assert.Single(harness.Calls);                              // только узел main-пути
        Assert.DoesNotContain(harness.Calls, c => c is "первый" or "второй");
        Assert.DoesNotContain(state.Events, e => e.Type == "run.compensating");
    }

    [Fact]
    public async Task Compensation_failure_does_not_mask_original_error()
    {
        var harness = new SagaHarness();
        var outer = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "c1", "type": "FLW.Compensate", "version": "1.0.0",
                "config": { "subWorkflowId": "wf-cleanup-fail" } },
              { "id": "c2", "type": "FLW.Compensate", "version": "1.0.0",
                "config": { "subWorkflowId": "wf-cleanup-ok", "params": { "name": "ok" } } },
              { "id": "boom", "type": "TST.Fail", "version": "1.0.0", "config": { "message": "исходный отказ" } } ]
            """,
            """
            [ { "from": "start", "to": "c1" }, { "from": "c1", "to": "c2" }, { "from": "c2", "to": "boom" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(outer);

        Assert.Equal(RunStatus.Failed, state.Status);
        Assert.Equal("исходный отказ", state.Error);           // причина отказа не замещена
        Assert.Contains(state.Events, e => e.Type == "run.compensation_failed");
        Assert.Contains(harness.Calls, c => c == "ok");         // откат продолжился после сбоя
    }

    [Fact]
    public async Task Missing_compensation_workflow_is_reported()
    {
        var harness = new SagaHarness();
        var outer = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "c1", "type": "FLW.Compensate", "version": "1.0.0",
                "config": { "subWorkflowId": "wf-missing" } },
              { "id": "boom", "type": "TST.Fail", "version": "1.0.0", "config": { "message": "исходный отказ" } } ]
            """,
            """
            [ { "from": "start", "to": "c1" }, { "from": "c1", "to": "boom" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(outer);

        Assert.Equal(RunStatus.Failed, state.Status);
        var entry = Assert.Single(state.Events, e => e.Type == "run.compensation_failed");
        Assert.Contains("не найден", entry.Message);
    }

    private static WorkflowDefinition Workflow(string graphJson, string? workflowId = null)
        => WorkflowDefinition.Parse(JsonNode.Parse($$"""
            {
              "schemaVersion": "1.0",
              "metadata": { "id": "{{workflowId ?? "wf-test"}}", "name": "Тест", "version": "1.0.0" },
              "vars": [],
              "graph": {{graphJson}}
            }
            """)!.AsObject());

    private static string Nodes(string nodesJson, string edgesJson)
        => $$"""{ "nodes": {{nodesJson}}, "edges": {{edgesJson}} }""";
}
