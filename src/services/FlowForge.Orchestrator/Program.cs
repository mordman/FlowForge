// FlowForge.Orchestrator — durable state machine Run (ADR-0004): чекпойнты после каждого блока,
// resume без дублей эффектов, pause/resume/cancel, планирование графа, outbox.
// M0: каркас хоста; durable-логика — M1 (docs/m0/run-state-machine.md, execution-sequence.md).
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();

var app = builder.Build();
app.MapGet("/healthz", () => "healthy");
app.MapGet("/info", () => new { service = "FlowForge.Orchestrator", stage = "M0", version = "0.1.0" });
app.Run();
