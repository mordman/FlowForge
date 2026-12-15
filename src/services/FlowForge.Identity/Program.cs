// FlowForge.Identity — вход в платформу: OIDC (Keycloak/OpenIddict), SSO, MFA,
// сессии, глобальные роли Admin/Member и проектные Owner/Editor/Viewer.
// M0: каркас хоста; интеграция IdP — M2.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();

var app = builder.Build();
app.MapGet("/healthz", () => "healthy");
app.MapGet("/info", () => new { service = "FlowForge.Identity", stage = "M0", version = "0.1.0" });
app.Run();
