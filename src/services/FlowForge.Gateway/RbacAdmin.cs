using System.Security.Claims;
using System.Text.Json;
using FlowForge.Blocks;
using FlowForge.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FlowForge.Gateway;

// M7 (§13, ADR-0008): роли и доступы к блокам платформы.
// Модель: RoleAccessPolicy на роль (persist в role_access, JSON), эффективные права пользователя —
// объединение политик всех его ролей (union); неизвестная роль — closed world: всё запрещено.
// Исполнение: GET /blocks (фильтр палитры), сохранение/импорт сценариев, запуск (§13 denial).
// Follow-up D (M7+, ADR-0009): кеш политик между репликами — «pub/sub» через БД-эпоху
// (RoleAccessStore.SyncIfChangedAsync + RoleAccessCacheInvalidator): сходимость ≤5 c.

/// <summary>Политика доступа роли к блокам и операциям платформы (§13).</summary>
public sealed record RoleAccessPolicy(
    string Role,
    string Description,
    bool AllowAllBlocks,
    IReadOnlyList<string> AllowedGroups,
    IReadOnlyList<string> AllowedBlocks,
    IReadOnlyList<string> DeniedBlocks,
    bool CanEditWorkflows,
    bool CanRunWorkflows,
    bool CanManageCredentials,
    bool CanManageRoles,
    /// <summary>S10 (аудит 2026-12-29): optimistic concurrency — эхо UpdatedAt из GET /admin/roles;
    /// не совпало с БД → 409 ROLE_POLICY_CONFLICT (вместо last-PUT-wins). В PolicyJson не сохраняется.</summary>
    DateTimeOffset? ExpectedUpdatedAt = null);

/// <summary>Каналы платформы, закрываемые политикой (кроме блоков).</summary>
public sealed record RoleCapabilities(
    bool CanEditWorkflows, bool CanRunWorkflows, bool CanManageCredentials, bool CanManageRoles)
{
    public static RoleCapabilities None { get; } = new(false, false, false, false);
}

/// <summary>
/// Хранилище политик ролей (таблица role_access) с in-memory кешем; инвалидация на записи.
/// Паттерн DbCredentialHub: синглтон поверх DbContextOptions — короткие EF-операции.
/// Деградация: старая БД без таблицы (до M7) → дефолты в памяти (StorageMode=fallback).
/// Follow-up D (M7+, ADR-0009): SyncIfChangedAsync — сверка эпохи (MAX UpdatedAt в role_access):
/// изменения от любой реплики сбрасывают кеш немедленно; TTL 30 c — страховка.
/// </summary>
public sealed class RoleAccessStore(DbContextOptions<FlowForgeDbContext> options, string tenantId)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly object _sync = new();
    private IReadOnlyList<RoleAccessPolicy>? _cache;
    private IReadOnlyDictionary<string, DateTimeOffset>? _cacheUpdated;   // S10: UpdatedAt по роли
    private DateTimeOffset _cacheExpiresAt;   // Follow-up B (M5): TTL — расхождение реплик Gateway ≤30 c
    private DateTime? _lastEpoch;   // Follow-up D (M7+): эпоха политик (MAX UpdatedAt) на момент загрузки кеша

    /// <summary>db | seed (дефолты без записей) | fallback (старая схема без role_access).</summary>
    public string StorageMode { get; private set; } = "db";

    public IReadOnlyList<RoleAccessPolicy> List() => EnsureLoaded();

    /// <summary>S10 (аудит 2026-12-29): UpdatedAt политик по ролям — эхом в PUT (expectedUpdatedAt).
    /// Оптимистичная блокировка: параллельные правки двух админов больше не затирают друг друга молча.</summary>
    public IReadOnlyDictionary<string, DateTimeOffset> Timestamps()
    {
        EnsureLoaded();
        lock (_sync)
        {
            return _cacheUpdated ?? new Dictionary<string, DateTimeOffset>();
        }
    }

    /// <summary>true — сохранено; false — 409-конфликт (expectedUpdatedAt не совпал).</summary>
    public bool Upsert(RoleAccessPolicy policy, string updatedBy)
    {
        lock (_sync)
        {
            using var db = new FlowForgeDbContext(options);
            var row = db.RoleAccess.FirstOrDefault(r => r.TenantId == tenantId && r.Role == policy.Role);
            if (policy.ExpectedUpdatedAt is { } expected && row is not null
                && new DateTimeOffset(row.UpdatedAt, TimeSpan.Zero) != expected)
                return false;   // S10: чужая правка уже в БД — не затираем молча
            if (row is null)
            {
                row = new RoleAccessEntity { TenantId = tenantId, Role = policy.Role };
                db.RoleAccess.Add(row);
            }
            row.PolicyJson = JsonSerializer.Serialize(policy with { ExpectedUpdatedAt = null }, Json);
            row.UpdatedBy = updatedBy;
            row.UpdatedAt = DateTime.UtcNow;
            db.SaveChanges();
            _cache = null;   // инвалидация: следующее чтение перегрузит из БД
            return true;
        }
    }

    public bool Delete(string role)
    {
        lock (_sync)
        {
            using var db = new FlowForgeDbContext(options);
            var row = db.RoleAccess.FirstOrDefault(r => r.TenantId == tenantId && r.Role == role);
            if (row is null)
                return false;
            db.RoleAccess.Remove(row);
            db.SaveChanges();
            _cache = null;
            return true;
        }
    }

    /// <summary>Явная инвалидация кеша (админ-записи на этом узле; другие узлы — SyncIfChangedAsync).</summary>
    public void Invalidate()
    {
        lock (_sync)
        {
            _cache = null;
        }
    }

    /// <summary>
    /// Follow-up D (M7+, §13, ADR-0009): сверка эпохи политик тенанта — MAX(UpdatedAt) в role_access.
    /// Изменилась (любой писатель на любом узле, включая прямой SQL) → кеш этого узла сброшен
    /// немедленно; TTL 30 c (follow-up B/M5) остаётся страховкой. true — кеш был сброшен.
    /// </summary>
    public async Task<bool> SyncIfChangedAsync(CancellationToken ct = default)
    {
        try
        {
            using var db = new FlowForgeDbContext(options);
            var epoch = await db.RoleAccess.AsNoTracking()
                .Where(r => r.TenantId == tenantId)
                .MaxAsync(r => (DateTime?)r.UpdatedAt, ct);
            if (epoch == _lastEpoch)
                return false;
            lock (_sync)
            {
                _cache = null;
                _lastEpoch = epoch;
            }
            return true;
        }
        catch (Exception)
        {
            return false;   // старая схема без role_access — инвалидация по TTL
        }
    }

    /// <summary>Сид дефолтных политик при пустой таблице (вызов на старте после EnsureCreated).</summary>
    public static void SeedDefaults(FlowForgeDbContext db)
    {
        try
        {
            if (db.RoleAccess.Any())
                return;
            db.RoleAccess.AddRange(DefaultPolicies.Select(p => new RoleAccessEntity
            {
                TenantId = "default",
                Role = p.Role,
                PolicyJson = JsonSerializer.Serialize(p, Json),
                UpdatedBy = "seed",
                UpdatedAt = DateTime.UtcNow,
            }));
            db.SaveChanges();
        }
        catch (Exception)
        {
            // старая схема без role_access — деградация до дефолтов (StorageMode=fallback)
        }
    }

    private IReadOnlyList<RoleAccessPolicy> EnsureLoaded()
    {
        if (_cache is not null && DateTimeOffset.UtcNow < _cacheExpiresAt)
            return _cache;
        lock (_sync)
        {
            if (_cache is not null && DateTimeOffset.UtcNow < _cacheExpiresAt)
                return _cache;
            try
            {
                using var db = new FlowForgeDbContext(options);
                var rows = db.RoleAccess.AsNoTracking().Where(r => r.TenantId == tenantId).ToList();
                if (rows.Count == 0)
                {
                    // пустая таблица: сидим дефолты (в memory) — админ сразу видит модель ролей
                    _cache = [.. DefaultPolicies];
                    StorageMode = "seed";
                }
                else
                {
                    _cache = [.. rows.Select(Decode)];
                    StorageMode = "db";
                }
                _cacheUpdated = rows.ToDictionary(r => r.Role, r => new DateTimeOffset(r.UpdatedAt, TimeSpan.Zero));   // S10
                _lastEpoch = rows.Count == 0 ? null : rows.Max(r => r.UpdatedAt);   // follow-up D: база эпохи
            }
            catch (Exception)
            {
                _cache = [.. DefaultPolicies];   // fallback: БД до M7 (нет таблицы)
                _cacheUpdated = new Dictionary<string, DateTimeOffset>();
                StorageMode = "fallback";
            }
        }
        _cacheExpiresAt = DateTimeOffset.UtcNow.AddSeconds(30);   // M5: TTL кеша (страховка; быстрый путь — SyncIfChangedAsync)
        return _cache;
    }

    private static RoleAccessPolicy Decode(RoleAccessEntity row)
    {
        try
        {
            return JsonSerializer.Deserialize<RoleAccessPolicy>(row.PolicyJson, Json) ?? Empty(row.Role);
        }
        catch (JsonException)
        {
            return Empty(row.Role);
        }
    }

    private static RoleAccessPolicy Empty(string role) => new(
        role, "", false, [], [], [], false, false, false, false);

    // ── вычисление эффективных прав (union по ролям пользователя) ────────

    /// <summary>Запрещённые TypeId из набора (пустой = всё разрешено).</summary>
    public IReadOnlyList<string> DeniedBlockTypes(IEnumerable<string> typeIds, IReadOnlyList<string> roles)
    {
        var policies = PoliciesFor(roles);
        if (policies.Count == 0)
            return [.. typeIds];   // закрытый мир: роль без политики — всё запрещено

        var denied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var blocks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allowAll = false;
        foreach (var p in policies)
        {
            denied.UnionWith(p.DeniedBlocks);
            groups.UnionWith(p.AllowedGroups);
            blocks.UnionWith(p.AllowedBlocks);
            allowAll |= p.AllowAllBlocks;
        }

        var result = new List<string>();
        foreach (var typeId in typeIds)
        {
            if (denied.Contains(typeId))
            {
                result.Add(typeId);
                continue;
            }
            if (allowAll)
                continue;
            var group = GroupOf(typeId);
            if (groups.Contains(group) || blocks.Contains(typeId))
                continue;
            result.Add(typeId);
        }
        return result;
    }

    public bool IsBlockAllowed(string typeId, IReadOnlyList<string> roles)
        => DeniedBlockTypes([typeId], roles).Count == 0;

    public RoleCapabilities Capabilities(IReadOnlyList<string> roles)
    {
        var policies = PoliciesFor(roles);
        return policies.Count == 0
            ? RoleCapabilities.None
            : new RoleCapabilities(
                policies.Any(p => p.CanEditWorkflows),
                policies.Any(p => p.CanRunWorkflows),
                policies.Any(p => p.CanManageCredentials),
                policies.Any(p => p.CanManageRoles));
    }

    public bool AllowAllBlocks(IReadOnlyList<string> roles)
        => PoliciesFor(roles).Any(p => p.AllowAllBlocks);

    public IReadOnlyList<string> AllowedGroups(IReadOnlyList<string> roles)
        => [.. PoliciesFor(roles).SelectMany(p => p.AllowedGroups).Distinct(StringComparer.OrdinalIgnoreCase)];

    public IReadOnlyList<string> DeniedBlocks(IReadOnlyList<string> roles)
        => [.. PoliciesFor(roles).SelectMany(p => p.DeniedBlocks).Distinct(StringComparer.OrdinalIgnoreCase)];

    private IReadOnlyList<RoleAccessPolicy> PoliciesFor(IReadOnlyList<string> roles)
        => [.. List().Where(p => roles.Contains(p.Role, StringComparer.OrdinalIgnoreCase))];

    /// <summary>Группа блока = префикс TypeId до точки («FS.ReadFile» → «FS»; внешние пакеты — CUSTOM).</summary>
    public static string GroupOf(string typeId)
    {
        var dot = typeId.IndexOf('.');
        return dot <= 0 ? typeId : typeId[..dot];
    }

    // ── дефолтные политики (сид) ───────────────────────────────────────────────

    /// <summary>
    /// Дефолтные роли платформы (§13): admin — всё; developer — всё кроме управления ролями;
    /// integrator — обмен/сеть; analyst — данные/документы/AI; viewer — только просмотр.
    /// </summary>
    public static IReadOnlyList<RoleAccessPolicy> DefaultPolicies { get; } =
    [
        new RoleAccessPolicy(
            "admin", "Администратор платформы: все блоки, панель управления, политики ролей",
            AllowAllBlocks: true, [], [], [],
            CanEditWorkflows: true, CanRunWorkflows: true, CanManageCredentials: true, CanManageRoles: true),
        new RoleAccessPolicy(
            "developer", "Разработчик сценариев: все блоки, без управления ролями",
            AllowAllBlocks: true, [], [], [],
            CanEditWorkflows: true, CanRunWorkflows: true, CanManageCredentials: true, CanManageRoles: false),
        new RoleAccessPolicy(
            "integrator", "Интеграционный инженер: обмен сообщениями, сеть, очереди, ETL",
            AllowAllBlocks: false,
            ["SND", "RCV", "NET", "MQ", "ETL", "FLW", "VAR", "TIM", "OPS"], [], [],
            CanEditWorkflows: true, CanRunWorkflows: true, CanManageCredentials: true, CanManageRoles: false),
        new RoleAccessPolicy(
            "analyst", "Аналитик: данные, документы, AI — без интеграций и оборудования",
            AllowAllBlocks: false,
            ["ETL", "DB", "DOC", "LLM", "VAR", "FLW", "TIM", "OPS"], [], [],
            CanEditWorkflows: true, CanRunWorkflows: true, CanManageCredentials: false, CanManageRoles: false),
        new RoleAccessPolicy(
            "viewer", "Наблюдатель: просмотр каталога и сценариев, без правок и запусков",
            AllowAllBlocks: false,
            ["FLW"], [], [],
            CanEditWorkflows: false, CanRunWorkflows: false, CanManageCredentials: false, CanManageRoles: false),
    ];
}

/// <summary>
/// Follow-up D (M7+, §13, ADR-0009): инвалидация кеша политик между репликами Gateway —
/// «pub/sub» через БД-эпоху (MAX(UpdatedAt) в role_access): админ пишет политики через любой
/// узел → все реплики замечают смену эпохи опросом (Rbac:PolicyCachePollSeconds, дефолт 5 c;
/// 0 — выкл) и сбрасывают кеш; TTL 30 c (follow-up B/M5) остаётся страховкой.
/// Полноценный брокер (LISTEN/NOTIFY, Redis pub/sub) — альтернативы в ADR-0009.
/// </summary>
public sealed class RoleAccessCacheInvalidator(
    RoleAccessStore store,
    IConfiguration config,
    ILogger<RoleAccessCacheInvalidator> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var seconds = config.GetValue("Rbac:PolicyCachePollSeconds", 5);
        if (seconds <= 0)
            return;   // явный opt-out: остаётся только TTL 30 c
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await store.SyncIfChangedAsync(stoppingToken))
                    logger.LogInformation(
                        "FlowForge RBAC: кеш политик сброшен — эпоха изменена в БД (политики обновлены другим узлом)");
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "FlowForge RBAC: опрос эпохи политик не удался (страховка — TTL 30 c)");
            }
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}

/// <summary>Пользователь запроса из claims (Keycloak sub/предпочтительный логин/роли; тест — X-Test-*).</summary>
public sealed record RbacUser(string Id, string Login, IReadOnlyList<string> Roles)
{
    public static RbacUser? From(HttpContext http)
    {
        var identity = http.User.Identity;
        if (identity is null || !identity.IsAuthenticated)
            return null;
        var id = http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                 ?? http.User.FindFirst("sub")?.Value
                 ?? "";
        var login = http.User.FindFirst("preferred_username")?.Value
                    ?? identity.Name
                    ?? id;
        var roles = http.User.FindAll(ClaimTypes.Role).Select(c => c.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new RbacUser(id, login, roles);
    }
}

/// <summary>Известные группы каталога (registry/block-catalog.json) + CUSTOM (внешние пакеты §5.4).</summary>
public static class BlockGroupTitles
{
    public static readonly (string Code, string Title)[] All =
    [
        ("FS", "Файловая система"),
        ("ZIP", "Архивация"),
        ("ETL", "Данные / ETL"),
        ("SCR", "Скрипты и процессы"),
        ("FLW", "Управление потоком"),
        ("VAR", "Переменные и состояние"),
        ("AUN", "Аутентификация"),
        ("AUZ", "Авторизация"),
        ("LLM", "LLM / AI"),
        ("HW", "Оборудование"),
        ("SND", "Отправка сообщений"),
        ("RCV", "Получение сообщений / триггеры"),
        ("NET", "Сеть и протоколы"),
        ("DB", "Базы данных"),
        ("MQ", "Очереди и шины"),
        ("TIM", "Время и планирование"),
        ("DOC", "Документы и медиа"),
        ("SEC", "Криптография и секреты"),
        ("OPS", "Наблюдаемость и служебные"),
        ("INT", "Интерактив и диалоги"),
        ("CUSTOM", "Внешние пакеты блоков (§5.4)"),
    ];

    public static bool IsKnown(string code)
        => All.Any(g => g.Code.Equals(code, StringComparison.OrdinalIgnoreCase));

    public static string? TitleOf(string code)
        => All.FirstOrDefault(g => g.Code.Equals(code, StringComparison.OrdinalIgnoreCase)).Title;
}

/// <summary>Админ-эндпоинты M7: роли/доступы (§13) — потребляются Admin Panel (admin/).</summary>
public static class RbacAdminEndpoints
{
    public static void Map(RouteGroupBuilder api, RoleAccessStore store, string authMode, IConfiguration config, DbFormTicketStore? forms = null)
    {
        var admin = api.MapGroup("/admin").WithTags("Admin M7 (§13)");
        if (authMode != "none")
            admin.RequireAuthorization("AdminOnly");   // прод: роль admin; dev (none) — открыто

        // Политики всех ролей + состояние хранилища (для панели: storage=db|seed|fallback)
        admin.MapGet("/roles", (RoleAccessStore s) => Results.Ok(new
        {
            storage = s.StorageMode,
            groups = BlockGroupTitles.All.Select(g => new { g.Code, g.Title }),
            roles = s.List(),
            // S10 (аудит 2026-12-29): временные метки политик — эхом в PUT как expectedUpdatedAt
            rolesUpdatedAt = s.Timestamps(),
        }));

        // Полный каталог для матрицы доступов (счётчик блоков по группам)
        admin.MapGet("/block-groups", (BlockRegistry registry) =>
        {
            var counts = registry.List()
                .GroupBy(b => RoleAccessStore.GroupOf(b.TypeId))
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            return Results.Ok(BlockGroupTitles.All.Select(g => new
            {
                g.Code,
                g.Title,
                blocks = counts.TryGetValue(g.Code, out var count) ? count : 0,
            }));
        });

        // Создание/обновление политики роли
        admin.MapPut("/roles/{role}", async (string role, RoleAccessPolicy policy, HttpContext http, RoleAccessStore s) =>
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(role, "^[a-z0-9][a-z0-9-]{1,31}$"))
                return Results.BadRequest(new
                {
                    error = "имя роли: строчные латиница/цифры/дефис, 2–32 символа (совпадает с именем роли Keycloak)",
                });

            // нормализация: пропущенные в JSON коллекции → пустые (не NRE)
            policy = policy with
            {
                Role = role,
                Description = policy.Description ?? "",
                AllowedGroups = [.. (policy.AllowedGroups ?? []).Distinct(StringComparer.OrdinalIgnoreCase)],
                AllowedBlocks = [.. (policy.AllowedBlocks ?? []).Distinct(StringComparer.OrdinalIgnoreCase)],
                DeniedBlocks = [.. (policy.DeniedBlocks ?? []).Distinct(StringComparer.OrdinalIgnoreCase)],
            };

            var unknown = policy.AllowedGroups
                .Where(g => !BlockGroupTitles.IsKnown(g))
                .ToList();
            if (unknown.Count > 0)
                return Results.BadRequest(new
                {
                    error = "неизвестные группы блоков",
                    unknownGroups = unknown,
                    validGroups = BlockGroupTitles.All.Select(g => g.Code),
                });

            var saved = s.Upsert(policy, updatedBy: RbacUser.From(http)?.Login ?? "anonymous");
            return saved
                ? Results.Ok(new { role, saved = true })
                : Results.Json(new
                {
                    error = "ROLE_POLICY_CONFLICT",
                    message = "политика роли изменилась параллельно (expectedUpdatedAt не совпал) — перечитайте и повторите правку",
                }, statusCode: 409);
        });

        // Удаление политики роли (роль Keycloak остаётся — пользователь с ней теряет доступы)
        admin.MapDelete("/roles/{role}", (string role, RoleAccessStore s) =>
            s.Delete(role)
                ? Results.Ok(new { role, deleted = true })
                : Results.NotFound(new { error = $"политика роли {role} не найдена" }));

        // Настройки платформы (без секретов): режим аутентификации, провайдер, окружение
        admin.MapGet("/settings", () => Results.Ok(new
        {
            authenticationMode = authMode,
            keycloakAuthority = authMode == "keycloak" ? config["Authentication:Keycloak:Authority"] : null,
            provider = config["FlowForge:Provider"] ?? "sqlite",
            environment = config["FlowForge:Environment"] ?? "dev",
            hardwareMode = config["FlowForge:HardwareMode"] ?? "simulator",
            tenantId = config["FlowForge:TenantId"] ?? "default",
            cors = config["Cors:AllowedOrigins"],
            rbacCachePollSeconds = config["Rbac:PolicyCachePollSeconds"],   // follow-up D (ADR-0009): опрос эпохи; дефолт 5 c
            formsStorage = forms?.StorageMode,   // follow-up D (ADR-0009): form_tickets db | fallback (легаси-БД)
        }));
    }
}

/// <summary>
/// Keycloak-токены: роли приходят вложенными JSON-клеймами realm_access.roles /
/// resource_access.{client}.roles / roles — разворачиваем в ClaimTypes.Role (IsInRole).
/// S1 (аудит 2026-12-29): resource_access разворачивается только для клиентов платформы
/// (allowlist/azp) — роль «admin» постороннего приложения realm не должна давать
/// платформенного админа.
/// </summary>
public static class KeycloakClaims
{
    public static void AddRoleClaims(
        Microsoft.AspNetCore.Authentication.JwtBearer.TokenValidatedContext ctx,
        IReadOnlyList<string>? allowedClients = null)
    {
        if (ctx.Principal?.Identity is not ClaimsIdentity identity || !identity.IsAuthenticated)
            return;

        // sub → NameIdentifier (RunOptions.UserId и whoami)
        if (identity.FindFirst("sub")?.Value is { Length: > 0 } sub
            && identity.FindFirst(ClaimTypes.NameIdentifier) is null)
            identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, sub));

        var azp = identity.FindFirst("azp")?.Value ?? "";
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { "realm_access", "resource_access", "roles" })
            foreach (var raw in identity.FindAll(name).Select(c => c.Value).ToList())
                AddRolesFromJson(identity, raw, added, name, allowedClients, azp);
    }

    private static void AddRolesFromJson(
        ClaimsIdentity identity, string json, HashSet<string> added,
        string claimName, IReadOnlyList<string>? allowedClients, string azp)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("roles", out var roles)
                && roles.ValueKind == JsonValueKind.Array)
            {
                Add(identity, roles, added);
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                // resource_access: { "flowforge-gateway": { "roles": [...] }, "чужое-приложение": {...} }
                // S1 (аудит 2026-12-29): разворачиваем только клиентов платформы (allowlist/azp) —
                // роль admin постороннего приложения realm не даёт платформенного админа
                foreach (var client in root.EnumerateObject())
                    if (IsPlatformClient(client.Name, allowedClients, azp)
                        && client.Value.ValueKind == JsonValueKind.Object
                        && client.Value.TryGetProperty("roles", out var clientRoles)
                        && clientRoles.ValueKind == JsonValueKind.Array)
                        Add(identity, clientRoles, added);
            }
            else if (root.ValueKind == JsonValueKind.Array)
            {
                Add(identity, root, added);
            }
        }
        catch (JsonException)
        {
            // не JSON — игнорируем (клейм с тем же именем в другом формате)
        }
    }

    private static bool IsPlatformClient(string client, IReadOnlyList<string>? allowedClients, string azp)
        => allowedClients is null || allowedClients.Count == 0
           || string.Equals(client, azp, StringComparison.OrdinalIgnoreCase)
           || allowedClients.Contains(client, StringComparer.OrdinalIgnoreCase);

    private static void Add(ClaimsIdentity identity, JsonElement roles, HashSet<string> added)
    {
        foreach (var role in roles.EnumerateArray())
            if (role.ValueKind == JsonValueKind.String
                && role.GetString() is { Length: > 0 } name
                && added.Add(name))
                identity.AddClaim(new Claim(ClaimTypes.Role, name));
    }
}
