using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Expressions;
using FlowForge.GraphEngine;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FlowForge.GraphEngine.Tests;

/// <summary>
/// Движок графа M1.3a (§5.1, §8, §9): планирование, ветвление, item-семантика,
/// контейнеры, чекпойнты, cancel/pause/resume, chaos resume без дублей эффектов.
/// </summary>
public sealed class RunExecutorTests
{
    // ── тестовые блоки ──────────────────────────────────────────────────────
    private sealed class GenBlock : IBlock
    {
        public int Invocations { get; private set; }
        public string TypeId => "TST.Gen";
        public string Version => "1.0.0";
        public BlockSchema Schema => new(TypeId, Version, []);

        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        {
            Invocations++;
            var count = ctx.Config.Get<int?>("count") ?? 1;
            var items = new List<Item>();
            for (var i = 0; i < count; i++)
                items.Add(new Item(new JsonObject { ["n"] = i }));
            return Task.FromResult(new BlockResult(
                new Dictionary<string, List<Item>> { ["main"] = items }));
        }
    }

    private sealed class TransformBlock : IBlock
    {
        public string TypeId => "TST.Transform";
        public string Version => "1.0.0";
        public BlockSchema Schema => new(TypeId, Version, []);

        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        {
            var add = ctx.Config.Get<int?>("add") ?? 0;
            var items = ctx.Input.Items
                .Select(i => new Item(new JsonObject { ["v"] = (int)i.Json["n"]! + add }))
                .ToList();
            return Task.FromResult(new BlockResult(
                new Dictionary<string, List<Item>> { ["main"] = items }));
        }
    }

    private sealed class EchoBlock : IBlock
    {
        private static readonly ExpressionEngine Engine = new();
        public List<JsonObject> Outputs { get; } = [];
        public string TypeId => "TST.Echo";
        public string Version => "1.0.0";
        public BlockSchema Schema => new(TypeId, Version, []);

        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        {
            var items = new List<Item>();
            foreach (var item in ctx.Input.Items)
            {
                var ectx = new ExpressionContext
                {
                    Json = item.Json,
                    Items = [.. ctx.Input.Items.Select(i => i.Json)],
                    NodeOutputs = ctx.EffectiveNodeOutputs,
                    Params = ctx.EffectiveParams,
                    Vars = ctx.Vars.Snapshot().ToDictionary(kv => kv.Key, kv => kv.Value.Value),
                    RunId = ctx.RunId,
                    WorkflowId = ctx.WorkflowId,
                    NodeId = ctx.BlockId,
                };
                var result = ctx.Config.Get<string>("expr") is { } expr
                    ? Engine.Interpolate(expr, ectx)
                    : "no-expr";
                var json = new JsonObject
                {
                    ["in"] = item.Json.DeepClone(),
                    ["out"] = result,
                    ["tenant"] = ctx.TenantId,
                    ["attempt"] = ctx.Attempt,
                };
                items.Add(new Item(json));
                lock (Outputs)
                {
                    Outputs.Add(json);
                }
            }

            return Task.FromResult(new BlockResult(
                new Dictionary<string, List<Item>> { ["main"] = items }));
        }
    }

    /// <summary>Падает, пока число вызовов ≤ failFirstN (chaos resume, FLW.Retry).</summary>
    private sealed class FlakyBlock : IBlock
    {
        public int Calls { get; private set; }
        public string TypeId => "TST.Flaky";
        public string Version => "1.0.0";
        public BlockSchema Schema => new(TypeId, Version, []);

        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        {
            Calls++;
            var failFirstN = ctx.Config.Get<int?>("failFirstN") ?? 0;
            if (Calls <= failFirstN)
                throw new InvalidOperationException($"сбой по плану (вызов {Calls})");

            var failOnN = ctx.Config.Get<int?>("failOnN");
            if (failOnN is not null && ctx.Input.Items.Count == 1
                && (int)ctx.Input.Items[0].Json["n"]! == failOnN)
                throw new InvalidOperationException($"сбой item n={failOnN}");

            return Task.FromResult(new BlockResult(
                new Dictionary<string, List<Item>> { ["main"] = [.. ctx.Input.Items] }));
        }
    }

    /// <summary>Сайд-эффект для chaos-теста: журнал вызовов (каждый — ровно один раз).</summary>
    private sealed class SideEffectBlock : IBlock
    {
        public List<string> Effects { get; } = [];
        public string TypeId => "TST.SideEffect";
        public string Version => "1.0.0";
        public BlockSchema Schema => new(TypeId, Version, []);

        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        {
            var name = ctx.Config.Get<string>("name") ?? "fx";
            lock (Effects)
            {
                foreach (var item in ctx.Input.Items)
                    Effects.Add($"{name}:{item.Json["n"] ?? item.Json["__error"]?["code"]}");
            }

            return Task.FromResult(new BlockResult(
                new Dictionary<string, List<Item>> { ["main"] = [.. ctx.Input.Items] }));
        }
    }

    private sealed class RunControlBlock : IBlock
    {
        public Func<string, Task>? Action { get; set; }
        public string TypeId => "TST.Control";
        public string Version => "1.0.0";
        public BlockSchema Schema => new(TypeId, Version, []);

        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        {
            Action?.Invoke(ctx.RunId).GetAwaiter().GetResult();
            return Task.FromResult(new BlockResult(
                new Dictionary<string, List<Item>> { ["main"] = [.. ctx.Input.Items] }));
        }
    }

    private sealed class FakeCredentialResolver : ICredentialResolver
    {
        public Task<ResolvedCredential> ResolveAsync(string credentialRef, CancellationToken ct)
            => throw new InvalidOperationException("нет кредов в тестах движка");
    }

    private sealed class FakeBinaryStore : IBinaryStore
    {
        public Task<string> PutAsync(Stream stream, string? contentType, CancellationToken ct)
            => throw new InvalidOperationException("нет binary в тестах движка");
        public Task<Stream> GetAsync(string reference, CancellationToken ct)
            => throw new InvalidOperationException("нет binary в тестах движка");
        public Task DeleteAsync(string reference, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeDbFactory : IDbProviderFactory
    {
        public System.Data.Common.DbConnection Create(string provider, string connectionString)
            => throw new InvalidOperationException("нет БД в тестах движка");
    }

    private sealed class FakeHttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
            => throw new InvalidOperationException("нет HTTP в тестах движка");
    }

    private sealed class CaptureCheckpointStore : ICheckpointStore
    {
        public List<BlockCheckpoint> Saved { get; } = [];
        public Task SaveAsync(BlockCheckpoint checkpoint, CancellationToken ct)
        {
            lock (Saved)
            {
                Saved.Add(checkpoint);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class EngineHarness
    {
        public RunExecutor Executor { get; }
        public InMemoryRunStore RunStore { get; } = new();
        public InMemoryWorkflowRepository Workflows { get; } = new();
        public CaptureCheckpointStore Checkpoints { get; } = new();
        public IServiceProvider Provider { get; }

        public EngineHarness(params IBlock[] blocks)
        {
            var services = new ServiceCollection();
            RegisterDefaults(services);
            services.AddBlockPipeline(p => { });
            services.AddBlockRegistry();
            foreach (var block in blocks)
                services.AddSingleton<IBlock>(block);
            services.AddSingleton<IBlock>(new StartBlock());
            services.AddSingleton<IBlock>(new IfElseBlock());
            services.AddSingleton<IBlock>(new ForEachBlock());
            services.AddSingleton<IBlock>(new JoinBlock());
            services.AddSingleton<IBlock>(new ParallelBlock());
            services.AddSingleton<IBlock>(new NoOpBlock());
            Provider = services.BuildServiceProvider();
            Executor = new RunExecutor(
                Provider.GetRequiredService<BlockRegistry>(),
                Provider.GetRequiredService<BlockPipeline>(),
                Provider,
                RunStore,
                Checkpoints,
                Workflows);
        }

        public static void RegisterDefaults(IServiceCollection services)
        {
            services.AddSingleton<ICredentialResolver>(new FakeCredentialResolver());
            services.AddSingleton<IBinaryStore>(new FakeBinaryStore());
            services.AddSingleton<IDbProviderFactory>(new FakeDbFactory());
            services.AddSingleton<IHttpClientFactory>(new FakeHttpFactory());
        }
    }

    private static WorkflowDefinition Workflow(string graphJson, string? workflowId = null)
        => WorkflowDefinition.Parse(JsonNode.Parse($$"""
            {
              "schemaVersion": "1.0",
              "metadata": { "id": "{{workflowId ?? "wf-test"}}", "name": "Тест", "version": "1.0.0" },
              "params": [ { "name": "factor", "type": "number", "default": 2 } ],
              "vars": [ { "name": "rejected", "scope": "run", "value": 0 } ],
              "graph": {{graphJson}}
            }
            """)!.AsObject());

    private static string Nodes(string nodesJson, string edgesJson)
        => $$"""{ "nodes": {{nodesJson}}, "edges": {{edgesJson}} }""";

    // ── граф: парсинг и валидация ──────────────────────────────────────────

    [Fact]
    public void Parse_workflow_json_carries_all_node_options()
    {
        var wf = Workflow(Nodes(
            """
            [
              { "id": "a", "type": "FLW.Start", "version": "1.0.0", "title": "Старт" },
              { "id": "b", "type": "TST.Gen", "version": "1.0.0",
                "config": { "count": 5 }, "itemMode": "perItem", "onError": "continueErrorOutput",
                "activation": "all", "missingBranchPolicy": "skip", "executeOnce": true,
                "checkpoint": true, "idempotencyKey": "{{ $execution.id }}:b",
                "policies": { "timeoutMs": 2500, "retryOnFail": { "times": 2, "intervalMs": 500 } } },
              { "id": "c", "type": "TST.Echo", "version": "1.0.0" },
              { "id": "d", "type": "FLW.NoOp", "version": "1.0.0" }
            ]
            """,
            """
            [ { "from": "a:main", "to": "b" },
              { "from": "b:error", "to": "c", "type": "data" },
              { "from": "b", "to": "d", "type": "control", "condition": "onFailure" } ]
            """));

        Assert.Equal("wf-test", wf.Id);
        var b = wf.Nodes.Single(n => n.Id == "b");
        Assert.Equal("perItem", b.ItemMode);
        Assert.Equal("continueErrorOutput", b.OnError);
        Assert.Equal("all", b.Activation);
        Assert.Equal("skip", b.MissingBranchPolicy);
        Assert.True(b.ExecuteOnce);
        Assert.True(b.Checkpoint);
        Assert.Equal("{{ $execution.id }}:b", b.IdempotencyKey);
        Assert.Equal(2500, b.Policies!.TimeoutMs);
        Assert.Equal(2, b.Policies.RetryOnFail!.Times);
        Assert.Equal(2, wf.Params[0].Default!.GetValue<long>());

        var graph = new WorkflowGraph(wf.Nodes, wf.Edges);
        Assert.Equal(("b", "error"), WorkflowGraph.SplitPort("b:error"));
        Assert.Equal(("a", "main"), WorkflowGraph.SplitPort("a"));
        Assert.Equal(1, graph.OutEdges("b").Count(e => WorkflowGraph.SplitPort(e.From).Port == "error"));
        Assert.Equal(new[] { "c", "d" }, graph.Sinks.ToArray());
    }

    [Fact]
    public void Compile_rejects_cycles_and_duplicate_ids()
    {
        var wf = Workflow(Nodes(
            """
            [ { "id": "a", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "b", "type": "TST.Gen", "version": "1.0.0" },
              { "id": "c", "type": "TST.Gen", "version": "1.0.0" } ]
            """,
            """
            [ { "from": "a", "to": "b" }, { "from": "b", "to": "c" }, { "from": "c", "to": "b" } ]
            """));
        Assert.Throws<InvalidOperationException>(() => new WorkflowGraph(wf.Nodes, wf.Edges));

        var duplicated = Workflow(Nodes(
            """
            [ { "id": "a", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "a", "type": "TST.Gen", "version": "1.0.0" } ]
            """,
            "[]"));
        Assert.Throws<InvalidOperationException>(() => new WorkflowGraph(duplicated.Nodes, duplicated.Edges));
    }

    [Fact]
    public void Compile_rejects_unknown_edge_endpoint_and_bad_type()
    {
        var wf = Workflow(Nodes(
            """[ { "id": "a", "type": "FLW.Start", "version": "1.0.0" } ]""",
            """[ { "from": "a", "to": "ghost" } ]"""));
        Assert.Throws<InvalidOperationException>(() => new WorkflowGraph(wf.Nodes, wf.Edges));

        var wf2 = Workflow(Nodes(
            """
            [ { "id": "a", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "b", "type": "FLW.NoOp", "version": "1.0.0" } ]
            """,
            """[ { "from": "a", "to": "b" } ]"""));
        var graph = new WorkflowGraph(wf2.Nodes, wf2.Edges);
        Assert.Equal(new[] { "a", "b" }, graph.TopoOrder.ToArray());
        Assert.Throws<InvalidOperationException>(() => new WorkflowGraph(
            wf2.Nodes, [new GraphEdgeDef("a", "b", "weird", "onSuccess", null)]));
        Assert.Throws<InvalidOperationException>(() => new WorkflowGraph(
            wf2.Nodes, [new GraphEdgeDef("a", "b", "data", "whenever", null)]));
    }

    [Fact]
    public void ValidateBlocks_flags_unknown_block_type()
    {
        var harness = new EngineHarness();
        var wf = Workflow(Nodes(
            """
            [ { "id": "a", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "b", "type": "NOPE.Missing", "version": "1.0.0" } ]
            """,
            """[ { "from": "a", "to": "b" } ]"""));
        var graph = new WorkflowGraph(wf.Nodes, wf.Edges);
        Assert.Throws<InvalidOperationException>(() => graph.ValidateBlocks(
            harness.Provider.GetRequiredService<BlockRegistry>(), "wf-test"));
    }

    // ── базовое исполнение ──────────────────────────────────────────────────

    [Fact]
    public async Task Linear_run_succeeds_and_flows_items()
    {
        var gen = new GenBlock();
        var echo = new EchoBlock();
        var harness = new EngineHarness(gen, echo);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "gen", "type": "TST.Gen", "version": "1.0.0", "title": "Генератор", "config": { "count": 3 } },
              { "id": "echo", "type": "TST.Echo", "version": "1.0.0" } ]
            """,
            """
            [ { "from": "start", "to": "gen" }, { "from": "gen", "to": "echo" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(wf);

        Assert.Equal(RunStatus.Succeeded, state.Status);
        Assert.Equal(3, echo.Outputs.Count);
        Assert.Equal(0, (int)echo.Outputs[0]["in"]!.AsObject()["n"]!);
        Assert.All(state.NodeStates.Values, n => Assert.Equal(NodeStatus.Succeeded, n.Status));
        Assert.Contains(state.Events, e => e.Type == "run.succeeded");
    }

    [Fact]
    public async Task Trigger_payload_seeds_first_items()
    {
        var echo = new EchoBlock();
        var harness = new EngineHarness(echo);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "echo", "type": "TST.Echo", "version": "1.0.0" } ]
            """,
            """[ { "from": "start", "to": "echo" } ]"""));

        var state = await harness.Executor.ExecuteAsync(wf, new RunOptions(
            Trigger: new JsonObject { ["x"] = 5 }));

        Assert.Single(echo.Outputs);
        Assert.Equal(5, (int)echo.Outputs[0]["in"]!.AsObject()["x"]!);
        Assert.Equal(RunStatus.Succeeded, state.Status);
    }

    [Fact]
    public async Task Params_flow_as_dollar_params_with_override()
    {
        var gen = new GenBlock();
        var echo = new EchoBlock();
        var harness = new EngineHarness(gen, echo);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "gen", "type": "TST.Gen", "version": "1.0.0", "config": { "count": 1 } },
              { "id": "echo", "type": "TST.Echo", "version": "1.0.0", "config": { "expr": "={{ $params.factor }}" } } ]
            """,
            """
            [ { "from": "start", "to": "gen" }, { "from": "gen", "to": "echo" } ]
            """));

        var defaultRun = await harness.Executor.ExecuteAsync(wf);
        Assert.Equal("2", defaultRun.Params["factor"].ToString());
        Assert.Equal("2", echo.Outputs[^1]["out"]!.ToString());

        var overridden = await harness.Executor.ExecuteAsync(wf,
            new RunOptions(Params: new Dictionary<string, object?> { ["factor"] = 5 }));
        Assert.Equal("5", echo.Outputs[^1]["out"]!.ToString());
    }

    [Fact]
    public async Task Vars_from_definition_visible_in_expressions()
    {
        var echo = new EchoBlock();
        var harness = new EngineHarness(echo);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "echo", "type": "TST.Echo", "version": "1.0.0", "config": { "expr": "={{ $vars.rejected }}" } } ]
            """,
            """[ { "from": "start", "to": "echo" } ]"""));

        await harness.Executor.ExecuteAsync(wf);
        Assert.Equal("0", echo.Outputs[0]["out"]!.ToString());
    }

    [Fact]
    public async Task Node_outputs_expose_dollar_node_accessors()
    {
        var gen = new GenBlock();
        var echo = new EchoBlock();
        var harness = new EngineHarness(gen, echo);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "gen", "type": "TST.Gen", "version": "1.0.0", "title": "Генератор", "config": { "count": 3 } },
              { "id": "all", "type": "TST.Echo", "version": "1.0.0", "config": { "expr": "={{ $('gen').all().length }}" } },
              { "id": "first", "type": "TST.Echo", "version": "1.0.0", "config": { "expr": "={{ $('Генератор').item.json.n }}" } } ]
            """,
            """
            [ { "from": "start", "to": "gen" },
              { "from": "gen", "to": "all" }, { "from": "gen", "to": "first" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(wf);
        Assert.Equal(RunStatus.Succeeded, state.Status);
        Assert.Equal(6, echo.Outputs.Count);               // 3 (all) + 3 (first) — один блок на два узла
        Assert.Contains(echo.Outputs, o => o["out"]!.ToString() == "3");   // $('gen').all().length
        Assert.Contains(echo.Outputs, o => o["out"]!.ToString() == "0");    // $('Генератор').item.json.n
    }

    [Fact]
    public async Task Tenant_user_attempt_flow_into_block_context()
    {
        var echo = new EchoBlock();
        var harness = new EngineHarness(echo);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "echo", "type": "TST.Echo", "version": "1.0.0" } ]
            """,
            """[ { "from": "start", "to": "echo" } ]"""));

        var state = await harness.Executor.ExecuteAsync(wf, new RunOptions(
            TenantId: "t-42", UserId: "u-7", CorrelationId: "corr-1"));

        Assert.Equal("t-42", echo.Outputs[0]["tenant"]!.ToString());
        Assert.Equal(1, (int)echo.Outputs[0]["attempt"]!);
        Assert.Equal("t-42", state.TenantId);
    }

    // ── ветвление ───────────────────────────────────────────────────────────

    [Fact]
    public async Task IfElse_routes_items_between_true_false_ports()
    {
        var gen = new GenBlock();
        var echo = new EchoBlock();   // один инстанс на TypeId (реестр): ветви различаем по содержимому
        var harness = new EngineHarness(gen, echo);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "gen", "type": "TST.Gen", "version": "1.0.0", "config": { "count": 3 } },
              { "id": "if", "type": "FLW.IfElse", "version": "1.0.0", "config": { "expr": "={{ $json.n > 1 }}" } },
              { "id": "out", "type": "TST.Echo", "version": "1.0.0" } ]
            """,
            """
            [ { "from": "start", "to": "gen" }, { "from": "gen", "to": "if" },
              { "from": "if:true", "to": "out" }, { "from": "if:false", "to": "out" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(wf);

        Assert.Equal(RunStatus.Succeeded, state.Status);
        Assert.Equal(3, echo.Outputs.Count);           // оба порта сошлись в один узел
        Assert.Single(echo.Outputs.Where(o => (int)o["in"]!.AsObject()["n"]! > 1));
        Assert.Equal(2, echo.Outputs.Count(o => (int)o["in"]!.AsObject()["n"]! <= 1));
    }

    [Fact]
    public async Task OnFailure_control_edge_routes_to_error_branch()
    {
        var flaky = new FlakyBlock();
        var echo = new EchoBlock();
        var harness = new EngineHarness(flaky, echo);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "boom", "type": "TST.Flaky", "version": "1.0.0", "config": { "failFirstN": 99 } },
              { "id": "rescue", "type": "TST.Echo", "version": "1.0.0" } ]
            """,
            """
            [ { "from": "start", "to": "boom" },
              { "from": "boom", "to": "rescue", "type": "control", "condition": "onFailure" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(wf);

        Assert.Equal(RunStatus.Succeeded, state.Status);   // ошибка обработана onFailure-ребром
        Assert.Single(echo.Outputs);
        Assert.Equal("NODE_FAILED", echo.Outputs[0]["in"]!.AsObject()["__error"]!.AsObject()["code"]!.ToString());
        Assert.Equal("boom", echo.Outputs[0]["in"]!.AsObject()["blockId"]!.ToString());
        Assert.Equal(NodeStatus.Failed, state.Node("boom").Status);
    }

    [Fact]
    public async Task Failed_node_without_error_branch_fails_run()
    {
        var flaky = new FlakyBlock();
        var harness = new EngineHarness(flaky);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "boom", "type": "TST.Flaky", "version": "1.0.0", "config": { "failFirstN": 99 } } ]
            """,
            """[ { "from": "start", "to": "boom" } ]"""));

        var state = await harness.Executor.ExecuteAsync(wf);

        Assert.Equal(RunStatus.Failed, state.Status);
        Assert.Contains("сбой по плану", state.Error);
        Assert.Contains(state.Events, e => e.Type == "run.failed");
    }

    // ── item-семантика (§1.4) ──────────────────────────────────────────────

    [Fact]
    public async Task PerItem_isolates_errors_to_error_port()
    {
        var gen = new GenBlock();
        var flaky = new FlakyBlock();
        var echo = new EchoBlock();
        var sideEffects = new SideEffectBlock();
        var harness = new EngineHarness(gen, flaky, echo, sideEffects);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "gen", "type": "TST.Gen", "version": "1.0.0", "config": { "count": 3 } },
              { "id": "each", "type": "TST.Flaky", "version": "1.0.0", "itemMode": "perItem",
                "onError": "continueErrorOutput", "config": { "failOnN": 1 } },
              { "id": "ok", "type": "TST.Echo", "version": "1.0.0" },
              { "id": "bad", "type": "TST.SideEffect", "version": "1.0.0", "config": { "name": "err" } } ]
            """,
            """
            [ { "from": "start", "to": "gen" }, { "from": "gen", "to": "each" },
              { "from": "each:main", "to": "ok" }, { "from": "each:error", "to": "bad" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(wf);

        Assert.Equal(RunStatus.Succeeded, state.Status);
        Assert.Equal(2, echo.Outputs.Count);          // n=0, n=2
        Assert.Single(sideEffects.Effects);           // n=1 → __error-item на error-порте
        Assert.Contains("err:ITEM_FAILED", sideEffects.Effects[0]);
    }

    [Fact]
    public async Task PerItem_without_onError_fails_run()
    {
        var gen = new GenBlock();
        var flaky = new FlakyBlock();
        var harness = new EngineHarness(gen, flaky);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "gen", "type": "TST.Gen", "version": "1.0.0", "config": { "count": 3 } },
              { "id": "each", "type": "TST.Flaky", "version": "1.0.0", "itemMode": "perItem",
                "config": { "failOnN": 1 } } ]
            """,
            """
            [ { "from": "start", "to": "gen" }, { "from": "gen", "to": "each" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(wf);
        Assert.Equal(RunStatus.Failed, state.Status);
        Assert.Contains("continueErrorOutput", state.Error);
    }

    [Fact]
    public async Task ExecuteOnce_runs_only_on_first_item()
    {
        var gen = new GenBlock();
        var echo = new EchoBlock();
        var harness = new EngineHarness(gen, echo);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "gen", "type": "TST.Gen", "version": "1.0.0", "config": { "count": 3 } },
              { "id": "once", "type": "TST.Echo", "version": "1.0.0", "executeOnce": true } ]
            """,
            """
            [ { "from": "start", "to": "gen" }, { "from": "gen", "to": "once" } ]
            """));

        await harness.Executor.ExecuteAsync(wf);
        Assert.Single(echo.Outputs);                  // только первый item
        Assert.Equal(0, (int)echo.Outputs[0]["in"]!.AsObject()["n"]!);
    }

    [Fact]
    public async Task ForEach_adds_loop_index_per_item()
    {
        var gen = new GenBlock();
        var echo = new EchoBlock();
        var harness = new EngineHarness(gen, echo);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "gen", "type": "TST.Gen", "version": "1.0.0", "config": { "count": 3 } },
              { "id": "each", "type": "FLW.ForEach", "version": "1.0.0", "itemMode": "perItem" },
              { "id": "echo", "type": "TST.Echo", "version": "1.0.0",
                "config": { "expr": "={{ $json.__loopIndex }}" } } ]
            """,
            """
            [ { "from": "start", "to": "gen" }, { "from": "gen", "to": "each" },
              { "from": "each", "to": "echo" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(wf);
        Assert.Equal(RunStatus.Succeeded, state.Status);
        Assert.Equal(new[] { "0", "1", "2" },
            echo.Outputs.Select(o => o["out"]!.ToString()).ToArray());
    }

    // ── контейнеры (§5.1) ──────────────────────────────────────────────────

    [Fact]
    public async Task Broadcast_fires_all_branches_and_Join_concats()
    {
        var gen = new GenBlock();
        var plusA = new TransformBlock();
        var passthrough = new SideEffectBlock();
        var echo = new EchoBlock();
        var harness = new EngineHarness(gen, plusA, passthrough, echo);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "gen", "type": "TST.Gen", "version": "1.0.0", "config": { "count": 4 } },
              { "id": "pa", "type": "TST.Transform", "version": "1.0.0", "config": { "add": 100 } },
              { "id": "pb", "type": "TST.SideEffect", "version": "1.0.0", "config": { "name": "b" } },
              { "id": "join", "type": "FLW.Join", "version": "1.0.0" },
              { "id": "echo", "type": "TST.Echo", "version": "1.0.0" } ]
            """,
            """
            [ { "from": "start", "to": "gen" },
              { "from": "gen", "to": "pa" }, { "from": "gen", "to": "pb" },
              { "from": "pa", "to": "join" }, { "from": "pb", "to": "join" },
              { "from": "join", "to": "echo" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(wf);

        Assert.Equal(RunStatus.Succeeded, state.Status);
        Assert.Equal(4, passthrough.Effects.Count);   // обе ветви исполнены
        Assert.Equal(8, echo.Outputs.Count);          // 4 (v) + 4 (passthrough): Join конкатенировал
        Assert.Equal(4, echo.Outputs.Count(o => o["in"]!.AsObject().ContainsKey("v")));
    }

    [Fact]
    public async Task Join_skips_branch_that_never_fired()
    {
        var gen = new GenBlock();
        var echo = new EchoBlock();
        var harness = new EngineHarness(gen, echo);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "gen", "type": "TST.Gen", "version": "1.0.0", "config": { "count": 4 } },
              { "id": "if", "type": "FLW.IfElse", "version": "1.0.0", "config": { "expr": "={{ $json.n > 999 }}" } },
              { "id": "echoTrue", "type": "FLW.NoOp", "version": "1.0.0" },
              { "id": "join", "type": "FLW.Join", "version": "1.0.0", "missingBranchPolicy": "skip" },
              { "id": "echo", "type": "TST.Echo", "version": "1.0.0" } ]
            """,
            """
            [ { "from": "start", "to": "gen" }, { "from": "gen", "to": "if" },
              { "from": "if:true", "to": "echoTrue" }, { "from": "echoTrue", "to": "join" },
              { "from": "if:false", "to": "join" }, { "from": "join", "to": "echo" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(wf);

        Assert.Equal(RunStatus.Succeeded, state.Status);
        Assert.Equal(NodeStatus.Skipped, state.Node("echoTrue").Status);   // true-ветвь не активировалась
        Assert.Equal(4, echo.Outputs.Count);           // join прошёл по false-ветви
    }

    [Fact]
    public async Task TryCatchFinally_routes_failure_to_catch_and_runs_finally()
    {
        var flaky = new FlakyBlock();
        var catchEcho = new EchoBlock();
        var finallyEffect = new SideEffectBlock();
        var harness = new EngineHarness(flaky, catchEcho, finallyEffect);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "tcf", "type": "FLW.TryCatchFinally", "version": "1.0.0", "config": { "includeBlockContext": true } },
              { "id": "body", "type": "TST.Flaky", "version": "1.0.0", "config": { "failFirstN": 99 } },
              { "id": "catchEcho", "type": "TST.Echo", "version": "1.0.0" },
              { "id": "finallyFx", "type": "TST.SideEffect", "version": "1.0.0", "config": { "name": "fin" } } ]
            """,
            """
            [ { "from": "start", "to": "tcf" },
              { "from": "tcf:try", "to": "body" },
              { "from": "tcf:catch", "to": "catchEcho" },
              { "from": "tcf:finally", "to": "finallyFx" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(wf);

        Assert.Equal(RunStatus.Succeeded, state.Status);   // ошибка поймана catch-ветвью
        Assert.Single(catchEcho.Outputs);
        var errorItem = catchEcho.Outputs[0]["in"]!.AsObject();
        Assert.Equal("NODE_FAILED", errorItem["__error"]!.AsObject()["code"]!.ToString());
        Assert.Equal("body", errorItem["blockId"]!.ToString());
        Assert.Single(finallyEffect.Effects);             // finally исполнен
        Assert.Equal(NodeStatus.Failed, state.Node("body").Status);
    }

    [Fact]
    public async Task TryCatchFinally_happy_path_skips_catch()
    {
        var bodyEcho = new EchoBlock();
        var finallyEffect = new SideEffectBlock();
        var harness = new EngineHarness(bodyEcho, finallyEffect);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "tcf", "type": "FLW.TryCatchFinally", "version": "1.0.0" },
              { "id": "body", "type": "TST.Echo", "version": "1.0.0" },
              { "id": "catchNoop", "type": "FLW.NoOp", "version": "1.0.0" },
              { "id": "finallyFx", "type": "TST.SideEffect", "version": "1.0.0", "config": { "name": "fin" } } ]
            """,
            """
            [ { "from": "start", "to": "tcf" },
              { "from": "tcf:try", "to": "body" },
              { "from": "tcf:catch", "to": "catchNoop" },
              { "from": "tcf:finally", "to": "finallyFx" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(wf);

        Assert.Equal(RunStatus.Succeeded, state.Status);
        Assert.Single(bodyEcho.Outputs);
        Assert.Equal(NodeStatus.Skipped, state.Node("catchNoop").Status);
        Assert.Single(finallyEffect.Effects);
    }

    [Fact]
    public async Task Retry_container_recovers_flaky_region()
    {
        var flaky = new FlakyBlock();
        var echo = new EchoBlock();
        var harness = new EngineHarness(flaky, echo);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "retry", "type": "FLW.Retry", "version": "1.0.0",
                "config": { "times": 3, "intervalMs": 1, "backoff": "fixed" } },
              { "id": "body", "type": "TST.Flaky", "version": "1.0.0", "config": { "failFirstN": 1 } },
              { "id": "echo", "type": "TST.Echo", "version": "1.0.0" } ]
            """,
            """
            [ { "from": "start", "to": "retry" }, { "from": "retry", "to": "body" },
              { "from": "body", "to": "echo" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(wf);

        Assert.Equal(RunStatus.Succeeded, state.Status);
        Assert.Equal(2, flaky.Calls);                  // 1-я попытка упала, 2-я прошла
        Assert.Single(echo.Outputs);
    }

    [Fact]
    public async Task Retry_exhaustion_fails_run()
    {
        var flaky = new FlakyBlock();
        var harness = new EngineHarness(flaky);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "retry", "type": "FLW.Retry", "version": "1.0.0",
                "config": { "times": 2, "intervalMs": 1, "backoff": "fixed" } },
              { "id": "body", "type": "TST.Flaky", "version": "1.0.0", "config": { "failFirstN": 99 } } ]
            """,
            """
            [ { "from": "start", "to": "retry" }, { "from": "retry", "to": "body" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(wf);

        Assert.Equal(RunStatus.Failed, state.Status);
        Assert.Equal(2, flaky.Calls);
        Assert.Contains("не восстановился", state.Error);
    }

    [Fact]
    public async Task SubWorkflow_outputs_flow_into_outer_graph()
    {
        var gen = new GenBlock();
        var echo = new EchoBlock();
        var harness = new EngineHarness(gen, echo);
        var inner = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "genIn", "type": "TST.Gen", "version": "1.0.0", "config": { "count": 2 } } ]
            """,
            """[ { "from": "start", "to": "genIn" } ]"""), "wf-inner");
        await harness.Workflows.SaveAsync(inner);

        var outer = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "sub", "type": "FLW.SubWorkflow", "version": "1.0.0", "config": { "workflowId": "wf-inner" } },
              { "id": "echo", "type": "TST.Echo", "version": "1.0.0" } ]
            """,
            """
            [ { "from": "start", "to": "sub" }, { "from": "sub", "to": "echo" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(outer);

        Assert.Equal(RunStatus.Succeeded, state.Status);
        Assert.Equal(2, echo.Outputs.Count);           // выходы стоков суб-сценария
    }

    [Fact]
    public async Task SubWorkflow_depth_limit_stops_recursion()
    {
        var harness = new EngineHarness();
        var recursive = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "sub", "type": "FLW.SubWorkflow", "version": "1.0.0", "config": { "workflowId": "wf-loop" } } ]
            """,
            """[ { "from": "start", "to": "sub" } ]"""), "wf-loop");
        await harness.Workflows.SaveAsync(recursive);

        var state = await harness.Executor.ExecuteAsync(recursive);

        Assert.Equal(RunStatus.Failed, state.Status);
        Assert.Contains("глубина", state.Error);
    }

    [Fact]
    public async Task EngineOnly_blocks_reject_direct_execution()
    {
        await Assert.ThrowsAsync<EngineOnlyException>(
            () => new SubWorkflowBlock().ExecuteAsync(null!, CancellationToken.None));
        await Assert.ThrowsAsync<EngineOnlyException>(
            () => new RetryBlock().ExecuteAsync(null!, CancellationToken.None));
    }

    [Fact]
    public void CronTrigger_block_validates_cron_format()
    {
        CronTriggerBlock.Validate("0 6 * * *");
        CronTriggerBlock.Validate("*/15 9-17 * * 1-5");
        Assert.Throws<InvalidOperationException>(() => CronTriggerBlock.Validate("* * *"));
        Assert.Throws<InvalidOperationException>(() => CronTriggerBlock.Validate("0 6 * * * bad"));
    }

    // ── durable: чекпойнты, resume, cancel/pause (§8-9) ─────────────────────

    [Fact]
    public async Task Checkpoint_store_receives_refs_for_checkpoint_nodes()
    {
        var gen = new GenBlock();
        var echo = new EchoBlock();
        var harness = new EngineHarness(gen, echo);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "gen", "type": "TST.Gen", "version": "1.0.0", "config": { "count": 1 }, "checkpoint": true } ]
            """,
            """[ { "from": "start", "to": "gen" } ]"""));

        var state = await harness.Executor.ExecuteAsync(wf);

        var checkpoint = Assert.Single(harness.Checkpoints.Saved);
        Assert.Equal("gen", checkpoint.BlockId);
        Assert.Equal($"run:{state.RunId}/block:gen", checkpoint.ResultRef);
    }

    [Fact]
    public async Task Chaos_resume_completes_without_duplicate_effects()
    {
        var effectA = new SideEffectBlock();
        var flaky = new FlakyBlock();
        var echoC = new EchoBlock();
        var harness = new EngineHarness(effectA, flaky, echoC);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "a", "type": "TST.SideEffect", "version": "1.0.0", "config": { "name": "A" } },
              { "id": "b", "type": "TST.Flaky", "version": "1.0.0", "config": { "failFirstN": 1 } },
              { "id": "c", "type": "TST.Echo", "version": "1.0.0" } ]
            """,
            """
            [ { "from": "start", "to": "a" }, { "from": "a", "to": "b" }, { "from": "b", "to": "c" } ]
            """));
        await harness.Workflows.SaveAsync(wf);

        var failed = await harness.Executor.ExecuteAsync(wf);
        Assert.Equal(RunStatus.Failed, failed.Status);      // сбой на b после коммита a
        Assert.Equal(new[] { "A:0" }, effectA.Effects.ToArray());
        Assert.Empty(echoC.Outputs);

        var resumed = await harness.Executor.ResumeAsync(failed.RunId);

        Assert.Equal(RunStatus.Succeeded, resumed.Status);
        Assert.Equal(2, flaky.Calls);                       // b повторён (attempt 2)
        Assert.Equal(new[] { "A:0" }, effectA.Effects.ToArray());   // a НЕ исполнялся повторно (§9)
        Assert.Single(echoC.Outputs);                       // эффект c — ровно один
        Assert.Contains(resumed.Events, e => e.Type == "run.resumed");
    }

    [Fact]
    public async Task Idempotency_key_short_circuits_across_runs()
    {
        var effect = new SideEffectBlock();
        var echo = new EchoBlock();
        var services = new ServiceCollection();
        EngineHarness.RegisterDefaults(services);
        services.AddBlockPipelineDefaults();
        services.AddBlockPipeline(p => p.Use<IdempotencyCacheMiddleware>());
        services.AddBlockRegistry();
        services.AddSingleton<IBlock>(new StartBlock());
        services.AddSingleton<IBlock>(effect);
        services.AddSingleton<IBlock>(echo);
        var provider = services.BuildServiceProvider();
        var executor = new RunExecutor(
            provider.GetRequiredService<BlockRegistry>(),
            provider.GetRequiredService<BlockPipeline>(),
            provider,
            new InMemoryRunStore(), new CaptureCheckpointStore(), new InMemoryWorkflowRepository());

        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "fx", "type": "TST.SideEffect", "version": "1.0.0",
                "config": { "name": "once" }, "idempotencyKey": "fixed-effect-key" },
              { "id": "echo", "type": "TST.Echo", "version": "1.0.0" } ]
            """,
            """
            [ { "from": "start", "to": "fx" }, { "from": "fx", "to": "echo" } ]
            """));

        var first = await executor.ExecuteAsync(wf);
        var second = await executor.ExecuteAsync(wf);

        Assert.Equal(RunStatus.Succeeded, first.Status);
        Assert.Equal(RunStatus.Succeeded, second.Status);
        Assert.Single(effect.Effects);                      // эффект один на два запуска (§9)
        Assert.Equal(2, echo.Outputs.Count);                // short-circuit вернул сохранённый результат
    }

    [Fact]
    public async Task Cancel_mid_run_marks_cancelled()
    {
        var echo = new EchoBlock();
        var cancelBlock = new RunControlBlock();
        var harness = new EngineHarness(echo, cancelBlock);
        cancelBlock.Action = id => harness.Executor.CancelAsync(id);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "stop", "type": "TST.Control", "version": "1.0.0" },
              { "id": "echo", "type": "TST.Echo", "version": "1.0.0" } ]
            """,
            """
            [ { "from": "start", "to": "stop" }, { "from": "stop", "to": "echo" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(wf, new RunOptions(RunId: "run-cancel"));

        Assert.Equal(RunStatus.Cancelled, state.Status);
        Assert.Empty(echo.Outputs);                        // после stop узлы не исполнялись
        Assert.Contains(state.Events, e => e.Type == "run.cancelled");
    }

    [Fact]
    public async Task Pause_and_resume_completes_the_run()
    {
        var echo = new EchoBlock();
        var pauseBlock = new RunControlBlock();
        var harness = new EngineHarness(echo, pauseBlock);
        pauseBlock.Action = id => harness.Executor.PauseAsync(id);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "hold", "type": "TST.Control", "version": "1.0.0" },
              { "id": "echo", "type": "TST.Echo", "version": "1.0.0" } ]
            """,
            """
            [ { "from": "start", "to": "hold" }, { "from": "hold", "to": "echo" } ]
            """));
        await harness.Workflows.SaveAsync(wf);

        var paused = await harness.Executor.ExecuteAsync(wf, new RunOptions(RunId: "run-pause"));
        Assert.Equal(RunStatus.Paused, paused.Status);
        Assert.Empty(echo.Outputs);

        var resumed = await harness.Executor.ResumeAsync("run-pause");

        Assert.Equal(RunStatus.Succeeded, resumed.Status);
        Assert.Single(echo.Outputs);
        Assert.Contains(resumed.Events, e => e.Type == "run.resumed");
    }

    [Fact]
    public async Task RunStore_lists_runs_by_workflow()
    {
        var harness = new EngineHarness();
        await harness.RunStore.SaveAsync(new RunState { RunId = "r1", WorkflowId = "wf-listed" });
        await harness.RunStore.SaveAsync(new RunState { RunId = "r2", WorkflowId = "wf-other" });

        var listed = await harness.RunStore.ListAsync("wf-listed");
        Assert.Equal(new[] { "r1" }, listed.Select(r => r.RunId).ToArray());
    }
}
