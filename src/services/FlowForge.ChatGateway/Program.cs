// FlowForge.ChatGateway — 13/13. Чаты/формы/согласования: SignalR, токены single-use.
// M0: скелет логической границы; контракты не зависят от хостинга (§8: co-hosting в M1
// допустим при сохранении контрактов). M1: слои Domain → Application → Infrastructure → Api
// + ArchUnitNET-тесты в CI.

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHealthChecks();
var app = builder.Build();

app.MapGet("/healthz", () => Results.Ok(new {
    service = "FlowForge.ChatGateway",
    stage = "M0-skeleton",
}));

await app.RunAsync();
