// FlowForge.Designer — CRUD Сценариев/композитов, валидация DSL по JSON Schema, версии, окружения, шаблоны.
// M0: каркас хоста; валидация DSL по schemas/workflow-dsl.schema.json — M1.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();

var app = builder.Build();
app.MapGet("/healthz", () => "healthy");
app.MapGet("/info", () => new { service = "FlowForge.Designer", stage = "M0", version = "0.1.0" });
app.Run();
