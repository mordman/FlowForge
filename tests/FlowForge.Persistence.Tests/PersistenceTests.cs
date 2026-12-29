using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FlowForge.Blocks;
using FlowForge.Credentials;
using FlowForge.GraphEngine;
using FlowForge.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Sdk;

namespace FlowForge.Persistence.Tests;

/// <summary>
/// M1.3b (§9, §14): 20 таблиц (M7 §13: +role_access; follow-up D / ADR-0009: +form_tickets),
/// durable Run через границы экземпляров движка, идемпотентность/эффекты/чекпойнты/креды/binary
/// per-tenant, drift-guard PG-схемы.
/// </summary>
public sealed class PersistenceTests : IAsyncDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"ff-{Guid.NewGuid():N}.db");
    private readonly SqliteConnection _connection;

    public PersistenceTests()
    {
        _connection = new SqliteConnection($"Data Source={_dbPath}");
        _connection.Open();
        using var db = CreateContext();
        db.Database.EnsureCreated();
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync();
        File.Delete(_dbPath);
    }

    private FlowForgeDbContext CreateContext()
        => new(new DbContextOptionsBuilder<FlowForgeDbContext>()
            .UseSqlite(_connection)
            .Options);

    private DbContextOptions<FlowForgeDbContext> Options
        => new DbContextOptionsBuilder<FlowForgeDbContext>().UseSqlite(_connection).Options;

    // ── схема ──────────────────────────────────────────────────────────────────────

    [Fact]
    public void Schema_has_20_tables_for_both_providers()
    {
        foreach (var provider in new[] { "postgres", "sqlite" })
        {
            var script = PersistenceServiceExtensions.GenerateCreateScript(provider);
            var tables = Regex.Matches(script, @"CREATE TABLE\s+""?([a-z_]+)""?\s*\(");
            Assert.Equal(FlowForgeDbContext.TableCount, tables.Count);
            Assert.Matches(@"CREATE TABLE\s+""?tenants""?\s*\(", script);
            Assert.Matches(@"CREATE TABLE\s+""?effect_journal""?\s*\(", script);
            Assert.Matches(@"CREATE TABLE\s+""?audit_log""?\s*\(", script);
            Assert.Matches(@"CREATE TABLE\s+""?role_access""?\s*\(", script);
            Assert.Matches(@"CREATE TABLE\s+""?form_tickets""?\s*\(", script);   // follow-up D (ADR-0009)
        }
    }

    [Fact]
    public void Pg_schema_artifact_matches_model()
    {
        var artifact = new FileInfo(Path.Combine(
            RepoRoot, "src", "infra", "FlowForge.Persistence", "Migrations", "001_initial_pg.sql"));
        var script = PersistenceServiceExtensions.GenerateCreateScript("postgres");
        if (Environment.GetEnvironmentVariable("FF_GEN_SCHEMA") == "1")
        {
            artifact.Directory!.Create();
            File.WriteAllText(artifact.FullName, script);
            return; // артефакт создан — закоммитить
        }

        Assert.True(artifact.Exists, "Migrations/001_initial_pg.sql отсутствует");
        Assert.Equal(
            File.ReadAllText(artifact.FullName),
            script,
            ignoreLineEndingDifferences: true);
    }

    private static string RepoRoot =>
        FindRepoRoot(AppContext.BaseDirectory);

    private static string FindRepoRoot(string start)
    {
        var dir = new DirectoryInfo(start);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "FlowForge.sln")))
                return dir.FullName;
            dir = dir.Parent!;
        }

        return ".";
    }

    // ── RunStore: полный roundtrip ────────────────────────────────────────────────

    [Fact]
    public async Task RunStore_roundtrips_full_state()
    {
        var state = new RunState
        {
            RunId = "run-rt",
            WorkflowId = "wf-rt",
            WorkflowVersion = "2.0.0",
            WorkflowName = "Тест",
            TenantId = "t1",
            UserId = "u1",
            CorrelationId = "corr-9",
            Status = RunStatus.Failed,
            Error = "сбой на узле b",
        };
        state.Params["factor"] = 5L;
        state.Params["name"] = "тест";
        state.SetNode("a", new NodeRunState("a", NodeStatus.Succeeded, 1,
            new Dictionary<string, List<JsonObject>>
            {
                ["main"] = [new JsonObject { ["n"] = 1 }, new JsonObject { ["n"] = 2 }],
            },
            ["bin://t1/abc"], null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        state.SetNode("b", new NodeRunState("b", NodeStatus.Failed, 2, [], [],
            "плановый сбой", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        state.Buffers["c"] = [new NodeBuffer("b", "main", "data", [new JsonObject { ["x"] = 1 }])];
        state.Log("run.started", null, "старт");
        state.Log("node.failed", "b", "плановый сбой");

        var store = new DbRunStore(Options);
        await store.SaveAsync(state);
        var loaded = await store.GetAsync("run-rt");

        Assert.NotNull(loaded);
        Assert.Equal("wf-rt", loaded.WorkflowId);
        Assert.Equal("2.0.0", loaded.WorkflowVersion);
        Assert.Equal(RunStatus.Failed, loaded.Status);
        Assert.Equal("t1", loaded.TenantId);
        Assert.Equal("сбой на узле b", loaded.Error);
        Assert.Equal("5", loaded.Params["factor"]!.ToString());
        Assert.Equal("тест", loaded.Params["name"]!.ToString());
        Assert.Equal(2, loaded.Node("a").Outputs["main"].Count);
        Assert.Equal(1, (int)loaded.Node("a").Outputs["main"][0]["n"]!);
        Assert.Equal(NodeStatus.Failed, loaded.Node("b").Status);
        Assert.Equal(2, loaded.Node("b").Attempt);
        Assert.Single(loaded.Buffers["c"]);
        Assert.Equal("b", loaded.Buffers["c"][0].FromNode);
        Assert.Equal(2, loaded.Events.Count);
        Assert.Contains(loaded.Events, e => e.Type == "node.failed" && e.NodeId == "b");

        // повторный Save — идемпотентен (upsert без дублей)
        state.Status = RunStatus.Succeeded;
        await store.SaveAsync(state);
        var again = await store.GetAsync("run-rt");
        Assert.Equal(RunStatus.Succeeded, again!.Status);
        Assert.Equal(2, loaded.Events.Count);
    }

    [Fact]
    public async Task RunStore_lists_by_workflow_and_tenant_isolated()
    {
        var store = new DbRunStore(Options);
        await store.SaveAsync(new RunState { RunId = "r1", WorkflowId = "wf-x", TenantId = "t1" });
        await store.SaveAsync(new RunState { RunId = "r2", WorkflowId = "wf-y", TenantId = "t1" });
        await store.SaveAsync(new RunState { RunId = "r3", WorkflowId = "wf-x", TenantId = "t2" });

        var listed = await store.ListAsync("wf-x");
        Assert.Equal(new[] { "r1", "r3" }, listed.Select(r => r.RunId).OrderBy(x => x).ToArray());
    }

    // ── WorkflowRepository ───────────────────────────────────────────────────────

    [Fact]
    public async Task WorkflowRepository_saves_and_resolves_versions()
    {
        var repo = new DbWorkflowRepository(Options);
        await repo.SaveAsync(Workflow(definitionId: "wf-a", version: "1.0.0"));
        await repo.SaveAsync(Workflow(definitionId: "wf-a", version: "1.1.0"));

        var latest = await repo.GetAsync("wf-a");
        Assert.NotNull(latest);
        Assert.Equal("1.1.0", latest.Version);

        var exact = await repo.GetAsync("wf-a", "1.0.0");
        Assert.NotNull(exact);
        Assert.Equal("1.0.0", exact.Version);

        var listed = await repo.ListAsync();
        Assert.Equal(new[] { "wf-a" }, listed.Select(w => w.Id).ToArray());
        Assert.Null(await repo.GetAsync("wf-нет"));
    }

    private static WorkflowDefinition Workflow(string definitionId, string version) =>
        WorkflowDefinition.Parse(JsonNode.Parse($$"""
            { "schemaVersion": "1.0",
              "metadata": { "id": "{{definitionId}}", "name": "Сценарий", "version": "{{version}}" },
              "graph": {
                "nodes": [
                  { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
                  { "id": "gen", "type": "TST.Gen", "version": "1.0.0", "config": { "count": 2 } }
                ],
                "edges": [ { "from": "start", "to": "gen" } ] } }
            """)!.AsObject());

    // ── конвейерные порты (§12/§9) ────────────────────────────────────────────────────

    [Fact]
    public async Task CheckpointStore_persists_refs()
    {
        var store = new DbCheckpointStore(Options);
        await store.SaveAsync(new BlockCheckpoint(
            "run-cp", "gen", "TST.Gen", 1, "run:run-cp/block:gen", DateTimeOffset.UtcNow));

        await using var db = CreateContext();
        var row = Assert.Single(db.Checkpoints.AsNoTracking().ToList());
        Assert.Equal("run-cp", row.RunId);
        Assert.Equal("run:run-cp/block:gen", row.ResultRef);
    }

    [Fact]
    public async Task IdempotencyStore_roundtrips_pending_and_succeeded_with_result()
    {
        var store = new DbIdempotencyStore(Options);
        await store.SetPendingAsync("key-1");
        var pending = await store.GetAsync("key-1");
        Assert.NotNull(pending);
        Assert.Equal("pending", pending.Status);

        var result = new BlockResult(
            new Dictionary<string, List<Item>>
            {
                ["main"] = [new Item(new JsonObject { ["ok"] = true })
                {
                    BinaryRefs = ["bin://t1/x"],
                    Lineage = [new LineageEntry("gen", "main")],
                }],
            },
            BlockOutcome.Ok,
            "ext-7");
        await store.SetSucceededAsync("key-1", result);

        var succeeded = await store.GetAsync("key-1");
        Assert.NotNull(succeeded);
        Assert.Equal("succeeded", succeeded.Status);
        Assert.Equal("ext-7", succeeded.ExternalId);
        var items = succeeded.Result!.EffectivePorts["main"];
        Assert.Single(items);
        Assert.True((bool)items[0].Json["ok"]!);
        Assert.Equal("bin://t1/x", items[0].BinaryRefs.Single());
        Assert.Equal("gen", items[0].Lineage.Single().BlockId);

        // ключ стабилен между операциями (§9)
        await store.SetPendingAsync("key-1");
        Assert.Equal("succeeded", (await store.GetAsync("key-1"))!.Status);
    }

    [Fact]
    public async Task IdempotencyStore_try_claim_is_atomic()
    {
        // B5 (аудит 2026-12-29): атомарный claim — INSERT «если ключ свободен»;
        // второй параллельный run с тем же ключом не проходит
        var store = new DbIdempotencyStore(Options);
        Assert.True(await store.TryClaimAsync("key-claim"));
        Assert.False(await store.TryClaimAsync("key-claim"));   // pending первого исполнителя
        Assert.Equal("pending", (await store.GetAsync("key-claim"))!.Status);

        await store.SetSucceededAsync("key-claim", new BlockResult());
        Assert.False(await store.TryClaimAsync("key-claim"));   // succeeded — тоже занят

        // свободный ключ — claim проходит
        Assert.True(await store.TryClaimAsync("key-claim-2"));
    }

    [Fact]
    public async Task EffectJournal_writes_intent_completes_and_fails()
    {
        var journal = new DbEffectJournal(Options);
        var intentId = await journal.WriteIntentAsync(new EffectIntent(
            "run-e", "send", "SND.EmailSend", "t1", "key-e", "отправка письма"));
        await journal.CompleteAsync(intentId, "ext-1");
        var failedId = await journal.WriteIntentAsync(new EffectIntent(
            "run-e", "retry", "SND.EmailSend", "t1", "key-f", "повтор"));
        await journal.FailAsync(failedId, "SMTP_DOWN");

        await using var db = CreateContext();
        var rows = db.EffectJournal.AsNoTracking().OrderBy(r => r.Id).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal("completed", rows.Single(r => r.Id == intentId).Status);
        Assert.Equal("SMTP_DOWN", rows.Single(r => r.Id == failedId).ErrorCode);
    }

    // ── креды (§7, write-only) ────────────────────────────────────────────────

    [Fact]
    public async Task CredentialHub_is_write_only_and_per_tenant()
    {
        var options = new CredentialHubOptions { MasterKeyBase64 = Convert.ToBase64String(new byte[32]) };
        var hubA = new DbCredentialHub(Options, "tenant-a", options);
        var hubB = new DbCredentialHub(Options, "tenant-b", options);

        await hubA.UpsertAsync("smtp", "httpBasic", new Dictionary<string, string>
        {
            ["login"] = "u", ["password"] = "p",
        });
        await hubB.UpsertAsync("smtp", "apiKey", new Dictionary<string, string> { ["key"] = "b" });

        // список — только идентификаторы/типы, значения недоступны (write-only)
        var listA = await hubA.ListAsync();
        var listedA = Assert.IsType<CredentialDescriptor>(Assert.Single(listA));
        Assert.Equal("smtp", listedA.Id);
        Assert.Equal("httpBasic", listedA.Kind);

        var resolved = await hubA.ResolveAsync("cred://smtp");
        Assert.Equal("u", resolved["login"]);
        Assert.Equal("p", resolved["password"]);

        // изоляция тенантов: одно имя — разные креды, чужие не видны
        var resolvedB = await hubB.ResolveAsync("cred://smtp");
        Assert.Equal("apiKey", resolvedB.Kind);
        Assert.Equal("b", resolvedB["key"]);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => hubB.ResolveAsync("cred://nope"));

        await hubA.DeleteAsync("smtp");
        Assert.Empty((await hubA.ListAsync()));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => hubA.ResolveAsync("cred://smtp"));
    }

    // ── binary (§1.3: в БД только ссылки) ────────────────────────────────────────────────

    [Fact]
    public async Task BinaryStore_keeps_bytes_on_disk_and_refs_in_db()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ffbin-{Guid.NewGuid():N}.db");
        var store = new DbBinaryStore(Options, "t1", dir);
        var payload = "hello flowforge"u8.ToArray();

        string reference;
        await using (var stream = new MemoryStream(payload))
        {
            reference = await store.PutAsync(stream, "text/plain", CancellationToken.None);
        }

        Assert.StartsWith("bin://t1/", reference);
        await using var read = await store.GetAsync(reference, CancellationToken.None);
        using var memory = new MemoryStream();
        await read.CopyToAsync(memory);
        Assert.Equal(payload, memory.ToArray());

        var isolated = new DbBinaryStore(Options, "t2", dir);
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => isolated.GetAsync(reference, CancellationToken.None));

        await store.DeleteAsync(reference, CancellationToken.None);
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => store.GetAsync(reference, CancellationToken.None));
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task AuditSink_appends_immutable_entries()
    {
        var sink = new DbAuditSink(Options);
        await sink.AuditAsync(new AuditEntry(
            "t1", "run-a", "send", "SND.EmailSend", "block.failed", "user-1", "SMTP_DOWN",
            DateTimeOffset.UtcNow));

        await using var db = CreateContext();
        var row = Assert.Single(db.AuditLog.AsNoTracking().ToList());
        Assert.Equal("block.failed", row.Action);
        Assert.Equal("SMTP_DOWN", row.ErrorCode);
        Assert.Equal("SND.EmailSend", row.BlockType);
    }

    [Fact]
    public void Dictionary_tables_accept_crud()
    {
        using var db = CreateContext();
        db.Tenants.Add(new TenantEntity { Id = "t1", Name = "Основной", CreatedAt = DateTime.UtcNow });
        db.Users.Add(new UserEntity { Id = "u1", TenantId = "t1", Login = "admin", DisplayName = "Админ", CreatedAt = DateTime.UtcNow });
        db.Projects.Add(new ProjectEntity { Id = "p1", TenantId = "t1", Name = "Проект", CreatedAt = DateTime.UtcNow });
        db.Tags.Add(new TagEntity { TenantId = "t1", Name = "etalon" });
        db.Variables.Add(new VariableEntity { Id = "v1", TenantId = "t1", Scope = "project", Name = "region", Value = "ru", UpdatedAt = DateTime.UtcNow });
        db.Schedules.Add(new ScheduleEntity { Id = "s1", TenantId = "t1", WorkflowId = "wf-a", Cron = "0 6 * * *" });
        db.WebhookRoutes.Add(new WebhookRouteEntity { Id = "w1", TenantId = "t1", WorkflowId = "wf-a", Path = "/hooks/in", Method = "POST" });
        // M7 (§13): политика доступа роли к блокам
        db.RoleAccess.Add(new RoleAccessEntity
        {
            TenantId = "t1", Role = "editor", PolicyJson = """{"allowAllBlocks":true}""",
            UpdatedBy = "admin", UpdatedAt = DateTime.UtcNow,
        });
        db.SaveChanges();

        Assert.Equal(FlowForgeDbContext.TableCount, db.Model.GetEntityTypes().Count());
        Assert.Single(db.Tenants.AsNoTracking().ToList());
        Assert.Single(db.Schedules.AsNoTracking().ToList());
        Assert.Single(db.WebhookRoutes.AsNoTracking().ToList());
        var policy = Assert.Single(db.RoleAccess.AsNoTracking().ToList());
        Assert.Equal("editor", policy.Role);
        Assert.Contains("allowAllBlocks", policy.PolicyJson);
    }

    // ── тикеты форм/согласований (§4.16, follow-up D / ADR-0009) ───────────────────────────

    [Fact]
    public async Task FormTicketStore_roundtrips_and_is_single_use()
    {
        var store = new DbFormTicketStore(Options, "t1", "secret-1");

        var issued = await store.IssueAsync(Ticket("tok-rt"));
        Assert.NotEqual("", issued.Signature);                       // подпись выдана
        Assert.True(store.VerifySignature(issued));

        var loaded = await store.GetAsync("tok-rt");
        Assert.NotNull(loaded);
        Assert.Equal("Заявка", loaded!.Title);
        Assert.Equal("E-mail", loaded.Fields[0].Label);                 // поля пережили JSON-раундтрип
        Assert.Equal(issued.Signature, loaded.Signature);              // пересчитана тем же секретом

        var found = await store.FindAsync("run-x", "form:n");        // движок ищет активную карточку
        Assert.NotNull(found);
        Assert.Equal("tok-rt", found!.Token);

        var consumed = await store.ConsumeAsync("tok-rt");
        Assert.NotNull(consumed);
        Assert.True(consumed!.Used);                                 // single-use: строка погашена
        Assert.Null(await store.FindAsync("run-x", "form:n"));      // погашенная не находится
        Assert.True((await store.GetAsync("tok-rt"))!.Used);         // GetAsync всё ещё читает строку

        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => store.AppendDecisionAsync("tok-missing", new JsonObject { ["decision"] = "x", ["by"] = "y" }));
    }

    [Fact]
    public async Task FormTicketStore_collects_quorum_decisions_and_rejects_duplicates()
    {
        var store = new DbFormTicketStore(Options, "t1", "secret-1");
        await store.IssueAsync(new FormTicket(
            "tok-quorum", "", "wf-a", "run-a", "appr", "approval:appr", "approval", "Оплата",
            [], ["approve", "reject"], 2, [], false, DateTimeOffset.UtcNow.AddHours(24)));

        await store.AppendDecisionAsync("tok-quorum", new JsonObject
        {
            ["decision"] = "approve", ["by"] = "boss1",
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.AppendDecisionAsync(
            "tok-quorum", new JsonObject { ["decision"] = "approve", ["by"] = "boss1" }));   // дубль голосующего

        var ticket = await store.GetAsync("tok-quorum");
        Assert.Single(ticket!.Decisions);                            // дубль не записан

        await store.AppendDecisionAsync("tok-quorum", new JsonObject
        {
            ["decision"] = "approve", ["by"] = "boss2",
        });
        ticket = await store.GetAsync("tok-quorum");
        Assert.Equal(2, ticket!.Decisions.Count);                    // кворум собран — решения в БД
        Assert.Equal("boss2", ticket.Decisions[1]["by"]?.ToString());
    }

    [Fact]
    public async Task FormTicketStore_falls_back_to_memory_on_legacy_schema()
    {
        // БД до follow-up D: таблицы form_tickets нет → деградация до in-memory
        using (var db = CreateContext())
        {
            db.Database.ExecuteSqlRaw("DROP TABLE form_tickets");
        }

        var store = new DbFormTicketStore(Options, "t1", "secret-1");
        Assert.Equal("db", store.StorageMode);

        var issued = await store.IssueAsync(Ticket("tok-legacy"));
        Assert.Equal("fallback", store.StorageMode);
        Assert.NotNull(await store.GetAsync(issued.Token));
        var consumed = await store.ConsumeAsync(issued.Token);
        Assert.True(consumed!.Used);
    }

    [Fact]
    public async Task FormTicketStore_purges_expired_tickets_on_issue()
    {
        var store = new DbFormTicketStore(Options, "t1", "secret-1");
        await store.IssueAsync(Ticket("tok-exp", DateTimeOffset.UtcNow.AddSeconds(-1)));   // уже истёк
        await store.IssueAsync(Ticket("tok-fresh"));

        Assert.Null(await store.GetAsync("tok-exp"));               // истёкший удалён при выдаче нового
        Assert.NotNull(await store.GetAsync("tok-fresh"));
    }

    private static FormTicket Ticket(string token, DateTimeOffset? expiresAt = null) => new(
        token, "", "wf-f", "run-x", "n", "form:n", "form", "Заявка",
        [new FormField("email", "E-mail", "email", true)],
        [], 1, [], false, expiresAt ?? DateTimeOffset.UtcNow.AddHours(24));

    // ── флагман: durable resume через границы экземпляров движка ───────────────────────

    private sealed class GenBlock : IBlock
    {
        public string TypeId => "TST.Gen";
        public string Version => "1.0.0";
        public BlockSchema Schema => new(TypeId, Version, []);
        public int Invocations { get; private set; }

        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        {
            Invocations++;
            var count = ctx.Config.Get<int?>("count") ?? 1;
            return Task.FromResult(new BlockResult(
                new Dictionary<string, List<Item>>
                {
                    ["main"] = [.. Enumerable.Range(0, count).Select(i => new Item(new JsonObject { ["n"] = i }))],
                }));
        }
    }

    private sealed class FlakyBlock : IBlock
    {
        public int Calls { get; private set; }
        public string TypeId => "TST.Flaky";
        public string Version => "1.0.0";
        public BlockSchema Schema => new(TypeId, Version, []);

        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        {
            Calls++;
            if (Calls <= (ctx.Config.Get<int?>("failFirstN") ?? 0))
                throw new InvalidOperationException("сбой по плану");
            return Task.FromResult(new BlockResult(
                new Dictionary<string, List<Item>> { ["main"] = [.. ctx.Input.Items] }));
        }
    }

    private sealed class SideEffectBlock : IBlock
    {
        public List<string> Effects { get; } = [];
        public string TypeId => "TST.SideEffect";
        public string Version => "1.0.0";
        public BlockSchema Schema => new(TypeId, Version, []);

        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        {
            lock (Effects)
            {
                foreach (var item in ctx.Input.Items)
                    Effects.Add($"fx:{item.Json["n"] ?? item.Json["x"]}");
            }

            return Task.FromResult(new BlockResult(
                new Dictionary<string, List<Item>> { ["main"] = [.. ctx.Input.Items] }));
        }
    }

    private sealed class FakePorts : ICredentialResolver, IBinaryStore, IDbProviderFactory, IHttpClientFactory
    {
        public Task<ResolvedCredential> ResolveAsync(string credentialRef, CancellationToken ct)
            => throw new InvalidOperationException("нет кредов в тесте");
        public Task<string> PutAsync(Stream stream, string? contentType, CancellationToken ct) => throw new InvalidOperationException();
        public Task<Stream> GetAsync(string reference, CancellationToken ct) => throw new InvalidOperationException();
        public Task DeleteAsync(string reference, CancellationToken ct) => Task.CompletedTask;
        public System.Data.Common.DbConnection Create(string provider, string connectionString) => throw new InvalidOperationException();
        public HttpClient CreateClient(string name) => throw new InvalidOperationException();
    }

    /// <summary>Харнесс движка: DI + тест-блоки; state — только в БД (DbRunStore).</summary>
    private sealed class EngineHarness : IDisposable
    {
        public required RunExecutor Executor { get; init; }
        public required ServiceProvider Provider { get; init; }
        public required SideEffectBlock Effects { get; init; }
        public required FlakyBlock Flaky { get; init; }

        public void Dispose() => Provider.Dispose();
    }

    private EngineHarness CreateEngine(int flakyFailFirstN)
    {
        var effects = new SideEffectBlock();
        var flaky = new FlakyBlock();
        var services = new ServiceCollection();
        services.AddSingleton<ICredentialResolver, FakePorts>();
        services.AddSingleton<IBinaryStore, FakePorts>();
        services.AddSingleton<IDbProviderFactory, FakePorts>();
        services.AddSingleton<IHttpClientFactory, FakePorts>();
        services.AddBlockPipeline(p => { });
        services.AddBlockRegistry();
        services.AddSingleton<IBlock>(effects);
        services.AddSingleton<IBlock>(flaky);
        services.AddSingleton<IBlock>(new StartBlock());
        var provider = services.BuildServiceProvider();
        var executor = new RunExecutor(
            provider.GetRequiredService<BlockRegistry>(),
            provider.GetRequiredService<BlockPipeline>(),
            provider,
            new DbRunStore(Options),
            new DbCheckpointStore(Options),
            new DbWorkflowRepository(Options));
        _ = flakyFailFirstN; // семантика сбоя задаётся конфигом узла в DSL
        return new EngineHarness
        {
            Executor = executor, Provider = provider, Effects = effects, Flaky = flaky,
        };
    }

    [Fact]
    public async Task Durable_resume_survives_engine_restart()
    {
        var workflow = WorkflowDefinition.Parse(JsonNode.Parse("""
            { "schemaVersion": "1.0",
              "metadata": { "id": "wf-durable", "name": "Durable", "version": "1.0.0" },
              "graph": {
                "nodes": [
                  { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
                  { "id": "a", "type": "TST.SideEffect", "version": "1.0.0" },
                  { "id": "b", "type": "TST.Flaky", "version": "1.0.0", "config": { "failFirstN": 1 } },
                  { "id": "c", "type": "TST.SideEffect", "version": "1.0.0" }
                ],
                "edges": [
                  { "from": "start", "to": "a" }, { "from": "a", "to": "b" }, { "from": "b", "to": "c" }
                ] } }
            """)!.AsObject());
        await new DbWorkflowRepository(Options).SaveAsync(workflow);

        // экземпляр 1: сбой на b после коммита a (эффект a зафиксирован)
        string runId;
        EngineHarness first;
        using (first = CreateEngine(1))
        {
            var failed = await first.Executor.ExecuteAsync(workflow);
            Assert.Equal(RunStatus.Failed, failed.Status);
            runId = failed.RunId;
            Assert.Equal(new[] { "fx:" }, first.Effects.Effects.ToArray());   // узел a
        }

        var store = new DbRunStore(Options);
        var stored = await store.GetAsync(runId);
        Assert.NotNull(stored);
        Assert.Equal(RunStatus.Failed, stored.Status);   // состояние пережило "перезапуск"

        // экземпляр 2 — новый движок, flaky "восстановился" (failFirstN=0 в этой конфигурации)
        var recovered = WorkflowDefinition.Parse(JsonNode.Parse("""
            { "schemaVersion": "1.0",
              "metadata": { "id": "wf-durable", "name": "Durable", "version": "1.0.0" },
              "graph": {
                "nodes": [
                  { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
                  { "id": "a", "type": "TST.SideEffect", "version": "1.0.0" },
                  { "id": "b", "type": "TST.Flaky", "version": "1.0.0", "config": { "failFirstN": 0 } },
                  { "id": "c", "type": "TST.SideEffect", "version": "1.0.0" }
                ],
                "edges": [
                  { "from": "start", "to": "a" }, { "from": "a", "to": "b" }, { "from": "b", "to": "c" }
                ] } }
            """)!.AsObject());
        await new DbWorkflowRepository(Options).SaveAsync(recovered);

        using (var second = CreateEngine(0))
        {
            var resumed = await second.Executor.ResumeAsync(runId);
            Assert.Equal(RunStatus.Succeeded, resumed.Status);
            Assert.Equal(new[] { "fx:" }, second.Effects.Effects.ToArray()); // только узел c
            Assert.Equal(1, second.Flaky.Calls);                              // b — одна попытка
            Assert.Contains(resumed.Events, e => e.Type == "run.resumed");
        }
    }

    private sealed class StartBlock : IBlock
    {
        public string TypeId => "FLW.Start";
        public string Version => "1.0.0";
        public BlockSchema Schema => new(TypeId, Version, []);

        public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        {
            if (ctx.Input.Items.Count > 0)
                return Task.FromResult(new BlockResult(
                    new Dictionary<string, List<Item>> { ["main"] = [.. ctx.Input.Items] }));
            return Task.FromResult(new BlockResult(
                new Dictionary<string, List<Item>> { ["main"] = [new Item([])] }));
        }
    }
}
