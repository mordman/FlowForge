using System.Text.Json;
using System.Text.Json.Nodes;
using FlowForge.Storage;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Gateway;
using FlowForge.GraphEngine;
using FlowForge.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

// FlowForge.Gateway — co-host M1 (§8): REST /api/v1 (§14) + SignalR /hubs/runs + Scheduler TIM-01.
// YARP-выделение границы — M2; контракты остаются хостинг-независимыми.

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

builder.Services.AddHealthChecks();
builder.Services.AddSignalR();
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
builder.Services.AddSingleton<FlowForge.Blocks.IHttpClientFactory, ThrowingHttpFactory>();

builder.Services.Replace(ServiceDescriptor.Singleton<IRunStore>(sp =>
    new BroadcastingRunStore(
        sp.GetRequiredService<DbContextOptions<FlowForgeDbContext>>(),
        sp.GetRequiredService<IRunEventNotifier>())));
builder.Services.AddSingleton<IRunEventNotifier, SignalRRunNotifier>();
builder.Services.AddHostedService<SchedulerHostedService>();

var app = builder.Build();

// схема БД (M1: EnsureCreated; версионные миграции — блок DB-15, M2)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<FlowForgeDbContext>();
    db.Database.EnsureCreated();
}

app.UseCors();
app.UseStaticFiles();   // /editor/index.html — канвас MVP (ADR-0005)
app.UseStaticFiles();   // /editor/index.html — канвас MVP (ADR-0005)
app.UseStaticFiles();   // /editor/index.html — канвас MVP (ADR-0005)
app.UseStaticFiles();   // /editor/index.html — канвас MVP (ADR-0005)
app.UseStaticFiles();   // /editor/index.html — канвас MVP (ADR-0005)
app.UseStaticFiles();   // /editor/index.html — канвас MVP (ADR-0005)
app.UseStaticFiles();   // /editor/index.html — канвас MVP (ADR-0005)
app.UseStaticFiles();   // /editor/index.html — канвас MVP (ADR-0005)
app.UseStaticFiles();   // /editor/index.html — канвас MVP (ADR-0005)

// ── /api/v1 (§14): 14 эндпоинтов M1 ─────────────────────────────────────

var api = app.MapGroup("/api/v1").WithTags("FlowForge v1");

// 1-2. Каталог блоков и справочник сервисов
api.MapGet("/blocks", (BlockRegistry registry) => Results.Ok(registry.List()));
api.MapGet("/health", () => Results.Ok(new { status = "ok", stage = "M1.3c" }));

// 3-4. Проекты
api.MapGet("/projects", async (FlowForgeDbContext db) =>
    await db.Projects.OrderBy(p => p.Id).ToListAsync() is { } list
        ? Results.Ok(list.Select(p => new { p.Id, p.Name, p.Description }))
        : Results.Ok(Array.Empty<object>()));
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
                Params: dto.Params));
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

// 13-14. Креды: write-only (§7)
api.MapPut("/credentials/{id}", async (string id, CredentialDto dto, DbCredentialHub hub) =>
{
    var descriptor = await hub.UpsertAsync(id, dto.Kind, dto.Fields);
    return Results.Ok(new { descriptor.Id, descriptor.Kind, descriptor.UpdatedAt });
});
api.MapGet("/credentials", async (DbCredentialHub hub) =>
    Results.Ok(await hub.ListAsync()));

app.MapHub<RunsHub>(RunsHub.Route);
app.MapGet("/healthz", () => Results.Ok(new { service = "FlowForge.Gateway", stage = "M1.3c" }));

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

public sealed record ProjectDto(string? Id, string Name, string? Description);
public sealed record ActivateDto(string? Version);
public sealed record RunRequestDto(
    string WorkflowId, string? TenantId, string? UserId,
    Dictionary<string, object?>? Params);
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
