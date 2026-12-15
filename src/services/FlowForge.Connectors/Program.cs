// FlowForge.Connectors — жизненный цикл триггеров: регистрация/снятие маршрутов вебхуков,
// IMAP/MQTT/подписки; консюмер outbox активации (SLA ≤ 5 с p95).
// M0: каркас хоста; вебхуки и polling — M1-M2.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();

var app = builder.Build();
app.MapGet("/healthz", () => "healthy");
app.MapGet("/info", () => new { service = "FlowForge.Connectors", stage = "M0", version = "0.1.0" });
app.Run();
