using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.GraphEngine;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FlowForge.GraphEngine.Tests;

/// <summary>M2.4a — движковое ожидание внешних событий (§4.16): FLW.WaitEvent
/// (пауза → resume с payload) и INT.ApprovalRequest (порты по решению, quorum).</summary>
public sealed class WaitEventEngineTests
{
    private sealed class EchoProbe(string typeId) : IBlock
    {
        public List<JsonObject> Seen { get; } = [];
        public string TypeId => typeId;
        public string Version => "1.0.0";
        public BlockSchema Schema => new(TypeId, Version, []);

        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        {
            Seen.AddRange(ctx.Input.Items.Select(i => i.Json.DeepClone().AsObject()));
            return Task.FromResult(new BlockResult(
                new Dictionary<string, List<Item>> { ["main"] = [.. ctx.Input.Items] }));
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
        public InMemoryFormTicketStore Forms { get; } = new("test-secret");
        public InMemoryWorkflowRepository Workflows { get; } = new();

        public Harness(params IBlock[] blocks)
        {
            var services = new ServiceCollection();
            services.AddSingleton<ICredentialResolver>(new FileResolver());
            services.AddSingleton<IBinaryStore>(new EmptyStore());
            services.AddSingleton<IDbProviderFactory, ThrowingDb>();
            services.AddSingleton<IHttpClientFactory, EmptyHttp>();
            services.AddSingleton<IFormTicketStore>(Forms);
            services.AddBlockPipeline(p => { });
            services.AddBlockRegistry();
            services.AddSingleton<IBlock>(new StartBlock());
            services.AddSingleton<IBlock>(new WaitEventBlock());
            services.AddSingleton<IBlock>(new ApprovalRequestBlock());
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

    private static WorkflowDefinition Workflow(string graphJson)
        => WorkflowDefinition.Parse(JsonNode.Parse($$"""
            {
              "schemaVersion": "1.0",
              "metadata": { "id": "wf-wait", "name": "Тест", "version": "1.0.0" },
              "params": [], "vars": [],
              "graph": {{graphJson}}
            }
            """)!.AsObject());

    [Fact]
    public async Task WaitEvent_pauses_then_resumes_with_payload()
    {
        var echo = new EchoProbe("TST.Echo");
        var harness = new Harness(echo);
        var wf = Workflow("""
            { "nodes": [
                { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
                { "id": "wait", "type": "FLW.WaitEvent", "version": "1.0.0",
                  "config": { "eventKey": "user-input" } },
                { "id": "echo", "type": "TST.Echo", "version": "1.0.0" } ],
              "edges": [ { "from": "start", "to": "wait" }, { "from": "wait", "to": "echo" } ] }
            """);

        await harness.Workflows.SaveAsync(wf);
        var state = await harness.Executor.ExecuteAsync(wf);

        Assert.Equal(RunStatus.Paused, state.Status);       // ждёт внешнее событие
        Assert.Equal("wait", state.WaitingNode);
        Assert.Equal("user-input", state.WaitingEventKey);
        Assert.Empty(echo.Seen);                            // дальше узла не пошло

        var resumed = await harness.Executor.ResumeAsync(state.RunId,
            new JsonObject { ["answer"] = 42, ["by"] = "ada" });

        Assert.Equal(RunStatus.Succeeded, resumed.Status);
        Assert.Null(resumed.WaitingNode);
        Assert.Contains(echo.Seen, i => (int?)i["answer"] == 42);   // payload дошёл до выхода
    }

    [Fact]
    public async Task Approval_routes_decision_to_matching_port()
    {
        var approved = new EchoProbe("TST.Ok");
        var rejected = new EchoProbe("TST.No");
        var harness = new Harness(approved, rejected);
        var wf = Workflow("""
            { "nodes": [
                { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
                { "id": "approval", "type": "INT.ApprovalRequest", "version": "1.0.0",
                  "config": { "title": "Закупка", "options": ["approve", "reject"] } },
                { "id": "ok", "type": "TST.Ok", "version": "1.0.0" },
                { "id": "no", "type": "TST.No", "version": "1.0.0" } ],
              "edges": [ { "from": "start", "to": "approval" },
                { "from": "approval:approve", "to": "ok" },
                { "from": "approval:reject", "to": "no" } ] }
            """);

        await harness.Workflows.SaveAsync(wf);
        var state = await harness.Executor.ExecuteAsync(wf);
        Assert.Equal(RunStatus.Paused, state.Status);
        var ticket = await harness.Forms.FindAsync(state.RunId, "approval:approval");
        Assert.NotNull(ticket);                                 // карточка выдана
        Assert.Equal("Закупка", ticket!.Title);
        Assert.Equal(["approve", "reject"], ticket.Options);

        await harness.Forms.AppendDecisionAsync(ticket.Token, new JsonObject
        {
            ["decision"] = "approve",
            ["by"] = "u1",
        });
        var resumed = await harness.Executor.ResumeAsync(state.RunId, new JsonObject
        {
            ["decision"] = "approve",
            ["by"] = "u1",
        });

        Assert.Equal(RunStatus.Succeeded, resumed.Status);
        Assert.Contains(approved.Seen, i => (string?)i["decision"] == "approve");
        Assert.Empty(rejected.Seen);                            // reject-ветвь не активна
    }

    [Fact]
    public async Task Approval_quorum_waits_for_all_decisions()
    {
        var approved = new EchoProbe("TST.Ok");
        var harness = new Harness(approved);
        var wf = Workflow("""
            { "nodes": [
                { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
                { "id": "approval", "type": "INT.ApprovalRequest", "version": "1.0.0",
                  "config": { "options": ["approve", "reject"], "quorum": 2 } },
                { "id": "ok", "type": "TST.Ok", "version": "1.0.0" } ],
              "edges": [ { "from": "start", "to": "approval" },
                { "from": "approval:approve", "to": "ok" } ] }
            """);

        await harness.Workflows.SaveAsync(wf);
        var state = await harness.Executor.ExecuteAsync(wf);
        Assert.Equal(RunStatus.Paused, state.Status);
        var ticket = (await harness.Forms.FindAsync(state.RunId, "approval:approval"))!;

        await harness.Forms.AppendDecisionAsync(ticket.Token, new JsonObject
        {
            ["decision"] = "approve", ["by"] = "u1",
        });
        var stillWaiting = await harness.Executor.ResumeAsync(state.RunId, new JsonObject
        {
            ["decision"] = "approve", ["by"] = "u1",
        });
        Assert.Equal(RunStatus.Paused, stillWaiting.Status);   // 1/2 — ждём второго
        Assert.Empty(approved.Seen);

        await harness.Forms.AppendDecisionAsync(ticket.Token, new JsonObject
        {
            ["decision"] = "approve", ["by"] = "u2",
        });
        var done = await harness.Executor.ResumeAsync(state.RunId, new JsonObject
        {
            ["decision"] = "approve", ["by"] = "u2",
        });
        Assert.Equal(RunStatus.Succeeded, done.Status);        // кворум собран
        Assert.NotEmpty(approved.Seen);
    }

    [Fact]
    public async Task Approval_unknown_decision_fails_run()
    {
        var harness = new Harness();
        var wf = Workflow("""
            { "nodes": [
                { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
                { "id": "approval", "type": "INT.ApprovalRequest", "version": "1.0.0",
                  "config": { "options": ["approve", "reject"] } } ],
              "edges": [ { "from": "start", "to": "approval" } ] }
            """);

        await harness.Workflows.SaveAsync(wf);
        var state = await harness.Executor.ExecuteAsync(wf);
        var ticket = (await harness.Forms.FindAsync(state.RunId, "approval:approval"))!;
        await harness.Forms.AppendDecisionAsync(ticket.Token, new JsonObject
        {
            ["decision"] = "approve", ["by"] = "u1",
        });

        var failed = await harness.Executor.ResumeAsync(state.RunId, new JsonObject
        {
            ["decision"] = "maybe",
            ["by"] = "u1",
        });

        Assert.Equal(RunStatus.Failed, failed.Status);
        Assert.Contains("неизвестное решение", failed.Error);
    }
}
