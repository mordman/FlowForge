using System.Net.Http.Headers;
using FlowForge.AdminPanel;
using Microsoft.AspNetCore.Authentication;

// FlowForge.AdminPanel (M7, ADR-0008) — отдельный проект панели управления платформой.
// Задачи (§13 «настройка доступов к блокам»): OIDC-вход через Keycloak (Authorization Code +
// PKCE), прокси /admin/api/gateway/** → Gateway /api/v1/** (перенос access-токена),
// пользователи/роли через Keycloak Admin REST (сервисная учётка, опционально), раздача
// React-клиента admin/client (dist). Режимы: none (dev без Keycloak) | keycloak.
// Gateway остаётся единственным писателем role_access — панель только управляет через его API.

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

var mode = config["AdminPanel:Mode"] ?? "none";   // none | keycloak
var gatewayBase = (config["AdminPanel:Gateway"] ?? "http://localhost:5000").TrimEnd('/');

builder.Services.AddHealthChecks();
builder.Services.AddHttpClient();   // KeycloakAdminClient + прокси Gateway
builder.Services.AddHttpClient<KeycloakAdminClient>();   // M7: Keycloak Admin REST (сервисная учётка — опционально)

// ── Аутентификация: OIDC (keycloak) или открытый dev (none) ────────────────
if (mode == "keycloak")
{
    builder.Services.AddAuthentication(o =>
    {
        o.DefaultScheme = "Cookies";
        o.DefaultChallengeScheme = "oidc";
    })
    .AddCookie("Cookies", o =>
    {
        o.Cookie.Name = "flowforge-admin";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.ExpireTimeSpan = TimeSpan.FromHours(8);
        o.LoginPath = "/admin/login";
    })
    .AddOpenIdConnect("oidc", o =>
    {
        o.Authority = config["AdminPanel:Keycloak:Authority"];   // …/realms/flowforge
        o.ClientId = config["AdminPanel:Keycloak:ClientId"] ?? "flowforge-admin";
        o.ClientSecret = config["AdminPanel:Keycloak:ClientSecret"];   // confidential-клиент (пусто — public)
        o.ResponseType = "code";   // Authorization Code + PKCE (авто)
        o.UsePkce = true;
        o.SignInScheme = "Cookies";
        o.SaveTokens = true;   // access_token для прокси Gateway и REST
        o.GetClaimsFromUserInfoEndpoint = true;
        o.TokenValidationParameters.RoleClaimType = "role";
        o.TokenValidationParameters.NameClaimType = "preferred_username";
        o.CorrelationCookie.SameSite = SameSiteMode.Lax;
        o.CallbackPath = "/signin-oidc";
    });
    builder.Services.AddAuthorization();
}
// none: без аутентификации — dev-режим совпадает с Gateway Authentication:Mode=none.

var app = builder.Build();

// ── /admin/api: поверхность для React-клиента ───────────────────────────────

// Текущий пользователь панели (после OIDC) + режим
app.MapGet("/admin/api/whoami", (HttpContext http) =>
{
    var id = http.User.Identity;
    if (id is null || !id.IsAuthenticated)
        return Results.Ok(new
        {
            authenticated = false,
            mode,
            login = (string?)null,
            roles = Array.Empty<string>(),
            note = mode == "none"
                ? "dev-режим: панель открыта, Gateway без Keycloak (AdminPanel:Mode=none)"
                : "войдите через Keycloak (GET /admin/login)",
        });
    return Results.Ok(new
    {
        authenticated = true,
        mode,
        login = http.User.FindFirst("preferred_username")?.Value ?? id.Name,
        roles = http.User.FindAll("role").Select(c => c.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
    });
});

// OIDC-вход (в keycloak-режиме) и выход
app.MapGet("/admin/login", () =>
{
    if (mode != "keycloak")
        return Results.Ok(new { note = "dev-режим: вход не требуется (AdminPanel:Mode=none)" });
    return Results.Challenge(new AuthenticationProperties { RedirectUri = "/" }, ["oidc"]);
});
app.MapGet("/admin/logout", async (HttpContext http) =>
{
    if (http.User.Identity?.IsAuthenticated == true)
        await http.SignOutAsync("Cookies");
    return Results.LocalRedirect("/");
});

// ── Прокси на Gateway: /admin/api/gateway/{**path} → {gatewayBase}/api/v1/{path} ──
// Переносит access-токен пользователя (SaveTokens) — ролевые гварды и AdminOnly
// срабатывают в Gateway на реальном токене. В none-режиме уходит без токена (dev).
app.MapMethods("/admin/api/gateway/{**path}",
    ["GET", "POST", "PUT", "DELETE", "PATCH"], async (
    string path, HttpContext http, IHttpClientFactory factory) =>
{
    // {**path} может захватить абсолютный URI («https://…») — HttpRequestMessage с абсолютным
    // RequestUri игнорирует BaseAddress и уйдёт на чужой хост вместе с Bearer-токеном (SSRF).
    if (string.IsNullOrWhiteSpace(path) || Uri.TryCreate(path, UriKind.Absolute, out _))
        return Results.BadRequest(new { error = "PATH_MUST_BE_RELATIVE" });

    using var client = factory.CreateClient();
    client.BaseAddress = new Uri(gatewayBase + "/api/v1/");

    using var request = new HttpRequestMessage(new HttpMethod(http.Request.Method), path);
    if (http.Request.ContentLength > 0 || http.Request.Headers.ContainsKey("Transfer-Encoding"))
    {
        request.Content = new StreamContent(http.Request.Body);
        if (http.Request.ContentType is { } type)
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
    }
    foreach (var header in http.Request.Headers.Where(h =>
        !h.Key.StartsWith("Host", StringComparison.OrdinalIgnoreCase)
        && !h.Key.StartsWith("Content-Length", StringComparison.OrdinalIgnoreCase)
        && !h.Key.StartsWith("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)
        && !h.Key.StartsWith("Cookie", StringComparison.OrdinalIgnoreCase)))
        request.Headers.TryAddWithoutValidation(header.Key, (string?)header.Value);

    var accessToken = mode == "keycloak"
        ? await http.GetTokenAsync("access_token")
        : null;
    if (!string.IsNullOrEmpty(accessToken))
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    var result = await response.Content.ReadAsByteArrayAsync();
    http.Response.StatusCode = (int)response.StatusCode;   // Results.Stream не принимает statusCode
    return Results.Stream(
        new MemoryStream(result),
        response.Content.Headers.ContentType?.ToString() ?? "application/json");
});

// ── Keycloak Admin REST: пользователи и роли realm (опционально) ────────────
app.MapGet("/admin/api/keycloak/users", async (KeycloakAdminClient kc) =>
{
    try
    {
        return Results.Ok(await kc.ListUsersAsync());
    }
    catch (KeycloakNotConfiguredException)
    {
        return Results.Json(new
        {
            error = "KEYCLOAK_NOT_CONFIGURED",
            message = "задайте AdminPanel:Keycloak:AdminClientId/Secret (сервисная учётка с правом manage-users; см. admin/README.md)",
        }, statusCode: 501);
    }
});

app.MapPost("/admin/api/keycloak/users/{id}/roles/{role}", async (
    string id, string role, KeycloakAdminClient kc) =>
{
    try { await kc.AssignRealmRoleAsync(id, role); return Results.Ok(new { id, role, assigned = true }); }
    catch (KeycloakNotConfiguredException)
    {
        return Results.Json(new { error = "KEYCLOAK_NOT_CONFIGURED" }, statusCode: 501);
    }
});

app.MapDelete("/admin/api/keycloak/users/{id}/roles/{role}", async (
    string id, string role, KeycloakAdminClient kc) =>
{
    try { await kc.RemoveRealmRoleAsync(id, role); return Results.Ok(new { id, role, removed = true }); }
    catch (KeycloakNotConfiguredException)
    {
        return Results.Json(new { error = "KEYCLOAK_NOT_CONFIGURED" }, statusCode: 501);
    }
});

// ── Статика React-клиента (admin/client/dist) ───────────────────────────────
var clientDist = Path.Combine(builder.Environment.ContentRootPath, "..", "client", "dist");
if (Directory.Exists(clientDist))
{
    app.UseDefaultFiles();   // / → index.html
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(clientDist),
    });
    // SPA-роутинг: неизвестные пути → index.html
    app.MapFallbackToFile("index.html");
}

app.MapGet("/healthz", () => Results.Ok(new
{
    service = "FlowForge.AdminPanel",
    stage = "M7",
    mode,
    gateway = gatewayBase,
}));

await app.RunAsync();
