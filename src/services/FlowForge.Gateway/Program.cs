using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using FlowForge.Storage;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Expressions;
using FlowForge.Gateway;
using FlowForge.GraphEngine;
using FlowForge.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Scalar.AspNetCore;

// FlowForge.Gateway — co-host M1 (§8): REST /api/v1 (§14) + SignalR /hubs/runs + Scheduler TIM-01.
// YARP-выделение границы — M2; контракты остаются хостинг-независимыми.
// M7 (§13, ADR-0008): Keycloak-аутентификация + RBAC-доступы к блокам по ролям.

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// M7 (§13): режим аутентификации — none (по умолчанию, dev: поверхность открыта, как в M0–M6) |
// keycloak (JWT Bearer против realm Keycloak) | test (X-Test-User/X-Test-Roles — только CI, TestAuth.cs)
var authMode = config["Authentication:Mode"] ?? "none";

// Follow-up A (H2, §8): сервисный секрет внутренней поверхности /internal/* (ChatGateway → Gateway).
// Задан — обязателен заголовок X-Internal-Token; keycloak-режим без секрета — 503 (fail closed);
// none/test без секрета — открыто, как в M0–M6 (dev-паритет; прод-предупреждение — M9).
var internalSecret = config["Authentication:InternalSharedSecret"];

// Follow-up A (H4, §13): allowlist клиентов Keycloak. У public-клиентов aud неинформативен
// («account»), поэтому валидируется azp — клиент, получивший токен. Дефолт: клиенты платформы
// (gateway + admin + SpaClientId из конфига); явный список — Authentication:Keycloak:AllowedClients (CSV).
var allowedClients = new List<string>();
if (config["Authentication:Keycloak:AllowedClients"] is { Length: > 0 } clientsCsv)
    allowedClients.AddRange(clientsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
else
{
    allowedClients.Add("flowforge-gateway");
    if (config["Authentication:Keycloak:SpaClientId"] is { Length: > 0 } spaClient)
        allowedClients.Add(spaClient);
    allowedClients.Add("flowforge-admin");   // Admin Panel (M7, admin/server/Program.cs)
}
var validateAzp = config["Authentication:Keycloak:DisableClientValidation"] != "true";   // явный opt-out

builder.Services.AddHealthChecks();
builder.Services.AddFlowForgeTelemetry();   // §11 M5.2a: OTel трейсы/метрики (OTLP по env)
builder.Services.AddSignalR();
builder.Services.AddOpenApi();   // §18-10: OpenAPI-документ /openapi/v1.json

// S4 (аудит 2026-12-29): rate limiting публичных поверхностей (вебхуки/формы/согласования) —
// аноним не должен запускать сценарии в цикле. Фиксированное окно на IP: 120 запросов/мин
// (настройка RateLimit:PermitLimit / RateLimit:WindowSeconds; 0 — выключить).
var ratePermitLimit = int.TryParse(config["RateLimit:PermitLimit"], out var permit) && permit >= 0 ? permit : 120;
var rateWindowSeconds = int.TryParse(config["RateLimit:WindowSeconds"], out var windowSec) && windowSec > 0 ? windowSec : 60;
if (ratePermitLimit > 0)
    builder.Services.AddRateLimiter(o =>
    {
        o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        o.AddPolicy("public-endpoints", ctx => RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = ratePermitLimit,
                Window = TimeSpan.FromSeconds(rateWindowSeconds),
                QueueLimit = 0,
            }));
    });

// M7: CORS — по умолчанию как в M0–M6 (dev: любые источники); Cors:AllowedOrigins (CSV) — прод-ограничение
var corsOrigins = config["Cors:AllowedOrigins"];
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
{
    if (string.IsNullOrWhiteSpace(corsOrigins))
        p.AllowAnyHeader().AllowAnyMethod().AllowAnyOrigin();
    else
        p.WithOrigins([.. corsOrigins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)])
            .AllowAnyHeader().AllowAnyMethod();
}));

if (authMode == "keycloak")
{
    // M7: Keycloak realm → JWT Bearer (OIDC discovery по Authority);
    // роли из realm_access/resource_access разворачиваются в ClaimTypes.Role (KeycloakClaims).
    builder.Services
        .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(o =>
        {
            o.Authority = config["Authentication:Keycloak:Authority"];
            o.RequireHttpsMetadata = config["Authentication:Keycloak:RequireHttpsMetadata"] != "false";
            o.MapInboundClaims = false;
            o.TokenValidationParameters.RoleClaimType = ClaimTypes.Role;
            o.TokenValidationParameters.NameClaimType = "preferred_username";
            if (config["Authentication:Keycloak:Audience"] is { Length: > 0 } audience)
                o.TokenValidationParameters.ValidAudiences = [audience];
            else
                o.TokenValidationParameters.ValidateAudience = false;   // public-клиенты Keycloak часто без aud
            o.Events = new JwtBearerEvents
            {
                OnTokenValidated = ctx =>
                {
                    // S1 (аудит 2026-12-29): resource_access разворачивается только для клиентов
                    // платформы (allowlist/azp) — роли посторонних приложений realm не дают платформенных прав
                    KeycloakClaims.AddRoleClaims(ctx, allowedClients);
                    // Follow-up A (H4, §13): azp-allowlist — токен должен быть выпущен клиенту платформы
                    if (validateAzp && allowedClients.Count > 0)
                    {
                        var azp = ctx.Principal?.FindFirst("azp")?.Value ?? "";
                        if (!allowedClients.Contains(azp, StringComparer.OrdinalIgnoreCase))
                            ctx.Fail($"AZP_NOT_ALLOWED: токен выпущен клиенту «{azp}» вне allowlist ({string.Join(", ", allowedClients)}); задайте Authentication:Keycloak:AllowedClients или DisableClientValidation=true");
                    }
                    return Task.CompletedTask;
                },
            };
        });
    builder.Services.AddAuthorization(o => o.AddPolicy("AdminOnly", p => p.RequireRole("admin")));
}
else if (authMode == "test")
{
    builder.Services
        .AddAuthentication(TestAuthHandler.Scheme)
        .AddScheme<TestAuthOptions, TestAuthHandler>(TestAuthHandler.Scheme, _ => { });
    builder.Services.AddAuthorization(o => o.AddPolicy("AdminOnly", p => p.RequireRole("admin")));
}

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

// M7 (§13): политики ролей (role_access) — гварды API + админ-эндпоинты (RbacAdmin.cs)
builder.Services.AddSingleton(sp => new RoleAccessStore(
    sp.GetRequiredService<DbContextOptions<FlowForgeDbContext>>(),
    config["FlowForge:TenantId"] ?? "default"));
// Follow-up D (M7+, ADR-0009): pub/sub-инвалидация кеша политик между репликами —
// опрос БД-эпохи (Rbac:PolicyCachePollSeconds, дефолт 5 c; 0 — выкл)
builder.Services.AddHostedService<RoleAccessCacheInvalidator>();

// B6 (аудит 2026-12-29): реальные провайдеры вместо заглушек Throwing* — DB-блоки (SQLite/PG,
// пакеты платформы) и NET-блоки (пул System.Net.Http) работают в co-host хосте
builder.Services.AddSingleton<FlowForge.Blocks.IDbProviderFactory, AdoDbProviderFactory>();
// Follow-up C (M6): секрет форм/согласований — вычисляем один раз: прод без конфига (dev-ключ) — fail-fast ниже
var formsSecret = config["FlowForge:FormsSecret"] ?? "flowforge-forms-dev";
// Follow-up D (M6, §4.16, ADR-0009): тикеты форм/согласований — persist в form_tickets:
// рестарт Gateway не теряет открытые карточки; легаси-БД без таблицы — in-memory фолбэк
builder.Services.AddSingleton(sp => new DbFormTicketStore(
    sp.GetRequiredService<DbContextOptions<FlowForgeDbContext>>(),
    config["FlowForge:TenantId"] ?? "default",
    formsSecret));
builder.Services.AddSingleton<FlowForge.Blocks.IFormTicketStore>(
    sp => sp.GetRequiredService<DbFormTicketStore>());
builder.Services.AddHttpClient();   // System.Net.Http.IHttpClientFactory для HttpChatStores
builder.Services.AddSingleton<FlowForge.Blocks.IChatSessionStore, HttpChatSessionStore>();   // §8, M3.4 → ChatGateway
builder.Services.AddSingleton<FlowForge.Blocks.IChatNotifier, HttpChatNotifier>();
builder.Services.AddSingleton<FlowForge.Blocks.IVectorStore, InMemoryVectorStore>();   // M3.2
builder.Services.AddSingleton<AgentRegistry>();   // DeviceAgent-и (§8, M4.2): affinity/failover
builder.Services.AddSingleton<IAgentCommandDispatcher, AgentCommandDispatcher>();
if ((config["FlowForge:HardwareMode"] ?? "simulator") == "agent")   // §8: HW через DeviceAgent
    builder.Services.Replace(ServiceDescriptor.Singleton<FlowForge.Blocks.IHardwareGateway, AgentHardwareGateway>());
builder.Services.AddSingleton<FlowForge.Blocks.IHttpClientFactory>(sp =>
    new PooledHttpClientFactory(sp.GetRequiredService<System.Net.Http.IHttpClientFactory>()));   // B6: пул вместо Throwing

builder.Services.Replace(ServiceDescriptor.Singleton<IRunStore>(sp =>
    new BroadcastingRunStore(
        sp.GetRequiredService<DbContextOptions<FlowForgeDbContext>>(),
        sp.GetRequiredService<IRunEventNotifier>(),
        sp.GetRequiredService<RunCompletionWaiter>())));   // M2: событийное завершение вебхуков
builder.Services.AddSingleton<IRunEventNotifier, SignalRRunNotifier>();
builder.Services.AddSingleton<RunCompletionWaiter>();   // Follow-up B (M2): ожидание терминального статуса
builder.Services.AddSingleton<WebhookRouteCache>();    // Follow-up B (M4): кеш вебхук-маршрутов
builder.Services.AddHostedService<SchedulerHostedService>();

// S6 (аудит 2026-12-29): реальная JSON-Schema валидация входов/конфига блоков (§12-5) вместо
// dev-заглушки AlwaysValidValidator. Режим FlowForge:BlockInputValidation = off | log | enforce:
// log (дефолт) — расхождения схемы и конфига пишутся в лог, не останавливая запуск (безопасный
// rollout: включить enforce после наблюдения); enforce — ValidationMiddleware даёт BlockValidationException.
var blockInputValidation = (config["FlowForge:BlockInputValidation"] ?? "log").ToLowerInvariant();
if (blockInputValidation is "log" or "enforce")
    builder.Services.Replace(ServiceDescriptor.Singleton<FlowForge.Blocks.IBlockInputValidator>(sp =>
        new JsonSchemaBlockValidator(
            sp.GetRequiredService<BlockRegistry>(),
            sp.GetRequiredService<ILogger<JsonSchemaBlockValidator>>(),
            enforce: blockInputValidation == "enforce")));

// (аудит low) ForwardedHeaders: за реверс-прокси (nginx/traefik) схема и клиентский IP без
// X-Forwarded-* не видны — RateLimit по IP и генерация абсолютных URL учили бы адрес самого прокси.
// Опция включается администратором (FlowForge:UseForwardedHeaders=true), когда сервис стоит за
// балансировщиком; FlowForge:KnownProxies (CSV IP) ограничивает доверие (пусто — доверять любому
// прокси: допустимо только в частной сети перед собственным балансировщиком).
var useForwardedHeaders = bool.TryParse(config["FlowForge:UseForwardedHeaders"], out var fwd) && fwd;
if (useForwardedHeaders)
    builder.Services.Configure<ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        o.KnownNetworks.Clear();
        o.KnownProxies.Clear();
        foreach (var ip in (config["FlowForge:KnownProxies"] ?? "").Split(
                     ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (IPAddress.TryParse(ip, out var proxy))
                o.KnownProxies.Add(proxy);
    });

var app = builder.Build();
if (useForwardedHeaders)
    app.UseForwardedHeaders();   // первым в конвейере — до CORS/rate-limit (IP клиента) и auth
app.MapOpenApi();   // GET /openapi/v1.json
app.MapScalarApiReference();   // GET /scalar — интерактивная документация API (§18-10, ADR-0006)

// Follow-up A (M9): прод с dev-дефолтами — громкие предупреждения в лог (поверхность не блокируем).
if (app.Environment.IsProduction())
{
    if (authMode == "test")
        // B9 (аудит 2026-12-29): X-Test-User/X-Test-Roles — имперсонация админа без аутентификации;
        // в проде — fail-fast, а не предупреждение
        throw new InvalidOperationException(
            "FlowForge: Authentication:Mode=test в Production запрещён — X-Test-* имперсонирует админа без аутентификации (задайте keycloak)");
    if (authMode == "none")
        app.Logger.LogWarning("FlowForge: Authentication:Mode=none в Production — поверхность API открыта (задайте keycloak)");
    if (string.IsNullOrWhiteSpace(corsOrigins))
        app.Logger.LogWarning("Cors:AllowedOrigins не задан в Production — CORS открыт для любых источников");
    if (formsSecret == "flowforge-forms-dev")
        // Follow-up C (M6): fail-fast вместо предупреждения — подпись форм/согласований (§4.16)
        // dev-ключом публично известна: тикеты подделываемы; сервис обязан не стартовать
        throw new InvalidOperationException(
            "FlowForge:FormsSecret не задан в Production (или равен dev-ключу flowforge-forms-dev) — " +
            "задайте секрет до старта: подпись форм/согласований §4.16 не должна быть подделываемой");
    // B7 (аудит 2026-12-29): мастер-ключ кредов без конфига генерируется случайно на процесс —
    // после рестарта все креды в БД необратимо не расшифровываются. В проде — fail-fast
    if (string.IsNullOrWhiteSpace(config["FlowForge:CredentialsMasterKeyBase64"]))
        throw new InvalidOperationException(
            "FlowForge:CredentialsMasterKeyBase64 не задан в Production — мастер-ключ был бы случайным на процесс (рестарт делал бы все креды в БД необратимо нечитаемыми)");

    if (authMode == "keycloak" && string.IsNullOrWhiteSpace(internalSecret))
        app.Logger.LogWarning("Authentication:InternalSharedSecret не задан в keycloak-режиме — /internal/* отвечает 503 (сервисный токен ChatGateway→Gateway)");
    if (authMode == "keycloak" && !validateAzp)
        app.Logger.LogWarning("Authentication:Keycloak:DisableClientValidation=true — принимаются токены любого клиента realm (H4)");
}

// схема БД (M1: EnsureCreated; версионные миграции — блок DB-15, M2)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<FlowForgeDbContext>();
    // S14 (аудит 2026-12-29): стартовая гонка с PostgreSQL в compose — ретраи EnsureCreated
    // (до 6 попыток, экспоненциальная пауза до 15 с; последняя ошибка наружу — fail-fast)
    for (var attempt = 1; ; attempt++)
    {
        try { db.Database.EnsureCreated(); break; }
        catch (Exception ex) when (attempt < 6)
        {
            app.Logger.LogWarning(ex, "EnsureCreated: попытка {Attempt} не удалась — ждём БД", attempt);
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(2 * attempt, 15)));
        }
    }
    RoleAccessStore.SeedDefaults(db);   // M7 (§13): сид политик ролей при пустой role_access
}

app.UseCors();
if (authMode != "none")
{
    app.UseAuthentication();   // M7: keycloak | test
    app.UseAuthorization();
}
if (ratePermitLimit > 0)
    app.UseRateLimiter();   // S4: гвард публичных поверхностей (вебхуки/формы/согласования)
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

// ── /api/v1 (§14): 14 эндпоинтов M1 + M6.0 + M7 (§13: гварды ролей) ───────────────────────

var api = app.MapGroup("/api/v1").WithTags("FlowForge v1");
if (authMode != "none")
    api.RequireAuthorization();   // M7: приватная поверхность; публичные — .AllowAnonymous() ниже

// 1-2. Каталог блоков и справочник сервисов
// M7 (§13): каталог фильтруется политикой ролей пользователя (палитра редактора = доступные блоки);
// mode=none/аноним — полный каталог, как в M0–M6.
api.MapGet("/blocks", (HttpContext http, BlockRegistry registry, RoleAccessStore roleAccess) =>
{
    var blocks = registry.List();
    if (RbacUser.From(http) is not { } user)
        return Results.Ok(blocks);
    var visible = blocks.Where(b => roleAccess.IsBlockAllowed(b.TypeId, user.Roles)).ToList();
    return Results.Ok(visible);
});
api.MapGet("/health", () => Results.Ok(new { status = "ok", stage = "M5" })).AllowAnonymous();

// M7 (§13): аутентификация — конфиг для клиентов (режим/issuer Keycloak) и текущий пользователь
api.MapGet("/auth/config", () => Results.Ok(new
{
    mode = authMode,
    keycloak = authMode == "keycloak"
        ? new
        {
            issuer = config["Authentication:Keycloak:Authority"],
            clientId = config["Authentication:Keycloak:SpaClientId"],
        }
        : null,
})).AllowAnonymous();

api.MapGet("/auth/whoami", (HttpContext http, RoleAccessStore roleAccess) =>
{
    if (RbacUser.From(http) is not { } user)
        return Results.Ok(new { authenticated = false, mode = authMode });
    var cap = roleAccess.Capabilities(user.Roles);
    return Results.Ok(new
    {
        authenticated = true,
        mode = authMode,
        userId = user.Id,
        login = user.Login,
        roles = user.Roles,
        permissions = new
        {
            canEditWorkflows = cap.CanEditWorkflows,
            canRunWorkflows = cap.CanRunWorkflows,
            canManageCredentials = cap.CanManageCredentials,
            canManageRoles = cap.CanManageRoles,
        },
        blockAccess = new
        {
            allowAllBlocks = roleAccess.AllowAllBlocks(user.Roles),
            allowedGroups = roleAccess.AllowedGroups(user.Roles),
            deniedBlocks = roleAccess.DeniedBlocks(user.Roles),
        },
    });
}).AllowAnonymous();

// 3-4. Проекты
api.MapGet("/projects", async (FlowForgeDbContext db) =>
{
    var list = await db.Projects.OrderBy(p => p.Id).ToListAsync();
    return Results.Ok(list.Select(p => new { p.Id, p.Name, p.Description }));
});
// M8 (§13, follow-up A): проекты — часть поверхности редактирования (гвард canEditWorkflows)
api.MapPost("/projects", async (HttpContext http, ProjectDto dto, FlowForgeDbContext db, RoleAccessStore roleAccess) =>
{
    if (RbacUser.From(http) is { } user && !roleAccess.Capabilities(user.Roles).CanEditWorkflows)
        return Results.Json(new { error = "RBAC_EDIT_DENIED", message = "роль без права создания проектов" }, statusCode: 403);
    var entity = new ProjectEntity { Id = dto.Id ?? $"prj-{Guid.NewGuid():N}"[..16], Name = dto.Name, Description = dto.Description ?? "", CreatedAt = DateTime.UtcNow };
    db.Projects.Add(entity);
    await db.SaveChangesAsync();
    return Results.Created($"/api/v1/projects/{entity.Id}", new { entity.Id, entity.Name });
});

// 5-9. Сценарии: список, создание, чтение, новая версия, активация
api.MapGet("/workflows", async (IWorkflowRepository repo) =>
    Results.Ok((await repo.ListAsync()).Select(w => new { w.Id, w.Version, name = w.Metadata.Name })));

// M7 (§13): сохранение сценария — право роли + все блоки определения в её доступе (RBACEditGuard)
api.MapPost("/workflows", async (HttpContext http, JsonObject body, IWorkflowRepository repo, BlockRegistry registry, RoleAccessStore roleAccess, WebhookRouteCache routesCache) =>
{
    var (definition, error) = ParseWorkflow(body, registry);
    if (definition is null)
        return Results.BadRequest(new { error });
    if (RbacEditGuard(http, roleAccess, definition) is { } denial)
        return denial;
    await repo.SaveAsync(definition);
    routesCache.Invalidate();   // M4: вебхук-маршруты пересчитаются сразу
    return Results.Created($"/api/v1/workflows/{definition.Id}", new { definition.Id, definition.Version });
});


// 22-25. Окружения, Git-синк и шаблоны (§6, M2.5)
var activeEnvironment = config["FlowForge:Environment"] ?? "dev";
var tenantId = config["FlowForge:TenantId"] ?? "default";   // H3 (§13): тенант чтений запусков
var syncDirectory = config["FlowForge:SyncDirectory"]
    ?? Path.Combine(Path.GetTempPath(), "flowforge-sync");
var jsonIndented = new JsonSerializerOptions { WriteIndented = true };

static IReadOnlyList<(string Id, string Title, string Description, JsonObject Dsl)> LoadTemplates()
    => [.. FlowForge.Gateway.Templates.List().Select(t => (t.Id, t.Title, t.Description, t.Dsl))];

api.MapGet("/workflows/{id}/export", async (HttpContext http, string id, IWorkflowRepository repo, RoleAccessStore roleAccess) =>
{
    // M8 (§13): экспорт DSL — гвард canEditWorkflows (как POST /sync/export)
    if (RbacUser.From(http) is { } user && !roleAccess.Capabilities(user.Roles).CanEditWorkflows)
        return Results.Json(new { error = "RBAC_EXPORT_DENIED", message = "роль без права экспорта сценариев" }, statusCode: 403);
    if (await repo.GetAsync(id) is not { } definition)
        return Results.NotFound(new { error = $"сценарий {id} не найден" });
    var json = definition.ToJson().ToJsonString(jsonIndented);
    return Results.File(
        new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)),
        "application/json", $"{id}.json");
});

api.MapPost("/workflows/import", async (
    HttpContext http, JsonObject body, IWorkflowRepository repo, BlockRegistry registry, RoleAccessStore roleAccess, WebhookRouteCache routesCache) =>
{
    var (definition, error) = ParseWorkflow(body, registry);
    if (definition is null)
        return Results.BadRequest(new { error });
    if (RbacEditGuard(http, roleAccess, definition) is { } denial)
        return denial;
    await repo.SaveAsync(definition);
    routesCache.Invalidate();   // M4: вебхук-маршруты пересчитаются сразу
    return Results.Created($"/api/v1/workflows/{definition.Id}",
        new { definition.Id, definition.Version, environments = definition.Environments?.Count ?? 0 });
});

api.MapPost("/sync/export", async (HttpContext http, IWorkflowRepository repo, RoleAccessStore roleAccess) =>
{
    // M8 (§13): выгрузка всех сценариев тенанта — гвард canEditWorkflows (не viewer)
    if (RbacUser.From(http) is { } user && !roleAccess.Capabilities(user.Roles).CanEditWorkflows)
        return Results.Json(new { error = "RBAC_EXPORT_DENIED", message = "роль без права экспорта сценариев" }, statusCode: 403);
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

api.MapPost("/sync/import", async (HttpContext http, IWorkflowRepository repo, BlockRegistry registry, RoleAccessStore roleAccess, WebhookRouteCache routesCache) =>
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
            if (RbacEditGuard(http, roleAccess, definition) is { } denial)
            {
                failed.Add($"{Path.GetFileName(file)}: RBAC_BLOCK_DENIED");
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
    routesCache.Invalidate();   // M4: импорт мог добавить/убрать вебхук-узлы
    return Results.Ok(new { directory = syncDirectory, imported, failed });
});

api.MapGet("/templates", () => Results.Ok(LoadTemplates().Select(t => new
{
    t.Id, t.Title, t.Description,
    nodes = t.Dsl["graph"]!["nodes"]!.AsArray().Count,
})));

api.MapPost("/templates/{id}/instantiate", async (
    HttpContext http, string id, JsonObject body, IWorkflowRepository repo, BlockRegistry registry, RoleAccessStore roleAccess, WebhookRouteCache routesCache) =>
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
    if (RbacEditGuard(http, roleAccess, definition) is { } denial)
        return denial;
    await repo.SaveAsync(definition);
    routesCache.Invalidate();   // M4: вебхук-маршруты пересчитаются сразу
    return Results.Created($"/api/v1/workflows/{definition.Id}",
        new { definition.Id, definition.Version, template = id });
});

api.MapGet("/workflows/{id}", async (HttpContext http, string id, IWorkflowRepository repo, RoleAccessStore roleAccess) =>
{
    // M8 (§13): полный DSL сценария — только ролям с правом редактирования (список имён — GET /workflows)
    if (RbacUser.From(http) is { } user && !roleAccess.Capabilities(user.Roles).CanEditWorkflows)
        return Results.Json(new { error = "RBAC_EDIT_DENIED", message = "роль без права чтения определений сценариев (список имён — GET /workflows)" }, statusCode: 403);
    return await repo.GetAsync(id) is { } definition
        ? Results.Ok(definition.ToJson())
        : Results.NotFound(new { error = $"сценарий {id} не найден" });
});

api.MapPut("/workflows/{id}", async (HttpContext http, string id, JsonObject body, IWorkflowRepository repo, BlockRegistry registry, RoleAccessStore roleAccess, WebhookRouteCache routesCache) =>
{
    var (definition, error) = ParseWorkflow(body, registry);
    if (definition is null)
        return Results.BadRequest(new { error });
    if (definition.Id != id)
        return Results.BadRequest(new { error = "metadata.id не совпадает с путём" });
    if (RbacEditGuard(http, roleAccess, definition) is { } denial)
        return denial;
    await repo.SaveAsync(definition);
    routesCache.Invalidate();   // M4: вебхук-маршруты пересчитаются сразу
    return Results.Ok(new { id, definition.Version });
});

api.MapPost("/workflows/{id}/activate", async (HttpContext http, string id, ActivateDto dto, IWorkflowRepository repo, RoleAccessStore roleAccess, WebhookRouteCache routesCache) =>
{
    var definition = await repo.GetAsync(id, dto.Version);
    if (definition is null)
        return Results.NotFound(new { error = "версия сценария не найдена" });
    if (RbacEditGuard(http, roleAccess, definition) is { } denial)
        return denial;
    await repo.SaveAsync(definition);   // CurrentVersion = эта версия
    routesCache.Invalidate();   // M4: активация меняет Latest — пересчитаем маршруты
    return Results.Ok(new { id, active = definition.Version });
});

// 10-14. Запуски: старт (202 + runId, исполнение в фоне), статус, cancel, resume, креды
// M7 (§13): запуск — право роли (canRunWorkflows) + блоки сценария в её доступе; UserId — из claims
api.MapPost("/runs", async (HttpContext http, RunRequestDto dto, RunExecutor executor, IWorkflowRepository repo,
    IRunStore store, RoleAccessStore roleAccess) =>
{
    var definition = await repo.GetAsync(dto.WorkflowId);
    if (definition is null)
        return Results.NotFound(new { error = $"сценарий {dto.WorkflowId} не найден" });

    var user = RbacUser.From(http);
    if (user is not null)
    {
        if (!roleAccess.Capabilities(user.Roles).CanRunWorkflows)
            return Results.Json(new { error = "RBAC_RUN_DENIED", message = "роль без права запуска сценариев" }, statusCode: 403);
        var deniedBlocks = roleAccess.DeniedBlockTypes(definition.Nodes.Select(n => n.Type), user.Roles);
        if (deniedBlocks.Count > 0)
            return Results.Json(new { error = "RBAC_BLOCK_DENIED", deniedBlocks = deniedBlocks }, statusCode: 403);
    }

    var runId = $"run-{Guid.NewGuid():N}"[..16];
    var userId = user?.Id ?? dto.UserId ?? "";   // M7: claims приоритетнее body (не подделать)
    _ = Task.Run(async () =>
    {
        try
        {
            await executor.ExecuteAsync(definition, new RunOptions(
                RunId: runId,
                // (аудит low) тенант запуска — серверный (FlowForge:TenantId), не из body: чтение
                // запуска фильтруется серверным тенантом (H3 §13), TenantId из body позволял
                // спуф-записи в произвольный тенант в none-режиме
                TenantId: tenantId,
                UserId: userId,
                Params: dto.Params,
                Environment: dto.Environment ?? activeEnvironment));
        }
        catch (Exception ex)
        {
            // S5 (аудит 2026-12-29): исключение до первого SaveAsync оставляло run вечным 404 —
            // 202 уже выдан, фиксируем терминальный Failed, чтобы runId не указывал в пустоту
            try
            {
                await store.SaveAsync(new RunState
                {
                    RunId = runId,
                    WorkflowId = definition.Id,
                    WorkflowVersion = definition.Version,
                    WorkflowName = definition.Metadata.Name,
                    TenantId = tenantId,   // (аудит low) S5-фиксация тоже в серверном тенанте
                    UserId = userId,
                    Status = RunStatus.Failed,
                    Error = $"запуск не начат: {ex.Message}",
                    StartedAt = DateTimeOffset.UtcNow,
                    FinishedAt = DateTimeOffset.UtcNow,
                });
            }
            catch
            {
                // стор недоступен по той же причине — 202 останется без состояния
            }
        }
    });
    return Results.Accepted($"/api/v1/runs/{runId}", new { runId, workflowId = dto.WorkflowId });
});

api.MapGet("/runs/{id}", async (HttpContext http, string id, IRunStore store) =>
{
    // H3 (§13): чужой запуск не читаем (свой тенант + свой UserId либо админ) — 404, не раскрываем существование
    if (await RunVisibleAsync(http, store, id, tenantId) is not { } state)
        return Results.NotFound(new { error = $"run {id} не найден" });
    return Results.Ok(RunResponse.From(state));
});

api.MapPost("/runs/{id}/cancel", async (HttpContext http, string id, RunExecutor executor, IRunStore store) =>
{
    if (await RunVisibleAsync(http, store, id, tenantId) is null)   // H3 (§13): чужой запуск не отменяем
        return Results.NotFound(new { error = $"run {id} не найден" });
    await executor.CancelAsync(id);
    return Results.Accepted($"/api/v1/runs/{id}", new { runId = id, action = "cancel" });
});

api.MapPost("/runs/{id}/resume", async (HttpContext http, string id, RunExecutor executor, IRunStore store) =>
{
    if (await RunVisibleAsync(http, store, id, tenantId) is null)   // H3 (§13): чужой запуск не возобновляем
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

    RunStatus? statusFilter = null;
    if (status is not null)
    {
        if (!Enum.TryParse<RunStatus>(status, true, out var parsed))
            return Results.BadRequest(new { error = $"неизвестный статус: {status} (Pending|Running|Succeeded|Failed|Cancelled|Paused)" });
        statusFilter = parsed;
    }

    // H3 (§13) + Follow-up B (M3): фильтры уходят в SQL (PageAsync) — свой тенант + свои запуски
    // (админ — весь тенант); вместо ListAsync: полная выборка в память + N+1 загрузок состояний
    string? tenantFilter = null;
    string? userFilter = null;
    if (RbacUser.From(http) is { } u)
    {
        tenantFilter = tenantId;
        if (!IsAdmin(u))
            userFilter = u.Id;
    }

    var result = await store.PageAsync((page - 1) * pageSize, pageSize, workflowId, statusFilter, tenantFilter, userFilter);
    IReadOnlyList<RunSummary> items = [.. result.Items.Select(RunSummary.From)];
    return Results.Ok(new { total = result.Total, page, pageSize, items });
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
// M7: вебхуки остаются публичными (внешние триггеры) — auth-режим их не закрывает.
api.MapGet("/webhooks", async (IWorkflowRepository repo, WebhookRouteCache routesCache) =>
{
    var routes = await ListWebhookRoutesAsync(repo, routesCache);
    return Results.Ok(routes);
}).AllowAnonymous().RequireRateLimiting("public-endpoints");   // S4

api.MapMethods("/webhooks/{route}", [HttpMethods.Get, HttpMethods.Post, HttpMethods.Put, HttpMethods.Patch, HttpMethods.Delete],
    async (string route, HttpContext http, IWorkflowRepository repo, RunExecutor executor, RunCompletionWaiter waiters, WebhookRouteCache routesCache) =>
    await ReceiveWebhookAsync(route, http, repo, executor, waiters, routesCache, test: false)).AllowAnonymous().RequireRateLimiting("public-endpoints");   // S4

api.MapMethods("/webhooks/test/{route}", [HttpMethods.Get, HttpMethods.Post, HttpMethods.Put, HttpMethods.Patch, HttpMethods.Delete],
    async (string route, HttpContext http, IWorkflowRepository repo, RunExecutor executor, RunCompletionWaiter waiters, WebhookRouteCache routesCache) =>
    await ReceiveWebhookAsync(route, http, repo, executor, waiters, routesCache, test: true)).AllowAnonymous().RequireRateLimiting("public-endpoints");   // S4

// 15-17. Формы и согласования (§4.16, M2.4): динамические формы (single-use подписанные
// токены) + карточки согласований (quorum) + внешние события WaitEvent.
// M7: публичные (владелец подписанного токена), auth-режим не закрывает.
// Follow-up D (M6, ADR-0009): IFormTicketStore = DbFormTicketStore (persist в form_tickets).
api.MapGet("/forms/{workflowId}/{nodeId}", async (
    string workflowId, string nodeId, IWorkflowRepository repo, FlowForge.Blocks.IFormTicketStore forms) =>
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
}).AllowAnonymous().RequireRateLimiting("public-endpoints");   // S4

api.MapPost("/forms/{workflowId}/{nodeId}", async (
    string workflowId, string nodeId, JsonObject body,
    IWorkflowRepository repo, RunExecutor executor, FlowForge.Blocks.IFormTicketStore forms) =>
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
}).AllowAnonymous().RequireRateLimiting("public-endpoints");   // S4

api.MapGet("/approvals/{token}", async (string token, FlowForge.Blocks.IFormTicketStore forms) =>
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
}).AllowAnonymous().RequireRateLimiting("public-endpoints");   // S4

api.MapPost("/approvals/{token}", async (
    string token, JsonObject body, RunExecutor executor, FlowForge.Blocks.IFormTicketStore forms) =>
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

    // Follow-up D (M6, ADR-0009): DbFormTicketStore возвращает снимки (InMemory мутировал
    // общий список) — перечитываем тикет, чтобы кворум считался по накопленным решениям
    ticket = await forms.GetAsync(token);
    if (ticket is null)
        return Results.NotFound(new { error = "карточка не найдена" });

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
}).AllowAnonymous().RequireRateLimiting("public-endpoints");   // S4

api.MapPost("/runs/{id}/events", async (
    HttpContext http, string id, JsonObject body, RunExecutor executor, IRunStore store) =>
{
    var state = await RunVisibleAsync(http, store, id, tenantId);   // H3 (§13): чужой запуск не возобновляем событием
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


// 13-14. Креды: write-only (§7); M7 (§13): запись — по праву canManageCredentials
api.MapPut("/credentials/{id}", async (HttpContext http, string id, CredentialDto dto, DbCredentialHub hub, RoleAccessStore roleAccess) =>
{
    if (RbacUser.From(http) is { } user && !roleAccess.Capabilities(user.Roles).CanManageCredentials)
        return Results.Json(new { error = "RBAC_CREDENTIALS_DENIED", message = "роль без права управления кредами" }, statusCode: 403);
    var descriptor = await hub.UpsertAsync(id, dto.Kind, dto.Fields);
    return Results.Ok(new { descriptor.Id, descriptor.Kind, descriptor.UpdatedAt });
});
api.MapGet("/credentials", async (HttpContext http, DbCredentialHub hub, RoleAccessStore roleAccess) =>
{
    // (аудит low) RBAC-гвард чтения списка кредов — как у PUT: canManageCredentials
    if (RbacUser.From(http) is { } user && !roleAccess.Capabilities(user.Roles).CanManageCredentials)
        return Results.Json(new { error = "RBAC_CREDENTIALS_DENIED", message = "роль без права управления кредами" }, statusCode: 403);
    return Results.Ok(await hub.ListAsync());
});

// M7 (§13, ADR-0008): админ-поверхность — роли/доступы к блокам, каталог групп, настройки.
// Потребляется Admin Panel (admin/) и /auth/whoami. Прод: политика AdminOnly (роль admin);
// dev (mode=none) — открыто, как остальная поверхность M0–M6.
RbacAdminEndpoints.Map(api, app.Services.GetRequiredService<RoleAccessStore>(), authMode, config,
    app.Services.GetRequiredService<DbFormTicketStore>());   // follow-up D: storage форм в /admin/settings

var runsHub = app.MapHub<RunsHub>(RunsHub.Route);   // чаты: /hubs/chat — в FlowForge.ChatGateway
var agentHub = app.MapHub<AgentHub>(AgentHub.Route);   // DeviceAgent reverse-tunnel (§8, M4.2)
if (authMode != "none")
{
    // K4/S3 (аудит 2026-12-29): хабы не должны быть анонимными в боевых режимах — раньше
    // аноним регистрировался DeviceAgent'ом и перехватывал ExecuteCommand (печать/скан/USB),
    // и подписывался на события любых запусков (runId публичен в URL вебхуков).
    // none — dev-паритет M0–M6; видимость run'а дополнительно проверяется в RunsHub.Subscribe.
    runsHub.RequireAuthorization();
    agentHub.RequireAuthorization();
}

// M3.4 (§8): чаты — в сервисе FlowForge.ChatGateway; движок работает через
// контракты SDK (HttpChatSessionStore/HttpChatNotifier). Внутренняя поверхность:
app.MapGet("/internal/chat-triggers/{workflowId}/{nodeId}", async (
    HttpContext http, string workflowId, string nodeId, IWorkflowRepository repo) =>
{
    if (InternalGuard(http, internalSecret, authMode) is { } denied)   // H2 (§8): сервисный секрет
        return denied;
    var definition = await repo.GetAsync(workflowId);
    return definition?.Nodes.FirstOrDefault(n => n.Id == nodeId && n.Type == "INT.ChatTrigger") is null
        ? Results.NotFound(new { error = $"чат {workflowId}/{nodeId} не найден" })
        : Results.Ok(new { ok = true });
}).AllowAnonymous();

app.MapPost("/internal/chat-runs", async (
    HttpContext http, JsonObject body, IWorkflowRepository repo, RunExecutor executor,
    FlowForge.Blocks.IChatSessionStore chats) =>
{
    if (InternalGuard(http, internalSecret, authMode) is { } denied)   // H2 (§8): сервисный секрет
        return denied;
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

app.MapGet("/healthz", () => Results.Ok(new { service = "FlowForge.Gateway", stage = "M5", auth = authMode }));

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

// M7 (§13): гвард сохранения сценария — право роли (canEditWorkflows) + блоки определения
// в доступе роли. null = пропустить (dev/аноним); 403 RBAC_* — отказ с перечнем блоков.
static IResult? RbacEditGuard(HttpContext http, RoleAccessStore roleAccess, WorkflowDefinition definition)
{
    var user = RbacUser.From(http);
    if (user is null)
        return null;   // mode=none: поведение M0–M6 не меняется
    if (!roleAccess.Capabilities(user.Roles).CanEditWorkflows)
        return Results.Json(new { error = "RBAC_EDIT_DENIED", message = "роль без права редактирования сценариев" }, statusCode: 403);
    var denied = roleAccess.DeniedBlockTypes(definition.Nodes.Select(n => n.Type), user.Roles);
    return denied.Count == 0
        ? null
        : Results.Json(new { error = "RBAC_BLOCK_DENIED", deniedBlocks = denied }, statusCode: 403);
}

// Follow-up A (H2, §8): сервисный секрет /internal/* — ChatGateway шлёт X-Internal-Token.
// null — пропустить (none/test без секрета: dev-паритет M0–M6).
static IResult? InternalGuard(HttpContext http, string? secret, string authMode)
{
    if (string.IsNullOrWhiteSpace(secret))
        return authMode == "keycloak"
            ? Results.Json(new
            {
                error = "INTERNAL_SECRET_REQUIRED",
                message = "Authentication:Mode=keycloak требует Authentication:InternalSharedSecret (сервисный токен ChatGateway→Gateway)",
            }, statusCode: 503)
            : null;
    var provided = http.Request.Headers["X-Internal-Token"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(provided) || !FixedTimeEquals(provided, secret))
        return Results.Json(new
        {
            error = "INTERNAL_UNAUTHORIZED",
            message = "требуется верный заголовок X-Internal-Token (Authentication:InternalSharedSecret)",
        }, statusCode: 401);
    return null;
}

static bool FixedTimeEquals(string a, string b)
    => System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(a)),
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(b)));

// Follow-up A (H3, §13): видимость запуска — свой тенант + свои запуски; админ — весь тенант.
static bool IsAdmin(RbacUser user)
    => user.Roles.Contains("admin", StringComparer.OrdinalIgnoreCase);

static bool CanSeeRun(RbacUser user, RunState state, string tenantId)
    => state.TenantId == tenantId && (IsAdmin(user) || state.UserId == user.Id);

static async Task<RunState?> RunVisibleAsync(HttpContext http, IRunStore store, string id, string tenantId)
{
    if (await store.GetAsync(id) is not { } state)
        return null;
    return RbacUser.From(http) is { } user && !CanSeeRun(user, state, tenantId) ? null : state;
}

// M6.0 (§18-27): маршруты вебхуков из DSL (RCV.HttpWebhook.config.path) — без отдельной таблицы.
// Follow-up B (M4): кеш WebhookRouteCache — TTL 5 c + явная инвалидация при сохранении сценариев
// (раньше каждый вебхук и запрос списка перечитывали все сценарии и узлы из БД).
static async Task<IReadOnlyList<WebhookRouteDto>> ListWebhookRoutesAsync(
    IWorkflowRepository repo, WebhookRouteCache cache)
    => await cache.GetOrLoadAsync(() => LoadWebhookRoutesAsync(repo));

static async Task<IReadOnlyList<WebhookRouteDto>> LoadWebhookRoutesAsync(IWorkflowRepository repo)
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
// Follow-up B (M2): lastNode-режим ждёт терминальный статус событийно (RunCompletionWaiter),
// не busy-pollит БД (раньше 100 мс × 300 итераций с store.GetAsync на каждой).
static async Task<IResult> ReceiveWebhookAsync(
    string route, HttpContext http, IWorkflowRepository repo, RunExecutor executor,
    RunCompletionWaiter waiters, WebhookRouteCache routesCache, bool test)
{
    var routes = await ListWebhookRoutesAsync(repo, routesCache);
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
    var completion = waiters.Register(runId);   // M2: до старта — терминальный сейв не проскочит
    _ = Task.Run(async () =>
    {
        try
        {
            await executor.ExecuteAsync(definition, new RunOptions(
                RunId: runId,
                Trigger: trigger,
                InitialItems: parsedBody is JsonObject json
                    ? [new FlowForge.Blocks.Item(json)]
                    : []));
        }
        catch
        {
            // M1: статус фиксируется в RunState; события уйдут через BroadcastingRunStore
        }
    });

    if (match.ResponseMode == "onReceived")
    {
        waiters.Remove(runId);   // ответ не ждёт завершения — регистрацию снимаем
        return Results.Accepted($"/api/v1/runs/{runId}", new { runId, mode = match.ResponseMode, test });
    }

    // lastNode/responseNode (M2): событийное ожидание терминального статуса (≤30 с)
    RunState terminal;
    try
    {
        terminal = await completion.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
    catch (TimeoutException)
    {
        waiters.Remove(runId);
        return Results.Accepted($"/api/v1/runs/{runId}", new { runId, mode = match.ResponseMode, test, note = "timeout: run ещё выполняется" });
    }

    var last = terminal.NodeStates.Values
        .Where(n => n.Outputs.Count > 0)
        .OrderByDescending(n => n.FinishedAt)
        .FirstOrDefault();
    return Results.Ok(new
    {
        runId,
        mode = match.ResponseMode,
        test,
        status = terminal.Status.ToString(),
        output = last?.Outputs.Values.SelectMany(v => v).LastOrDefault()?.ToJsonString() ?? "{}",
    });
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

    public static RunSummary From(RunRow r) => new(   // Follow-up B (M3): из лёгкой строки страницы
        r.RunId, r.WorkflowId, r.WorkflowName, r.Status.ToString(),
        r.StartedAt, r.FinishedAt, r.Error,
        r.NodesTotal, r.NodesSucceeded, r.NodesFailed);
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
