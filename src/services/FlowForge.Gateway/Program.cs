using System.Text.Json;
using System.Text.Json.Nodes;
using FlowForge.Storage;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Expressions;
using FlowForge.Gateway;
using FlowForge.GraphEngine;
using FlowForge.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Scalar.AspNetCore;

// FlowForge.Gateway — co-host M1 (§8): REST /api/v1 (§14) + SignalR /hubs/runs + Scheduler TIM-01.
// YARP-выделение границы — M2; контракты остаются хостинг-независимыми.

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

builder.Services.AddHealthChecks();
builder.Services.AddFlowForgeTelemetry();   // §11 M5.2a: OTel трейсы/метрики (OTLP по env)
builder.Services.AddSignalR();
builder.Services.AddOpenApi();   // §18-10: OpenAPI-документ /openapi/v1.json
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyHeader().AllowAnyMethod().AllowAnyOrigin()));

// persister первым: TryAdd сохраняет Db-реализации, InMemory-заглушки движка не overrides
builder.Services.AddFlowForgePersistence(o =>
{
    o.Provider = config["FlowForge:Provider"] ?? "sqlite";
    o.ConnectionString = config["FlowForge:ConnectionString"] ?? "Data Source=flowforge-gateway.db";
    o.BinaryDirectory = config["FlowForge:BinaryDirectory"];
});

builder.Services.AddBlockPipeline(p => { });
builder.Services.AddStandardBlocks();          // 45 std + CUSTOM.InnValidator
builder.Services.AddFlowForgeStorage(new StorageOptions   // IFileStorage для FS/ZIP-блоков (M1.2)
{
    FilesRoot = config["FlowForge:StorageRoot"]
        ?? Path.Combine(Path.GetTempPath(), "flowforge-storage"),
});
builder.Services.AddBlockRegistry();
builder.Services.AddSingleton(new ExpressionEngine());   // M6: превью выражений в редакторе (§2, §6)
builder.Services.AddFlowForgeOrchestrator();  // RunExecutor + TryAdd-порты

// креды (write-only §7) как ICredentialResolver для движка + IDb/IHttp dev-порты
builder.Services.AddSingleton(sp => new DbCredentialHub(
    sp.GetRequiredService<DbContextOptions<FlowForgeDbContext>>(),
    config["FlowForge:TenantId"] ?? "default",
    new FlowForge.Credentials.CredentialHubOptions
    {
        MasterKeyBase64 = config["FlowForge:CredentialsMasterKeyBase64"],
    }));
builder.Services.AddSingleton<FlowForge.Blocks.ICredentialResolver>(sp => sp.GetRequiredService<DbCredentialHub>());
builder.Services.TryAddSingleton<FlowForge.Blocks.IPermissionEvaluator, AllowAllPermissionEvaluator>();  // dev-fallback §13; prod-политики — M2+
builder.Services.AddSingleton<FlowForge.Blocks.IDbProviderFactory, ThrowingDbFactory>();
builder.Services.AddSingleton(new InMemoryFormTicketStore(   // формы/согласования §4.16 (M2.4)
    config["FlowForge:FormsSecret"] ?? "flowforge-forms-dev"));
builder.Services.AddSingleton<FlowForge.Blocks.IFormTicketStore>(
    sp => sp.GetRequiredService<InMemoryFormTicketStore>());
builder.Services.AddHttpClient();   // System.Net.Http.IHttpClientFactory для HttpChatStores
builder.Services.AddSingleton<FlowForge.Blocks.IChatSessionStore, HttpChatSessionStore>();   // §8, M3.4 → ChatGateway
builder.Services.AddSingleton<FlowForge.Blocks.IChatNotifier, HttpChatNotifier>();
builder.Services.AddSingleton<FlowForge.Blocks.IVectorStore, InMemoryVectorStore>();   // M3.2
builder.Services.AddSingleton<AgentRegistry>();   // DeviceAgent-и (§8, M4.2): affinity/failover
builder.Services.AddSingleton<IAgentCommandDispatcher, AgentCommandDispatcher>();
if ((config["FlowForge:HardwareMode"] ?? "simulator") == "agent")   // §8: HW через DeviceAgent
    builder.Services.Replace(ServiceDescriptor.Singleton<FlowForge.Blocks.IHardwareGateway, AgentHardwareGateway>());
builder.Services.AddSingleton<FlowForge.Blocks.IHttpClientFactory, ThrowingHttpFactory>();

builder.Services.Replace(ServiceDescriptor.Singleton<IRunStore>(sp =>
    new BroadcastingRunStore(
        sp.GetRequiredService<DbContextOptions<FlowForgeDbContext>>(),
        sp.GetRequiredService<IRunEventNotifier>())));
builder.Services.AddSingleton<IRunEventNotifier, SignalRRunNotifier>();
builder.Services.AddHostedService<SchedulerHostedService>();

var app = builder.Build();
app.MapOpenApi();   // GET /openapi/v1.json
app.MapScalarApiReference();   // GET /scalar — интерактивная документация API (§18-10, ADR-0006)

// схема БД (M1: EnsureCreated; версионные миграции — блок DB-15, M2)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<FlowForgeDbContext>();
    db.Database.EnsureCreated();
}

app.UseCors();
app.UseStaticFiles();   // /editor/index.html — канвас MVP (ADR-0005)

// M6.1 (§6): DevExtreme SPA-клиент /app — собранный client/dist (ADR-0007);
// без пересборки сервера: dist коммитится, сборку проверяет CI-джоба client.
var clientDist = Path.Combine(builder.Environment.ContentRootPath, "..", "..", "..", "client", "dist");
if (Directory.Exists(clientDist))
{
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(clientDist),
        RequestPath = "/app",
    });
    app.MapGet("/app", () => Results.Redirect("/app/index.html"))
       .ExcludeFromDescription();
}

// ── /api/v1 (§14): 14 эндпоинтов M1 ─────────────────────────────────────

var api = app.MapGroup("/api/v1").WithTags("FlowForge v1");

// 1-2. Каталог блоков и справочник сервисов
api.MapGet("/blocks", (BlockRegistry registry) => Results.Ok(registry.List()));
api.MapGet("/health", () => Results.Ok(new { status = "ok", stage = "M5" }));

// 3-4. Проекты
api.MapGet("/projects", async (FlowForgeDbContext db) =>
{
    var list = await db.Projects.OrderBy(p => p.Id).ToListAsync();
    return Results.Ok(list.Select(p => new { p.Id, p.Name, p.Description }));
});
api.MapPost("/projects", async (ProjectDto dto, FlowForgeDbContext db) =>
{
    var entity = new ProjectEntity { Id = dto.Id ?? $"prj-{Guid.NewGuid():N}"[..16], Name = dto.Name, Description = dto.Description ?? "", CreatedAt = DateTime.UtcNow };
    db.Projects.Add(entity);
    await db.SaveChangesAsync();
    return Results.Created($"/api/v1/projects/{entity.Id}", new { entity.Id, entity.Name });
});

// 5-9. Сценарии: список, создание, чтение, новая версия, активация
api.MapGet("/workflows", async (IWorkflowRepository repo) =>
    Results.Ok((await repo.ListAsync()).Select(w => new { w.Id, w.Version, name = w.Metadata.Name })));

api.MapPost("/workflows", async (JsonObject body, IWorkflowRepository repo, BlockRegistry registry) =>
{
    var (definition, error) = ParseWorkflow(body, registry);
    if (definition is null)
        return Results.BadRequest(new { error });
    await repo.SaveAsync(definition);
    return Results.Created($"/api/v1/workflows/{definition.Id}", new { definition.Id, definition.Version });
});


// 22-25. Окружения, Git-синк и шаблоны (§6, M2.5)
var activeEnvironment = config["FlowForge:Environment"] ?? "dev";
var syncDirectory = config["FlowForge:SyncDirectory"]
    ?? Path.Combine(Path.GetTempPath(), "flowforge-sync");
var jsonIndented = new JsonSerializerOptions { WriteIndented = true };

static IReadOnlyList<(string Id, string Title, string Description, JsonObject Dsl)> LoadTemplates()
    => [.. FlowForge.Gateway.Templates.List().Select(t => (t.Id, t.Title, t.Description, t.Dsl))];

api.MapGet("/workflows/{id}/export", async (string id, IWorkflowRepository repo) =>
{
    if (await repo.GetAsync(id) is not { } definition)
        return Results.NotFound(new { error = $"сценарий {id} не найден" });
    var json = definition.ToJson().ToJsonString(jsonIndented);
    return Results.File(
        new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)),
        "application/json", $"{id}.json");
});

api.MapPost("/workflows/import", async (
    JsonObject body, IWorkflowRepository repo, BlockRegistry registry) =>
{
    var (definition, error) = ParseWorkflow(body, registry);
    if (definition is null)
        return Results.BadRequest(new { error });
    await repo.SaveAsync(definition);
    return Results.Created($"/api/v1/workflows/{definition.Id}",
        new { definition.Id, definition.Version, environments = definition.Environments?.Count ?? 0 });
});

api.MapPost("/sync/export", async (IWorkflowRepository repo) =>
{
    Directory.CreateDirectory(syncDirectory);
    var exported = 0;
    foreach (var workflow in await repo.ListAsync())
    {
        var definition = await repo.GetAsync(workflow.Id);
        if (definition is null)
            continue;
        await File.WriteAllTextAsync(
            Path.Combine(syncDirectory, $"{definition.Id}.json"),
            definition.ToJson().ToJsonString(jsonIndented));
        exported++;
    }
    return Results.Ok(new { directory = syncDirectory, exported });
});

api.MapPost("/sync/import", async (IWorkflowRepository repo, BlockRegistry registry) =>
{
    if (!Directory.Exists(syncDirectory))
        return Results.NotFound(new { error = $"синк-каталог {syncDirectory} не существует" });
    var imported = new List<string>();
    var failed = new List<string>();
    foreach (var file in Directory.EnumerateFiles(syncDirectory, "*.json"))
    {
        try
        {
            var body = JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsObject();
            var (definition, error) = ParseWorkflow(body, registry);
            if (definition is null)
            {
                failed.Add($"{Path.GetFileName(file)}: {error}");
                continue;
            }
            await repo.SaveAsync(definition);
            imported.Add(definition.Id);
        }
        catch (Exception ex)
        {
            failed.Add($"{Path.GetFileName(file)}: {ex.Message}");
        }
    }
    return Results.Ok(new { directory = syncDirectory, imported, failed });
});

api.MapGet("/templates", () => Results.Ok(LoadTemplates().Select(t => new
{
    t.Id, t.Title, t.Description,
    nodes = t.Dsl["graph"]!["nodes"]!.AsArray().Count,
})));

api.MapPost("/templates/{id}/instantiate", async (
    string id, JsonObject body, IWorkflowRepository repo, BlockRegistry registry) =>
{
    var template = LoadTemplates().FirstOrDefault(t => t.Id == id);
    if (template.Id is null)
        return Results.NotFound(new { error = $"шаблон {id} не найден" });

    var dsl = template.Dsl.DeepClone().AsObject();
    var metadata = dsl["metadata"]!.AsObject();
    metadata["id"] = body["id"]?.ToString()
        ?? $"{id}-{Guid.NewGuid():N}"[..24];
    if (body["name"]?.ToString() is { } name)
        metadata["name"] = name;
    metadata["description"] = $"Из шаблона {id}";

    var (definition, error) = ParseWorkflow(dsl, registry);
    if (definition is null)
        return Results.BadRequest(new { error });
    await repo.SaveAsync(definition);
    return Results.Created($"/api/v1/workflows/{definition.Id}",
        new { definition.Id, definition.Version, template = id });
});

api.MapGet("/workflows/{id}", async (string id, IWorkflowRepository repo) =>
    await repo.GetAsync(id) is { } definition
        ? Results.Ok(definition.ToJson())
        : Results.NotFound(new { error = $"сценарий {id} не найден" }));

api.MapPut("/workflows/{id}", async (string id, JsonObject body, IWorkflowRepository repo, BlockRegistry registry) =>
{
    var (definition, error) = ParseWorkflow(body, registry);
    if (definition is null)
        return Results.BadRequest(new { error });
    if (definition.Id != id)
        return Results.BadRequest(new { error = "metadata.id не совпадает с путём" });
    await repo.SaveAsync(definition);
    return Results.Ok(new { id, definition.Version });
});

api.MapPost("/workflows/{id}/activate", async (string id, ActivateDto dto, IWorkflowRepository repo) =>
{
    var definition = await repo.GetAsync(id, dto.Version);
    if (definition is null)
        return Results.NotFound(new { error = "версия сценария не найдена" });
    await repo.SaveAsync(definition);   // CurrentVersion = эта версия
    return Results.Ok(new { id, active = definition.Version });
});

// 10-14. Запуски: старт (202 + runId, исполнение в фоне), статус, cancel, resume, креды
api.MapPost("/runs", async (RunRequestDto dto, RunExecutor executor, IWorkflowRepository repo) =>
{
    var definition = await repo.GetAsync(dto.WorkflowId);
    if (definition is null)
        return Results.NotFound(new { error = $"сценарий {dto.WorkflowId} не найден" });

    var runId = $"run-{Guid.NewGuid():N}"[..16];
    _ = Task.Run(async () =>
    {
        try
        {
            await executor.ExecuteAsync(definition, new RunOptions(
                RunId: runId,
                TenantId: dto.TenantId ?? "default",
                UserId: dto.UserId ?? "",
                Params: dto.Params,
                Environment: dto.Environment ?? activeEnvironment));
        }
        catch
        {
            // статус фиксируется в RunState; события уйдут через BroadcastingRunStore
        }
    });
    return Results.Accepted($"/api/v1/runs/{runId}", new { runId, workflowId = dto.WorkflowId });
});

api.MapGet("/runs/{id}", async (string id, IRunStore store) =>
    await store.GetAsync(id) is { } state
        ? Results.Ok(RunResponse.From(state))
        : Results.NotFound(new { error = $"run {id} не найден" }));

api.MapPost("/runs/{id}/cancel", async (string id, RunExecutor executor, IRunStore store) =>
{
    if (await store.GetAsync(id) is null)
        return Results.NotFound(new { error = $"run {id} не найден" });
    await executor.CancelAsync(id);
    return Results.Accepted($"/api/v1/runs/{id}", new { runId = id, action = "cancel" });
});

api.MapPost("/runs/{id}/resume", async (string id, RunExecutor executor, IRunStore store) =>
{
    if (await store.GetAsync(id) is null)
        return Results.NotFound(new { error = $"run {id} не найден" });
    var state = await Task.Run(() => executor.ResumeAsync(id));
    return Results.Ok(RunResponse.From(state));
});

// M6.0: каталог запусков для клиента (§6 «История запусков»: фильтры, пагинация).
// GET /api/v1/runs?workflowId=&status=&page=&pageSize= — сводки по убыванию StartedAt.
api.MapGet("/runs", async (
    HttpContext http, IRunStore store) =>
{
    var q = http.Request.Query;
    var workflowId = q.TryGetValue("workflowId", out var wf) && !string.IsNullOrWhiteSpace(wf) ? wf.ToString() : null;
    var status = q.TryGetValue("status", out var st) && !string.IsNullOrWhiteSpace(st) ? st.ToString() : null;
    int.TryParse(q.TryGetValue("page", out var pg) ? pg : "1", out var page);
    int.TryParse(q.TryGetValue("pageSize", out var ps) ? ps : "25", out var pageSize);
    page = Math.Max(1, page);
    pageSize = Math.Clamp(pageSize, 1, 200);

    var all = await store.ListAsync(workflowId);
    RunStatus? statusFilter = null;
    if (status is not null)
    {
        if (!Enum.TryParse<RunStatus>(status, true, out var parsed))
            return Results.BadRequest(new { error = $"неизвестный статус: {status} (Pending|Running|Succeeded|Failed|Cancelled|Paused)" });
        statusFilter = parsed;
    }

    var query = all.AsEnumerable();
    if (statusFilter is not null)
        query = query.Where(r => r.Status == statusFilter);
    var total = query.Count();
    IReadOnlyList<RunSummary> items = [.. query.OrderByDescending(r => r.StartedAt)
        .Skip((page - 1) * pageSize).Take(pageSize)
        .Select(RunSummary.From)];

    return Results.Ok(new { total, page, pageSize, items });
});

// M6.0: превью выражений редактора (§2/§6): интерполяция {{ }} и полное поле ={{ }},
// контекст редактора: $json (образец) + $vars/$params; секреты — [REDACTED] (Preview).
api.MapPost("/expressions/evaluate", (
    ExpressionEvaluateDto dto, ExpressionEngine engine) =>
{
    if (string.IsNullOrWhiteSpace(dto.Expression))
        return Results.BadRequest(new { error = "expression обязателен" });

    var ctx = new ExpressionContext
    {
        Json = dto.Json?.DeepClone().AsObject(),
        Vars = dto.Vars ?? new Dictionary<string, object?>(),
        Params = dto.Params ?? new Dictionary<string, object?>(),
        WorkflowId = dto.WorkflowId ?? "",
        NodeId = dto.NodeId ?? "",
        Preview = true,   // §7: секреты в предпросмотре не раскрываются
    };

    try
    {
        var result = engine.EvaluateToNode(dto.Expression, ctx);
        return Results.Ok(new { result = JsonNode.Parse(result?.ToJsonString() ?? "null") });
    }
    catch (Exception ex)
    {
        return Results.UnprocessableEntity(new { error = "EXPR_ERROR", message = ex.Message });
    }
});

// M6.0 (§18-27): публичные вебхук-маршруты test/prod. Список маршрутов — из DSL-узлов
// RCV.HttpWebhook (config.path); таблица webhook_routes — PG-схема (M1.3b).
api.MapGet("/webhooks", async (IWorkflowRepository repo) =>
{
    var routes = await ListWebhookRoutesAsync(repo);
    return Results.Ok(routes);
});

api.MapMethods("/webhooks/{route}", [HttpMethods.Get, HttpMethods.Post, HttpMethods.Put, HttpMethods.Patch, HttpMethods.Delete],
    async (string route, HttpContext http, IWorkflowRepository repo, RunExecutor executor, IRunStore store) =>
    await ReceiveWebhookAsync(route, http, repo, executor, store, test: false));

api.MapMethods("/webhooks/test/{route}", [HttpMethods.Get, HttpMethods.Post, HttpMethods.Put, HttpMethods.Patch, HttpMethods.Delete],
    async (string route, HttpContext http, IWorkflowRepository repo, RunExecutor executor, IRunStore store) =>
    await ReceiveWebhookAsync(route, http, repo, executor, store, test: true));

// 15-17. Формы и согласования (§4.16, M2.4): динамические формы (single-use подписанные
// токены) + карточки согласований (quorum) + внешние события WaitEvent
api.MapGet("/forms/{workflowId}/{nodeId}", async (
    string workflowId, string nodeId, IWorkflowRepository repo, InMemoryFormTicketStore forms) =>
{
    var definition = await repo.GetAsync(workflowId);
    var node = definition?.Nodes.FirstOrDefault(n => n.Id == nodeId && n.Type == "INT.FormTrigger");
    if (node is null)
        return Results.NotFound(new { error = $"форма {workflowId}/{nodeId} не найдена" });

    var form = node.Config["form"] as JsonObject;
    var fields = (form?["fields"] as JsonArray)?.Select(f => new FormField(
        f!["name"]!.ToString(),
        f["label"]?.ToString() ?? f["name"]!.ToString(),
        f["type"]?.ToString() ?? "text",
        f["required"]?.GetValue<bool>() == true,
        (f["options"] as JsonArray)?.Select(o => o!.ToString()).ToList())).ToList() ?? [];

    var ticket = await forms.IssueAsync(new FormTicket(
        Token: FormTokenSecurity.NewToken(), Signature: "",
        WorkflowId: workflowId, RunId: null, NodeId: nodeId,
        EventKey: "form:" + nodeId, Kind: "form",
        Title: form?["title"]?.ToString() ?? "Форма",
        Fields: fields, Options: [], Quorum: 1, Decisions: [], Used: false,
        ExpiresAt: DateTimeOffset.UtcNow.AddHours(24)), CancellationToken.None);

    return Results.Ok(new
    {
        title = ticket.Title,
        fields,
        token = ticket.Token,
        signature = ticket.Signature,
        submitUrl = $"/api/v1/forms/{workflowId}/{nodeId}",
    });
});

api.MapPost("/forms/{workflowId}/{nodeId}", async (
    string workflowId, string nodeId, JsonObject body,
    IWorkflowRepository repo, RunExecutor executor, InMemoryFormTicketStore forms) =>
{
    var token = body["token"]?.ToString();
    var answers = body["answers"] as JsonObject;
    if (token is null || answers is null)
        return Results.BadRequest(new { error = "нужны token и answers" });

    var ticket = await forms.GetAsync(token);
    if (ticket is null)
        return Results.NotFound(new { error = "токен формы не найден" });
    if (!forms.VerifySignature(ticket))
        return Results.BadRequest(new { error = "подпись токена не сходится" });
    if (ticket.Used)
        return Results.BadRequest(new { error = "токен уже использован (single-use)" });
    if (ticket.ExpiresAt < DateTimeOffset.UtcNow)
        return Results.BadRequest(new { error = "срок жизни токена истёк" });
    await forms.ConsumeAsync(token);

    var definition = await repo.GetAsync(workflowId);
    if (definition is null)
        return Results.NotFound(new { error = $"сценарий {workflowId} не найден" });

    answers["form"] = new JsonObject { ["workflowId"] = workflowId, ["nodeId"] = nodeId };
    var runId = $"run-{Guid.NewGuid():N}"[..16];
    _ = Task.Run(async () =>
    {
        try
        {
            await executor.ExecuteAsync(definition, new RunOptions(
                RunId: runId, Trigger: answers));
        }
        catch
        {
            // статус фиксируется в RunState; события уйдут через BroadcastingRunStore
        }
    });
    return Results.Accepted($"/api/v1/runs/{runId}", new { runId, workflowId });
});

api.MapGet("/approvals/{token}", async (string token, InMemoryFormTicketStore forms) =>
{
    var ticket = await forms.GetAsync(token);
    if (ticket is null)
        return Results.NotFound(new { error = "карточка не найдена" });
    return Results.Ok(new
    {
        ticket.Title,
        ticket.Options,
        ticket.Quorum,
        collected = ticket.Decisions.Count,
        decisions = ticket.Decisions.Select(d => new
        {
            decision = d["decision"]?.ToString(),
            by = d["by"]?.ToString(),
        }),
        ticket.ExpiresAt,
        used = ticket.Used,
    });
});

api.MapPost("/approvals/{token}", async (
    string token, JsonObject body, RunExecutor executor, InMemoryFormTicketStore forms) =>
{
    var ticket = await forms.GetAsync(token);
    if (ticket is null)
        return Results.NotFound(new { error = "карточка не найдена" });
    if (!forms.VerifySignature(ticket))
        return Results.BadRequest(new { error = "подпись токена не сходится" });
    if (ticket.Used)
        return Results.BadRequest(new { error = "кворум собран, карточка закрыта" });
    var decision = body["decision"]?.ToString();
    if (decision is null || !ticket.Options.Contains(decision))
        return Results.BadRequest(new
        {
            error = $"решение должно быть одним из: {string.Join(", ", ticket.Options)}",
        });

    var record = new JsonObject
    {
        ["decision"] = decision,
        ["by"] = body["by"]?.ToString() ?? "anonymous",
    };
    if (body["comment"] is { } comment)
        record["comment"] = comment.DeepClone();
    try
    {
        await forms.AppendDecisionAsync(token, record);
    }
    catch (InvalidOperationException ex)
    {
        return Results.Conflict(new { error = ex.Message });
    }

    if (ticket.Decisions.Count < ticket.Quorum)
        return Results.Ok(new
        {
            status = "waiting",
            collected = ticket.Decisions.Count,
            quorum = ticket.Quorum,
        });

    var state = await executor.ResumeAsync(ticket.RunId!, record);   // движок читает тикет
    await forms.ConsumeAsync(token);   // single-use: гасим после возобновления
    return Results.Ok(RunResponse.From(state));
});

api.MapPost("/runs/{id}/events", async (
    string id, JsonObject body, RunExecutor executor, IRunStore store) =>
{
    var state = await store.GetAsync(id);
    if (state is null)
        return Results.NotFound(new { error = $"run {id} не найден" });
    if (state.Status != RunStatus.Paused || state.WaitingNode is null)
        return Results.Conflict(new { error = $"run {id} не ожидает внешних событий (статус {state.Status})" });
    if (body["eventKey"]?.ToString() is { } key && key != state.WaitingEventKey)
        return Results.Conflict(new
        {
            error = $"run {id} ждёт событие «{state.WaitingEventKey}», пришло «{key}»",
        });

    var resumed = await executor.ResumeAsync(id, body);
    return Results.Ok(RunResponse.From(resumed));
});


// 13-14. Креды: write-only (§7)
api.MapPut("/credentials/{id}", async (string id, CredentialDto dto, DbCredentialHub hub) =>
{
    var descriptor = await hub.UpsertAsync(id, dto.Kind, dto.Fields);
    return Results.Ok(new { descriptor.Id, descriptor.Kind, descriptor.UpdatedAt });
});
api.MapGet("/credentials", async (DbCredentialHub hub) =>
    Results.Ok(await hub.ListAsync()));

app.MapHub<RunsHub>(RunsHub.Route);   // чаты: /hubs/chat — в FlowForge.ChatGateway
app.MapHub<AgentHub>(AgentHub.Route);   // DeviceAgent reverse-tunnel (§8, M4.2)

// M3.4 (§8): чаты — в сервисе FlowForge.ChatGateway; движок работает через
// контракты SDK (HttpChatSessionStore/HttpChatNotifier). Внутренняя поверхность:
app.MapGet("/internal/chat-triggers/{workflowId}/{nodeId}", async (
    string workflowId, string nodeId, IWorkflowRepository repo) =>
{
    var definition = await repo.GetAsync(workflowId);
    return definition?.Nodes.FirstOrDefault(n => n.Id == nodeId && n.Type == "INT.ChatTrigger") is null
        ? Results.NotFound(new { error = $"чат {workflowId}/{nodeId} не найден" })
        : Results.Ok(new { ok = true });
}).AllowAnonymous();

app.MapPost("/internal/chat-runs", async (
    JsonObject body, IWorkflowRepository repo, RunExecutor executor,
    FlowForge.Blocks.IChatSessionStore chats) =>
{
    var workflowId = body["workflowId"]?.ToString();
    var nodeId = body["nodeId"]?.ToString();
    var sessionId = body["sessionId"]?.ToString();
    var text = body["text"]?.ToString();
    if (string.IsNullOrWhiteSpace(workflowId)
        || string.IsNullOrWhiteSpace(nodeId)
        || string.IsNullOrWhiteSpace(sessionId)
        || string.IsNullOrWhiteSpace(text))
        return Results.BadRequest(new { error = "нужны workflowId, nodeId, sessionId, text" });

    var definition = await repo.GetAsync(workflowId);
    if (definition?.Nodes.FirstOrDefault(n => n.Id == nodeId && n.Type == "INT.ChatTrigger") is null)
        return Results.NotFound(new { error = $"чат {workflowId}/{nodeId} не найден" });
    if (await chats.GetAsync(sessionId) is null)   // сессии — в ChatGateway (§8)
        return Results.NotFound(new { error = $"чат-сессия {sessionId} не найдена" });

    var trigger = new JsonObject
    {
        ["sessionId"] = sessionId,
        ["workflowId"] = workflowId,
        ["nodeId"] = nodeId,
        ["role"] = "user",
        ["text"] = text,
    };
    var runId = $"run-{Guid.NewGuid():N}"[..16];
    _ = Task.Run(async () =>
    {
        try
        {
            await executor.ExecuteAsync(definition, new RunOptions(
                RunId: runId, Trigger: trigger));
        }
        catch
        {
            // статус фиксируется в RunState; события уйдут через BroadcastingRunStore
        }
    });
    return Results.Accepted($"/api/v1/runs/{runId}", new { runId, sessionId });
}).AllowAnonymous();

app.MapGet("/healthz", () => Results.Ok(new { service = "FlowForge.Gateway", stage = "M5" }));

await app.RunAsync();

static (WorkflowDefinition? Definition, string? Error) ParseWorkflow(JsonObject body, BlockRegistry registry)
{
    try
    {
        var definition = WorkflowDefinition.Parse(body);
        new WorkflowGraph(definition.Nodes, definition.Edges).ValidateBlocks(registry, definition.Id);
        return (definition, null);
    }
    catch (Exception ex)
    {
        return (null, ex.Message);
    }
}

// M6.0 (§18-27): маршруты вебхуков из DSL (RCV.HttpWebhook.config.path) — без отдельной таблицы.
static async Task<IReadOnlyList<WebhookRouteDto>> ListWebhookRoutesAsync(IWorkflowRepository repo)
{
    var routes = new List<WebhookRouteDto>();
    foreach (var wf in await repo.ListAsync())
    {
        foreach (var node in wf.Nodes.Where(n => n.Type == "RCV.HttpWebhook"))
        {
            var path = node.Config["path"]?.ToString();
            if (string.IsNullOrWhiteSpace(path))
                continue;
            routes.Add(new WebhookRouteDto(
                path,
                wf.Id,
                node.Id,
                node.Config["method"]?.ToString() ?? "POST",
                node.Config["responseMode"]?.ToString() ?? "lastNode"));
        }
    }
    return routes;
}

// M6.0: приём внешнего вебхука: {route} (prod) / test/{route} (§18-27: раздельные URL).
static async Task<IResult> ReceiveWebhookAsync(
    string route, HttpContext http, IWorkflowRepository repo, RunExecutor executor,
    IRunStore store, bool test)
{
    var routes = await ListWebhookRoutesAsync(repo);
    var match = routes.FirstOrDefault(r => r.Route.Equals(route, StringComparison.OrdinalIgnoreCase));
    if (match is null)
        return Results.NotFound(new { error = $"вебхук-маршрут «{route}» не найден" });

    var definition = await repo.GetAsync(match.WorkflowId);
    if (definition is null)
        return Results.NotFound(new { error = $"сценарий {match.WorkflowId} не найден" });

    string? raw = null;
    var hasBody = !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method);
    if (hasBody)
        using (var reader = new StreamReader(http.Request.Body))
            raw = await reader.ReadToEndAsync();

    JsonNode? parsedBody = null;
    if (!string.IsNullOrWhiteSpace(raw))
    {
        try { parsedBody = JsonNode.Parse(raw); }
        catch (JsonException) { parsedBody = JsonValue.Create(raw); }
    }

    var trigger = new JsonObject
    {
        ["mode"] = test ? "test" : "prod",
        ["method"] = http.Request.Method,
        ["route"] = route,
        ["query"] = JsonSerializer.SerializeToNode(
            http.Request.Query.ToDictionary(kv => kv.Key, kv => kv.Value.ToString())),
        ["headers"] = JsonSerializer.SerializeToNode(
            http.Request.Headers.ToDictionary(kv => kv.Key, kv => kv.Value.ToString())),
        ["body"] = parsedBody?.DeepClone(),
    };

    var runId = $"run-{Guid.NewGuid():N}"[..16];
    _ = Task.Run(() => executor.ExecuteAsync(definition, new RunOptions(
        RunId: runId,
        Trigger: trigger,
        InitialItems: parsedBody is JsonObject json
            ? [new FlowForge.Blocks.Item(json)]
            : [])));

    if (match.ResponseMode == "onReceived")
        return Results.Accepted($"/api/v1/runs/{runId}", new { runId, mode = match.ResponseMode, test });

    // lastNode/responseNode: дождаться завершения и отдать сводку последнего выхода (§4.16)
    for (var i = 0; i < 300; i++)   // ≤30 c
    {
        var state = await store.GetAsync(runId);
        if (state?.Status is RunStatus.Succeeded or RunStatus.Failed or RunStatus.Cancelled)
        {
            var last = state.NodeStates.Values
                .Where(n => n.Outputs.Count > 0)
                .OrderByDescending(n => n.FinishedAt)
                .FirstOrDefault();
            return Results.Ok(new
            {
                runId,
                mode = match.ResponseMode,
                test,
                status = state.Status.ToString(),
                output = last?.Outputs.Values.SelectMany(v => v).LastOrDefault()?.ToJsonString() ?? "{}",
            });
        }
        await Task.Delay(100);
    }
    return Results.Accepted($"/api/v1/runs/{runId}", new { runId, mode = match.ResponseMode, test, note = "timeout: run ещё выполняется" });
}

public sealed record ProjectDto(string? Id, string Name, string? Description);
public sealed record ActivateDto(string? Version);
public sealed record RunRequestDto(
    string WorkflowId, string? TenantId, string? UserId,
    Dictionary<string, object?>? Params,
    string? Environment = null);

// M6.0: DTO клиента
public sealed record ExpressionEvaluateDto(
    string Expression,
    JsonObject? Json,
    Dictionary<string, object?>? Vars,
    Dictionary<string, object?>? Params,
    string? WorkflowId = null,
    string? NodeId = null);
public sealed record WebhookRouteDto(
    string Route, string WorkflowId, string NodeId, string Method, string ResponseMode);
public sealed record RunSummary(
    string RunId, string WorkflowId, string WorkflowName, string Status,
    DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string? Error,
    int NodesTotal, int NodesSucceeded, int NodesFailed)
{
    public static RunSummary From(RunState s) => new(
        s.RunId, s.WorkflowId, s.WorkflowName, s.Status.ToString(),
        s.StartedAt, s.FinishedAt, s.Error,
        s.NodeStates.Count,
        s.NodeStates.Values.Count(n => n.Status == NodeStatus.Succeeded),
        s.NodeStates.Values.Count(n => n.Status == NodeStatus.Failed));
}
public sealed record CredentialDto(
    string Kind, IReadOnlyDictionary<string, string> Fields);

public sealed record RunResponse(
    string RunId, string WorkflowId, string Status, string? Error,
    IReadOnlyList<NodeResponse> Nodes, IReadOnlyList<EventResponse> Events)
{
    public static RunResponse From(RunState s) => new(
        s.RunId, s.WorkflowId, s.Status.ToString(), s.Error,
        [.. s.NodeStates.Values.OrderBy(n => n.NodeId, StringComparer.Ordinal).Select(n => new NodeResponse(
            n.NodeId, n.Status.ToString(), n.Attempt, n.Error,
            n.Outputs.ToDictionary(kv => kv.Key, kv => kv.Value.Count)))],
        [.. s.Events.Select(e => new EventResponse(e.At, e.Type, e.NodeId, e.Message))]);
}

public sealed record NodeResponse(
    string NodeId, string Status, int Attempt, string? Error,
    IReadOnlyDictionary<string, int> Ports);
public sealed record EventResponse(DateTimeOffset At, string Type, string? NodeId, string Message);

public partial class Program { }
