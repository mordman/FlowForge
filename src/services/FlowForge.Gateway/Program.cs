// FlowForge.Gateway — единый вход (YARP): аутентификация, rate limiting, роутинг к сервисам.
// M0: каркас хоста; YARP-маршруты и интеграция — этап M1 (docs/m0/solution-structure.md).
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();

var app = builder.Build();
app.MapGet("/healthz", () => "healthy");
app.MapGet("/info", () => new { service = "FlowForge.Gateway", stage = "M0", version = "0.1.0" });
app.Run();
