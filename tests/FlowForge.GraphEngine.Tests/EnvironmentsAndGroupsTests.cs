using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.GraphEngine;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FlowForge.GraphEngine.Tests;

/// <summary>M2.5 — окружения (§6) и группы исполнения (§5.2).</summary>
public sealed class EnvironmentsAndGroupsTests
{
    /// <summary>Probe: выводит effective-параметры и считает параллельность.</summary>
    private sealed class ParamsProbe : IBlock
    {
        public static int Concurrent;
        public static int MaxConcurrent;
        public List<JsonObject> Seen { get; } = [];
        private readonly string _typeId;

        public ParamsProbe(string typeId) => _typeId = typeId;
        public string TypeId => _typeId;
        public string Version => "1.0.0";
        public BlockSchema Schema => new(TypeId, Version, []);

        public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        {
            var current = Interlocked.Increment(ref Concurrent);
            Volatile.Write(ref MaxConcurrent, Math.Max(Volatile.Read(ref MaxConcurrent), current));
            await Task.Delay(150, ct);        // чтобы волна реально пошла параллельно
            Interlocked.Decrement(ref Concurrent);
            lock (Seen)
            {
                Seen.Add(new JsonObject
                {
                    ["maxRows"] = ctx.EffectiveParams.TryGetValue("maxRows", out var value)
                        ? System.Text.Json.JsonSerializer.SerializeToNode(value)
                        : null,
                });
            }
            return new BlockResult(
                new Dictionary<string, List<Item>> { ["main"] = [new Item(new JsonObject())] });
        }
    }

    private sealed class FileResolver : ICredentialResolver
    {
        public Task<ResolvedCredential> ResolveAsync(string reference, CancellationToken ct)
            => Task.FromResult(new ResolvedCredential(
                reference, "httpBasic", new Dictionary<string, string>()));
    }

    private sealed class Harness
    {
        public RunExecutor Executor { get; }
        public InMemoryWorkflowRepository Workflows { get; } = new();

        public Harness(params IBlock[] blocks)
        {
            var services = new ServiceCollection();
            services.AddSingleton<ICredentialResolver>(new FileResolver());
            services.AddSingleton<IBinaryStore>(new EmptyStore());
            services.AddSingleton<IDbProviderFactory, ThrowingDb>();
            services.AddSingleton<IHttpClientFactory, EmptyHttp>();
            services.AddBlockPipeline(p => { });
            services.AddBlockRegistry();
            services.AddSingleton<IBlock>(new StartBlock());
            services.AddSingleton<IBlock>(new NoOpBlock());
            foreach (var block in blocks)
                services.AddSingleton<IBlock>(block);
            var provider = services.BuildServiceProvider();
            Executor = new RunExecutor(
                provider.GetRequiredService<BlockRegistry>(),
                provider.GetRequiredService<BlockPipeline>(),
                provider,
                new InMemoryRunStore(),
                new NullCheckpoints(),
                Workflows);
        }
    }

    private sealed class EmptyStore : IBinaryStore
    {
        public Task<string> PutAsync(Stream content, string? name, CancellationToken ct)
            => throw new NotSupportedException();
        public Task<Stream> GetAsync(string reference, CancellationToken ct)
            => throw new NotSupportedException();
        public Task DeleteAsync(string reference, CancellationToken ct)
            => throw new NotSupportedException();
    }

    private sealed class ThrowingDb : IDbProviderFactory
    {
        public System.Data.Common.DbConnection Create(string provider, string connectionString)
            => throw new NotSupportedException();
    }

    private sealed class EmptyHttp : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class NullCheckpoints : ICheckpointStore
    {
        public Task SaveAsync(BlockCheckpoint checkpoint, CancellationToken ct)
            => Task.CompletedTask;
    }

    private static WorkflowDefinition Workflow(string nodesJson, string edgesJson,
        string groupsJson = "[]", string environmentsJson = "", string paramsJson = "[]")
        => WorkflowDefinition.Parse(JsonNode.Parse($$"""
            {
              "schemaVersion": "1.0",
              "metadata": { "id": "wf-env", "name": "Тест", "version": "1.0.0" },
              "params": {{paramsJson}}{{environmentsJson}},
              "graph": { "nodes": {{nodesJson}}, "edges": {{edgesJson}}, "groups": {{groupsJson}} }
            }
            """)!.AsObject());

    [Fact]
    public async Task Environment_overrides_param_defaults()
    {
        var probe = new ParamsProbe("TST.Probe");
        var harness = new Harness(probe);
        var wf = Workflow(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "p", "type": "TST.Probe", "version": "1.0.0" } ]
            """,
            """[ { "from": "start", "to": "p" } ]""",
            paramsJson: """
            [ { "name": "maxRows", "type": "number", "default": 100 } ]
            """,
            environmentsJson: ",\n              \"environments\": { \"dev\": { \"maxRows\": 10 }, \"prod\": { \"maxRows\": 10000 } }");

        var dev = await harness.Executor.ExecuteAsync(wf, new RunOptions(Environment: "dev"));
        Assert.Equal(RunStatus.Succeeded, dev.Status);
        Assert.Equal(10, (int)probe.Seen[0]["maxRows"]!);          // дефолт 100 → dev 10

        var prod = await harness.Executor.ExecuteAsync(wf, new RunOptions(Environment: "prod"));
        Assert.Equal(10000, (int)probe.Seen[1]["maxRows"]!);       // prod 10000

        var noEnv = await harness.Executor.ExecuteAsync(wf);       // без окружения — дефолт
        Assert.Equal(100, (int)probe.Seen[2]["maxRows"]!);
    }

    [Fact]
    public async Task Run_params_win_over_environment()
    {
        var probe = new ParamsProbe("TST.Probe");
        var harness = new Harness(probe);
        var wf = Workflow(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "p", "type": "TST.Probe", "version": "1.0.0" } ]
            """,
            """[ { "from": "start", "to": "p" } ]""",
            paramsJson: """
            [ { "name": "maxRows", "type": "number", "default": 100 } ]
            """,
            environmentsJson: ",\n              \"environments\": { \"prod\": { \"maxRows\": 10000 } }");

        var state = await harness.Executor.ExecuteAsync(wf, new RunOptions(
            Environment: "prod",
            Params: new Dictionary<string, object?> { ["maxRows"] = 7 }));

        Assert.Equal(RunStatus.Succeeded, state.Status);
        Assert.Equal(7, (int)probe.Seen[0]["maxRows"]!);           // явные параметры — сильнее env
    }

    [Fact]
    public async Task Group_concurrency_limits_parallel_nodes()
    {
        Volatile.Write(ref ParamsProbe.MaxConcurrent, 0);   // статический счётчик — между тестами
        var probe = new ParamsProbe("TST.Probe");
        var harness = new Harness(probe, new ParamsProbe("TST.Probe2"));
        var wf = Workflow(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "a", "type": "TST.Probe", "version": "1.0.0", "group": "slow" },
              { "id": "b", "type": "TST.Probe2", "version": "1.0.0", "group": "slow" },
              { "id": "c", "type": "TST.Probe", "version": "1.0.0", "group": "slow" } ]
            """,
            """[ { "from": "start", "to": "a" }, { "from": "start", "to": "b" }, { "from": "start", "to": "c" } ]""",
            groupsJson: """
            [ { "id": "slow", "title": "Медленная группа", "concurrency": 1 } ]
            """);

        var state = await harness.Executor.ExecuteAsync(wf);

        Assert.Equal(RunStatus.Succeeded, state.Status);
        Assert.Equal(1, Volatile.Read(ref ParamsProbe.MaxConcurrent));   // 3 узла — строго по одному
    }

    [Fact]
    public async Task Without_group_limit_nodes_run_in_parallel()
    {
        Volatile.Write(ref ParamsProbe.MaxConcurrent, 0);   // статический счётчик — между тестами
        var probe = new ParamsProbe("TST.Probe");
        var harness = new Harness(probe, new ParamsProbe("TST.Probe2"));
        var wf = Workflow(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "a", "type": "TST.Probe", "version": "1.0.0" },
              { "id": "b", "type": "TST.Probe2", "version": "1.0.0" },
              { "id": "c", "type": "TST.Probe", "version": "1.0.0" } ]
            """,
            """[ { "from": "start", "to": "a" }, { "from": "start", "to": "b" }, { "from": "start", "to": "c" } ]""");

        var state = await harness.Executor.ExecuteAsync(wf);

        Assert.Equal(RunStatus.Succeeded, state.Status);
        Assert.Equal(3, Volatile.Read(ref ParamsProbe.MaxConcurrent));   // общий MaxConcurrency ≥ 3
    }

    [Fact]
    public void Dsl_roundtrip_keeps_environments_and_groups()
    {
        var wf = Workflow(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "a", "type": "FLW.NoOp", "version": "1.0.0", "group": "g1" } ]
            """,
            """[ { "from": "start", "to": "a" } ]""",
            groupsJson: """
            [ { "id": "g1", "title": "Группа", "color": "#f00", "concurrency": 2 } ]
            """,
            paramsJson: """
            [ { "name": "maxRows", "type": "number", "default": 100 } ]
            """,
            environmentsJson: ",\n              \"environments\": { \"prod\": { \"maxRows\": 10000 } }");

        var json = wf.ToJson();
        var parsed = WorkflowDefinition.Parse(json);

        Assert.NotNull(parsed.Environments);
        Assert.True(parsed.Environments!.ContainsKey("prod"));
        Assert.Equal("g1", parsed.Nodes.Single(n => n.Id == "a").Group);
        var group = Assert.Single(parsed.Groups!);
        Assert.Equal("Группа", group.Title);
        Assert.Equal(2, group.Concurrency);
        Assert.Equal("#f00", group.Color);
        Assert.NotNull(json["environments"]);          // сериализация не теряет поле
        Assert.NotNull(json["graph"]!["groups"]);
    }
}
