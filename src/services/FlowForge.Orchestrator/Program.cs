// FlowForge.Orchestrator — 3/13. Durable state machine Run: чекпойнты, resume, pause/cancel.
// M0: скелет логической границы; контракты не зависят от хостинга (§8: co-hosting в M1
// допустим при сохранении контрактов). M1: слои Domain → Application → Infrastructure → Api
// + ArchUnitNET-тесты в CI.

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHealthChecks();
var app = builder.Build();

app.MapGet("/healthz", () => Results.Ok(new {
    service = "FlowForge.Orchestrator",
    stage = "M0-skeleton",
}));

await app.RunAsync();
