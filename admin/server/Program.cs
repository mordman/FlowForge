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
    // K1 (аудит 2026-12-29): панель не имела авторизации — аноним перечислял пользователей realm
    // и назначал себе роль admin через сервисную учётку Keycloak Admin REST. Политика требует
    // аутентифицированного админа (claim «role», RoleClaimType OIDC); whoami/login/logout открыты.
    builder.Services.AddAuthorization(o => o.AddPolicy("panel-admin", p =>
        p.RequireAuthenticatedUser().RequireRole("admin")));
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
var gatewayProxy = app.MapMethods("/admin/api/gateway/{**path}",
    ["GET", "POST", "PUT", "DELETE", "PATCH"], async (
    string path, HttpContext http, IHttpClientFactory factory) =>
{
    // {**path} может захватить абсолютный URI («https://…») — HttpRequestMessage с абсолютным
    // RequestUri игнорирует BaseAddress и уйдёт на чужой хост вместе с Bearer-токеном (SSRF).
    if (string.IsNullOrWhiteSpace(path) || Uri.TryCreate(path, UriKind.Absolute, out _))
    {
        http.Response.StatusCode = StatusCodes.Status400BadRequest;
        await http.Response.WriteAsJsonAsync(new { error = "PATH_MUST_BE_RELATIVE" });
        return;
    }

    // K3 (аудит 2026-12-29): protocol-relative «//host/x» (в т.ч. «%2F%2F…» после декодирования
    // роутингом) — относительный URI, который HttpClient резолвит в чужой authority (замена хоста),
    // Bearer уезжает наружу. Резолвим против базового URI и сверяем схему+authority.
    // S9 (аудит): к пути прилагается query (раньше терялся).
    var baseUri = new Uri(gatewayBase + "/api/v1/");
    var target = path + http.Request.QueryString.Value;
    Uri resolved;
    try { resolved = new Uri(baseUri, target); }
    catch (UriFormatException)
    {
        http.Response.StatusCode = StatusCodes.Status400BadRequest;
        await http.Response.WriteAsJsonAsync(new { error = "PATH_MUST_BE_RELATIVE" });
        return;
    }
    if (!string.Equals(resolved.Scheme, baseUri.Scheme, StringComparison.OrdinalIgnoreCase)
        || !string.Equals(resolved.Authority, baseUri.Authority, StringComparison.OrdinalIgnoreCase))
    {
        http.Response.StatusCode = StatusCodes.Status400BadRequest;
        await http.Response.WriteAsJsonAsync(new { error = "PATH_MUST_BE_RELATIVE" });
        return;
    }

    using var client = factory.CreateClient();
    client.BaseAddress = baseUri;

    using var request = new HttpRequestMessage(new HttpMethod(http.Request.Method), target);
    if (http.Request.ContentLength > 0 || http.Request.Headers.ContainsKey("Transfer-Encoding"))
    {
        request.Content = new StreamContent(http.Request.Body);
        if (http.Request.ContentType is { } type)
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
    }
    foreach (var header in http.Request.Headers.Where(h => !ProxyHeaders.Skip(h.Key)))
        request.Headers.TryAddWithoutValidation(header.Key, (string?)header.Value);

    var accessToken = mode == "keycloak"
        ? await http.GetTokenAsync("access_token")
        : null;
    if (!string.IsNullOrEmpty(accessToken))
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

    // S9 (аудит 2026-12-29): ответ стримится напрямую (ResponseHeadersRead + CopyToAsync)
    // вместо полного буферирования в байты; копируются заголовки ответа, кроме hop-by-hop —
    // вместе с Content-Encoding закодированное тело доходит до браузера без искажений.
    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    http.Response.StatusCode = (int)response.StatusCode;
    foreach (var header in response.Headers.Concat(response.Content.Headers))
        if (!ProxyHeaders.Skip(header.Key))
            http.Response.Headers.Append(header.Key, header.Value.ToArray());
    await response.Content.CopyToAsync(http.Response.Body);
});
if (mode == "keycloak")
    gatewayProxy.RequireAuthorization();   // K1: анониму нечего проксировать без токена

// ── Keycloak Admin REST: пользователи и роли realm (опционально) ────────────
// K1 (аудит 2026-12-29): группа требует аутентифицированного админа в keycloak-режиме —
// раньше эндпоинты были открыты анониму (перечисление пользователей, назначение ролей).
var keycloakApi = app.MapGroup("/admin/api/keycloak");
keycloakApi.MapGet("/users", async (KeycloakAdminClient kc) =>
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
keycloakApi.MapPost("/users/{id}/roles/{role}", async (
    string id, string role, KeycloakAdminClient kc) =>
{
    try { await kc.AssignRealmRoleAsync(id, role); return Results.Ok(new { id, role, assigned = true }); }
    catch (KeycloakNotConfiguredException)
    {
        return Results.Json(new { error = "KEYCLOAK_NOT_CONFIGURED" }, statusCode: 501);
    }
    catch (KeycloakRoleNotFoundException e)   // S12: 404 вместо голого 500
    {
        return Results.Json(new { error = "ROLE_NOT_FOUND", message = e.Message }, statusCode: 404);
    }
});
keycloakApi.MapDelete("/users/{id}/roles/{role}", async (
    string id, string role, KeycloakAdminClient kc) =>
{
    try { await kc.RemoveRealmRoleAsync(id, role); return Results.Ok(new { id, role, removed = true }); }
    catch (KeycloakNotConfiguredException)
    {
        return Results.Json(new { error = "KEYCLOAK_NOT_CONFIGURED" }, statusCode: 501);
    }
    catch (KeycloakRoleNotFoundException e)   // S12: 404 вместо голого 500
    {
        return Results.Json(new { error = "ROLE_NOT_FOUND", message = e.Message }, statusCode: 404);
    }
});
if (mode == "keycloak")
    keycloakApi.RequireAuthorization("panel-admin");

// ── Статика React-клиента (admin/client/dist) ───────────────────────────────
var clientDist = Path.Combine(builder.Environment.ContentRootPath, "..", "client", "dist");
if (Directory.Exists(clientDist))
{
    app.UseDefaultFiles();   // / → index.html
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(clientDist),
        // (аудит low) no-cache для SPA-входа: бандлы хешированы, index.html обязан обновляться
        OnPrepareResponse = ctx =>
            ctx.Context.Response.Headers[Microsoft.Net.Http.Headers.HeaderNames.CacheControl] = "no-cache",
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

/// <summary>hop-by-hop (RFC 9110 §7.6.1) и служебные заголовки прокси — не пересылаются между звеньями.</summary>
file static class ProxyHeaders
{
    public static bool Skip(string key) => key.ToLowerInvariant() is
        "connection" or "keep-alive" or "proxy-authenticate" or "proxy-authorization" or
        "te" or "trailer" or "transfer-encoding" or "upgrade" or
        "host" or "content-length" or "cookie";
}
