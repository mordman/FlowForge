// FlowForge.Audit — два контура: журнал исполнения Run (аналог SSISDB, per-block записи)
// + неизменяемый аудит-след (append-only, hash-chain per tenant, WORM).
// M0: каркас хоста; схема таблиц — M1 (runs, block_runs, checkpoints, audit_events).
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();

var app = builder.Build();
app.MapGet("/healthz", () => "healthy");
app.MapGet("/info", () => new { service = "FlowForge.Audit", stage = "M0", version = "0.1.0" });
app.Run();
