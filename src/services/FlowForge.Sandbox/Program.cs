// FlowForge.Sandbox — изоляция скриптов (SCR-группы) и внешних пакетов блоков:
// лимиты CPU/RAM/сети, network deny by default, gRPC IPC, аудит.
// M0: каркас хоста; изоляция и загрузка подписанных пакетов — M4.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();

var app = builder.Build();
app.MapGet("/healthz", () => "healthy");
app.MapGet("/info", () => new { service = "FlowForge.Sandbox", stage = "M0", version = "0.1.0" });
app.Run();
