// FlowForge.Identity — 9/13. Keycloak/OpenIddict: SSO/MFA для входа в платформу.
// M0: скелет логической границы; контракты не зависят от хостинга (§8: co-hosting в M1
// допустим при сохранении контрактов). M1: слои Domain → Application → Infrastructure → Api
// + ArchUnitNET-тесты в CI.
// M7 (ADR-0008): IdP платформы — внешний Keycloak (deploy/keycloak): JWT проверяется прямо
// в потребителях (Gateway JwtBearer, AdminPanel OIDC). Этот сервис — диагностика IdP:
// healthz + зонд OIDC-discovery (настройки читает те же Authentication:Keycloak:* ключи).

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

builder.Services.AddHealthChecks();
builder.Services.AddHttpClient();   // зонд Keycloak

var app = builder.Build();

app.MapGet("/healthz", () => Results.Ok(new
{
    service = "FlowForge.Identity",
    stage = "M7-keycloak",
    idp = "Keycloak (внешний IdP, ADR-0008; deploy/keycloak)",
}));

// Зонд: доступность OIDC discovery issuer'а Keycloak (diagnostics для эксплуатации).
app.MapGet("/probe/keycloak", async (IHttpClientFactory http) =>
{
    var authority = config["Authentication:Keycloak:Authority"];
    if (string.IsNullOrWhiteSpace(authority))
        return Results.Ok(new { configured = false, note = "задайте Authentication:Keycloak:Authority" });
    try
    {
        using var client = http.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(5);
        using var response = await client.GetAsync(authority.TrimEnd('/') + "/.well-known/openid-configuration");
        return Results.Ok(new
        {
            configured = true,
            issuer = authority,
            reachable = response.IsSuccessStatusCode,
            status = (int)response.StatusCode,
        });
    }
    catch (Exception ex)
    {
        return Results.Ok(new { configured = true, issuer = authority, reachable = false, error = ex.Message });
    }
});

await app.RunAsync();
