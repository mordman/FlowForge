// FlowForge.ChatGateway — чат-сессии, формы, согласования: состояние в Redis+PG
// (переживает рестарт пода), стриминг через SignalR, iframe-виджет с CSP.
// M0: каркас хоста; хабы /hubs/runs и /hubs/chat — M1-M2.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();

var app = builder.Build();
app.MapGet("/healthz", () => "healthy");
app.MapGet("/info", () => new { service = "FlowForge.ChatGateway", stage = "M0", version = "0.1.0" });
app.Run();
