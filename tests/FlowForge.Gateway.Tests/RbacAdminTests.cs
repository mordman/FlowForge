using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace FlowForge.Gateway.Tests;

/// <summary>
/// M7 (§13): Keycloak-ready RBAC поверх /api/v1 — режим test (X-Test-User/X-Test-Roles):
/// фильтр каталога по ролям, гварды сохранения/запуска сценария, админ-поверхность ролей,
/// none-режим не меняет поведение M0–M6. Прод-путь Keycloak — ADR-0008 (deploy/keycloak).
/// </summary>
public sealed class RbacAdminTests
{
    private static WebApplicationFactory<Program> CreateFactory(IDictionary<string, string?>? settings = null)
        => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("FlowForge:ConnectionString",
                $"Data Source={Path.Combine(Path.GetTempPath(), $"ff-rbac-{Guid.NewGuid():N}.db")}");
            if (settings is null)
                return;
            foreach (var (key, value) in settings)
                b.UseSetting(key, value);
        });

    private static HttpClient Client(WebApplicationFactory<Program> factory, string? user = null, string? roles = null)
    {
        var client = factory.CreateClient();
        if (user is not null)
            client.DefaultRequestHeaders.Add(TestAuthHeaders.User, user);
        if (roles is not null)
            client.DefaultRequestHeaders.Add(TestAuthHeaders.Roles, roles);
        return client;
    }

    private static string[] BlockTypeIds(HttpClient client)
        => [.. JsonNode.Parse(client.GetStringAsync("/api/v1/blocks").Result).AsArray()
            .Select(b => (string)b!["typeId"]!)];

    private static async Task<JsonObject> GetJsonAsync(HttpClient client, string url)
        => JsonNode.Parse(await client.GetStringAsync(url)).AsObject();

    private static JsonObject WorkflowDsl(string id, string extraNode = "") =>
        JsonNode.Parse($$"""
            { "schemaVersion": "1.0",
              "metadata": { "id": "{{id}}", "name": "Сценарий {{id}}", "version": "1.0.0" },
              "graph": {
                "nodes": [
                  { "id": "start", "type": "FLW.Start", "version": "1.0.0" }{{extraNode}}
                ],
                "edges": [ ] } }
            """).AsObject();

    private static async Task<string> SaveWorkflowOkAsync(HttpClient client, string id, string extraNode = "")
    {
        var response = await client.PostAsJsonAsync("/api/v1/workflows", WorkflowDsl(id, extraNode));
        Assert.True(response.IsSuccessStatusCode,
            $"POST /workflows {id}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return id;
    }

    // ── none: поведение M0–M6 не меняется ───────────────────────────────────

    [Fact]
    public async Task None_mode_keeps_public_surface_and_full_catalog()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        // полный каталог (202 + CUSTOM) без фильтра ролей
        Assert.True(BlockTypeIds(client).Length >= 202, "каталог нефильтрован в mode=none");

        // whoami без аутентификации — аноним, админ-поверхность открыта (dev-режим)
        var whoami = await GetJsonAsync(client, "/api/v1/auth/whoami");
        Assert.False((bool)whoami["authenticated"]!);
        Assert.Equal("none", (string)whoami["mode"]!);

        var config = await GetJsonAsync(client, "/api/v1/auth/config");
        Assert.Equal("none", (string)config["mode"]!);
        Assert.Null(config["keycloak"]);

        var roles = await GetJsonAsync(client, "/api/v1/admin/roles");
        Assert.Equal(5, roles["roles"]!.AsArray().Count);   // сид: admin/developer/integrator/analyst/viewer
        Assert.Contains(new[] { "db", "seed" }, s => s == (string)roles["storage"]!);

        // сохранение сценария анонимно — как в M0–M6
        await SaveWorkflowOkAsync(client, "wf-none-anon");
    }

    // ── test: каталог и права по ролям ─────────────────────────────────────

    [Fact]
    public async Task Test_mode_anonymous_is_unauthorized_but_auth_endpoints_stay_public()
    {
        using var factory = CreateFactory(new Dictionary<string, string?> { ["Authentication:Mode"] = "test" });
        using var client = factory.CreateClient();

        // без X-Test-User: приватная поверхность закрыта
        var blocks = await client.GetAsync("/api/v1/blocks");
        Assert.Equal(HttpStatusCode.Unauthorized, blocks.StatusCode);

        // публичные auth-эндпоинты отвечают
        var authConfig = await GetJsonAsync(client, "/api/v1/auth/config");
        Assert.Equal("test", (string)authConfig["mode"]!);
        var whoami = await GetJsonAsync(client, "/api/v1/auth/whoami");
        Assert.False((bool)whoami["authenticated"]!);
    }

    [Fact]
    public void Test_mode_viewer_sees_only_allowed_group_blocks()
    {
        using var factory = CreateFactory(new Dictionary<string, string?> { ["Authentication:Mode"] = "test" });
        using var client = Client(factory, "viewer-1", "viewer");

        var types = BlockTypeIds(client);
        Assert.True(types.Length >= 5, $"viewer: ожидаемы FLW-блоки, получено {types.Length}");
        Assert.All(types, t => Assert.StartsWith("FLW.", t));   // политика viewer: только FLW

        var whoami = client.GetStringAsync("/api/v1/auth/whoami").Result;
        var json = JsonNode.Parse(whoami).AsObject();
        Assert.Equal("viewer-1", (string)json["userId"]!);
        Assert.Equal("viewer-1", (string)json["login"]!);
        Assert.Equal("viewer", (string)json["roles"]!.AsArray()[0]!);
        Assert.False((bool)json["permissions"]!["canRunWorkflows"]!);
        Assert.Equal("FLW", (string)json["blockAccess"]!["allowedGroups"]!.AsArray()[0]!);
    }

    [Fact]
    public async Task Test_mode_viewer_and_integrator_hit_rbac_guards()
    {
        using var factory = CreateFactory(new Dictionary<string, string?> { ["Authentication:Mode"] = "test" });
        using var viewer = Client(factory, "viewer-1", "viewer");
        using var integrator = Client(factory, "integ-1", "integrator");

        var dbNode = ", { \"id\": \"db\", \"type\": \"DB.SqlQuery\", \"version\": \"1.0.0\", " +
                     "\"config\": { \"sql\": \"select 1\" } }";

        // viewer: нет права редактирования сценариев
        var editDenied = await viewer.PostAsJsonAsync("/api/v1/workflows", WorkflowDsl("wf-rbac-v", dbNode));
        Assert.Equal(HttpStatusCode.Forbidden, editDenied.StatusCode);
        Assert.Contains("RBAC_EDIT_DENIED", await editDenied.Content.ReadAsStringAsync());

        // integrator: право есть, но DB-блок вне его групп → RBAC_BLOCK_DENIED с перечнем
        var blockDenied = await integrator.PostAsJsonAsync("/api/v1/workflows", WorkflowDsl("wf-rbac-i", dbNode));
        Assert.Equal(HttpStatusCode.Forbidden, blockDenied.StatusCode);
        var denial = JsonNode.Parse(await blockDenied.Content.ReadAsStringAsync()).AsObject();
        Assert.Equal("RBAC_BLOCK_DENIED", (string)denial["error"]!);
        Assert.Equal("DB.SqlQuery", (string)denial["deniedBlocks"]!.AsArray()[0]!);

        // integrator: разрешённые группы (ETL/FLW) сохраняются без препятствий
        var etlNode = ", { \"id\": \"etl\", \"type\": \"ETL.ParseJson\", \"version\": \"1.0.0\" }";
        await SaveWorkflowOkAsync(integrator, "wf-rbac-ok", etlNode);

        // viewer: запуск сценариев запрещён
        var runDenied = await viewer.PostAsJsonAsync("/api/v1/runs", new { workflowId = "wf-rbac-ok" });
        Assert.Equal(HttpStatusCode.Forbidden, runDenied.StatusCode);
        Assert.Contains("RBAC_RUN_DENIED", await runDenied.Content.ReadAsStringAsync());

        // integrator: запуск разрешён (202 + runId)
        var run = await integrator.PostAsJsonAsync("/api/v1/runs", new { workflowId = "wf-rbac-ok" });
        Assert.Equal(HttpStatusCode.Accepted, run.StatusCode);
        var runBody = JsonNode.Parse(await run.Content.ReadAsStringAsync()).AsObject();
        Assert.False(string.IsNullOrWhiteSpace((string?)runBody["runId"]));
    }

    [Fact]
    public async Task Test_mode_developer_gets_full_rights_but_no_admin_panel()
    {
        using var factory = CreateFactory(new Dictionary<string, string?> { ["Authentication:Mode"] = "test" });
        using var developer = Client(factory, "dev-1", "developer");

        // полный каталог (allowAllBlocks)
        Assert.True(BlockTypeIds(developer).Length >= 202, "developer: ожидается полный каталог");

        // произвольные блоки сохраняются
        var llmNode = ", { \"id\": \"llm\", \"type\": \"LLM.ChatCompletion\", \"version\": \"1.0.0\" }";
        await SaveWorkflowOkAsync(developer, "wf-rbac-dev", llmNode);

        // админ-поверхность закрыта (роль не admin)
        var adminDenied = await developer.GetAsync("/api/v1/admin/roles");
        Assert.Equal(HttpStatusCode.Forbidden, adminDenied.StatusCode);
    }

    // ── test: админ управляет политиками ролей ─────────────────────────────

    [Fact]
    public async Task Test_mode_admin_manages_role_policies_end_to_end()
    {
        using var factory = CreateFactory(new Dictionary<string, string?> { ["Authentication:Mode"] = "test" });
        using var admin = Client(factory, "root", "admin");

        // сид политик виден
        var roles = await GetJsonAsync(admin, "/api/v1/admin/roles");
        Assert.Equal(5, roles["roles"]!.AsArray().Count);

        // обновление политики integrator: узкие группы + явный denied-блок
        var put = await admin.PutAsJsonAsync("/api/v1/admin/roles/integrator", new
        {
            role = "integrator",
            description = "Обновлено тестом",
            allowAllBlocks = false,
            allowedGroups = new[] { "SND", "RCV" },
            allowedBlocks = Array.Empty<string>(),
            deniedBlocks = new[] { "SND.DiscordSend" },
            canEditWorkflows = true,
            canRunWorkflows = true,
            canManageCredentials = true,
            canManageRoles = false,
        });
        Assert.True(put.IsSuccessStatusCode, $"PUT /admin/roles: {(int)put.StatusCode}");

        using var integrator = Client(factory, "integ-2", "integrator");
        var types = BlockTypeIds(integrator);
        Assert.All(types, t => Assert.True(t.StartsWith("SND.") || t.StartsWith("RCV."), t));
        Assert.DoesNotContain("SND.DiscordSend", types);
        Assert.True(types.Length >= 10, $"integrator: SND+RCV без denied, получено {types.Length}");

        var whoami = await GetJsonAsync(integrator, "/api/v1/auth/whoami");
        var groups = whoami["blockAccess"]!["allowedGroups"]!.AsArray()
            .Select(g => (string)g!).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { "RCV", "SND" }, groups);

        // удаление политики: роль теряет доступы (закрытый мир — каталог пуст)
        var deleted = await admin.DeleteAsync("/api/v1/admin/roles/integrator");
        Assert.True(deleted.IsSuccessStatusCode, $"DELETE: {(int)deleted.StatusCode}");
        Assert.Empty(BlockTypeIds(integrator));
        var whoamiAfter = await GetJsonAsync(integrator, "/api/v1/auth/whoami");
        Assert.False((bool)whoamiAfter["permissions"]!["canRunWorkflows"]!);
    }

    [Fact]
    public async Task Test_mode_admin_rejects_invalid_role_policies()
    {
        using var factory = CreateFactory(new Dictionary<string, string?> { ["Authentication:Mode"] = "test" });
        using var admin = Client(factory, "root", "admin");

        // неизвестная группа блоков
        var badGroup = await admin.PutAsJsonAsync("/api/v1/admin/roles/auditor", new
        {
            role = "auditor",
            description = "Плохая группа",
            allowAllBlocks = false,
            allowedGroups = new[] { "NOPE" },
            allowedBlocks = Array.Empty<string>(),
            deniedBlocks = Array.Empty<string>(),
            canEditWorkflows = false,
            canRunWorkflows = false,
            canManageCredentials = false,
            canManageRoles = false,
        });
        Assert.Equal(HttpStatusCode.BadRequest, badGroup.StatusCode);
        Assert.Contains("неизвестные группы", await badGroup.Content.ReadAsStringAsync());

        // недопустимое имя роли (кириллица/регистр)
        var badName = await admin.PutAsJsonAsync("/api/v1/admin/roles/Роль", new { });
        Assert.Equal(HttpStatusCode.BadRequest, badName.StatusCode);

        // удаление несуществующей политики
        var missing = await admin.DeleteAsync("/api/v1/admin/roles/no-such-role");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Test_mode_admin_catalog_groups_and_settings_visible()
    {
        using var factory = CreateFactory(new Dictionary<string, string?> { ["Authentication:Mode"] = "test" });
        using var admin = Client(factory, "root", "admin");

        var groups = JsonNode.Parse(await admin.GetStringAsync("/api/v1/admin/block-groups")).AsArray();
        Assert.Equal(21, groups.Count);   // 20 каталога + CUSTOM (§5.4)
        Assert.Contains(groups, g => (string)g!["code"]! == "FLW" && (int)g!["blocks"]! >= 20);
        Assert.Contains(groups, g => (string)g!["code"]! == "DB" && (int)g!["blocks"]! >= 25);

        var settings = await GetJsonAsync(admin, "/api/v1/admin/settings");
        Assert.Equal("test", (string)settings["authenticationMode"]!);
        Assert.Equal("sqlite", (string)settings["provider"]!);
    }
}

/// <summary>Заголовки TestAuthHandler (синхронизированы с TestAuth.cs).</summary>
public static class TestAuthHeaders
{
    public const string User = "X-Test-User";
    public const string Roles = "X-Test-Roles";
}
